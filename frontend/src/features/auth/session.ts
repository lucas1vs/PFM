import { queryOptions, useQuery, type QueryClient } from '@tanstack/react-query'
import { toast } from 'sonner'

import { api, ApiError } from '@/services/api'

import * as authApi from './auth-api'
import { fetchCurrentUser, type User } from './auth-api'

export interface Session {
  user: User | null
  /** Como a última sessão desta aba terminou. */
  endedBy?: 'logout' | 'expiration'
}

const SESSION_KEY = ['session'] as const

/**
 * A sessão da API dura 30 minutos sem uso. Conferir num intervalo maior que esse não a mantém viva, e tira os dados da
 * tela de quem saiu de perto do computador.
 */
const IDLE_CHECK_MS = 31 * 60_000

/** A sessão é o que a API diz em `/auth/me`: ao abrir, ao voltar para a aba, depois de entrar e de tempos em tempos. */
export const sessionQuery = queryOptions({
  queryKey: SESSION_KEY,
  queryFn: async ({ client, signal }): Promise<Session> => {
    const user = await fetchCurrentUser(signal)
    const previous = client.getQueryData<Session>(SESSION_KEY)

    if (previous?.user && previous.user.id !== user?.id) clearUserData(client)
    api.bindUser(user?.id ?? null)

    if (user) return { user }
    return { user: null, endedBy: previous?.user ? 'expiration' : previous?.endedBy }
  },
  staleTime: Infinity,
  gcTime: Infinity,
  refetchOnWindowFocus: 'always',
  refetchOnReconnect: 'always',
  refetchInterval: ({ state }) => (state.data?.user ? IDLE_CHECK_MS : false),
  refetchIntervalInBackground: true,
})

/** Usuário logado, para quem está dentro de `<RequireSession>`. */
export function useCurrentUser() {
  const { data } = useQuery(sessionQuery)
  return data?.user ?? null
}

/** Depois que a API criou a sessão: descarta qualquer resto da anterior e pergunta quem entrou. */
export async function startSession(client: QueryClient) {
  await client.cancelQueries()
  clearUserData(client)
  announceSessionChange()
  await client.query({ ...sessionQuery, staleTime: 0 })
}

/** Encerra a sessão nesta aba: some o usuário, e com ele tudo o que foi carregado para ele. */
export async function endSession(client: QueryClient, endedBy: NonNullable<Session['endedBy']>) {
  // Sem esperar o cancelamento, uma resposta a caminho ainda poderia trazer o usuário de volta.
  await client.cancelQueries()
  if (!client.getQueryData<Session>(SESSION_KEY)?.user) return

  api.bindUser(null)
  client.setQueryData<Session>(SESSION_KEY, { user: null, endedBy })
  clearUserData(client)
  announceSessionChange()
}

/**
 * Sai da conta. A API pode encerrar esta sessão e não conseguir encerrar as outras (`500`), ou nem receber o pedido.
 * Na dúvida, `/auth/me` decide: só se mostra "saiu" se a sessão acabou mesmo.
 */
export async function signOut(client: QueryClient) {
  try {
    await authApi.logout()
  } catch (error) {
    const user = await fetchCurrentUser().catch(() => {
      throw error
    })
    if (user) throw error
    await endSession(client, 'logout')
    if (error instanceof ApiError && error.status !== 401) toast.warning(error.message, { duration: Infinity })
    return
  }
  await endSession(client, 'logout')
}

/** Reage, em qualquer consulta ou escrita, à sessão que acabou ou que passou a ser de outra pessoa. */
export function handleSessionError(error: Error, client: QueryClient) {
  if (!(error instanceof ApiError)) return
  if (error.kind === 'csrf-rejected' || error.kind === 'session-changed') void recheckSession(client)
  else if (error.status === 401) void endSession(client, 'expiration')
}

/**
 * Uma escrita foi barrada (CSRF, ou outra conta no cookie). Pergunta à API de quem é a sessão:
 * - ainda é a mesma: a tela fica como está, com o erro, e o usuário decide se tenta de novo;
 * - terminou ou é de outra conta: a própria consulta apaga os dados e troca a tela;
 * - não deu para saber: os dados também saem, até a API confirmar quem está logado.
 */
async function recheckSession(client: QueryClient) {
  const userBefore = client.getQueryData<Session>(SESSION_KEY)?.user

  try {
    const { user } = await client.query({ ...sessionQuery, staleTime: 0, retry: false })
    if (userBefore && user && user.id !== userBefore.id) {
      toast.warning('Outra conta entrou neste navegador', { description: 'A última operação não foi feita.' })
    }
  } catch {
    // Sem ninguém logado na tela, não há dados a proteger: o erro da própria escrita basta.
    if (!userBefore) return
    void client.resetQueries({ queryKey: SESSION_KEY })
    clearUserData(client)
    toast.warning('A última operação não foi feita', { description: 'Não foi possível confirmar a sua sessão.' })
  }
}

/** Tudo o que não é a própria sessão é dado do usuário. */
export const isUserData = ({ queryKey }: { queryKey: readonly unknown[] }) => queryKey[0] !== SESSION_KEY[0]

function clearUserData(client: QueryClient) {
  void client.cancelQueries({ predicate: isUserData })
  client.removeQueries({ predicate: isUserData })
  client.getMutationCache().clear()
  toast.dismiss()
}

// O cookie é o mesmo em todas as abas. O aviso não leva nenhum dado: cada aba pergunta à API quem está logado.
const otherTabs = new BroadcastChannel('pfm-session')

function announceSessionChange() {
  otherTabs.postMessage('changed')
}

export function listenToOtherTabs(client: QueryClient) {
  const onMessage = () => void client.invalidateQueries({ queryKey: SESSION_KEY })
  otherTabs.addEventListener('message', onMessage)
  return () => otherTabs.removeEventListener('message', onMessage)
}
