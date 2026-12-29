import { useQuery } from '@tanstack/react-query'
import { Fragment, type ReactNode } from 'react'
import { Navigate, useLocation } from 'react-router'

import { LoadError } from '@/components/load-error'
import { Spinner } from '@/components/ui/spinner'

import { useAuthState, type AuthState } from './auth-navigation'
import { sessionQuery } from './session'

/** Só mostra o conteúdo a quem a API confirma que está logado; os outros vão para o login e voltam depois de entrar. */
export function RequireSession({ children }: { children: ReactNode }) {
  const { data: session } = useQuery(sessionQuery)
  const { pathname, search } = useLocation()

  if (!session) return <SessionPending />
  if (!session.user) {
    const state: AuthState = session.endedBy === 'logout' ? {} : { from: pathname + search }
    return <Navigate to="/entrar" replace state={state} />
  }

  // A chave desmonta a página inteira se o usuário mudar: nem um formulário pela metade passa de um para o outro.
  return <Fragment key={session.user.id}>{children}</Fragment>
}

/** Telas de quem ainda não entrou. Quem já está logado segue para a página que pediu, ou para o início. */
export function GuestOnly({ children }: { children: ReactNode }) {
  const { data: session } = useQuery(sessionQuery)
  const { from } = useAuthState()

  if (!session) return <SessionPending />
  return session.user ? <Navigate to={from ?? '/'} replace /> : children
}

/** Sem resposta da API não se presume nada: nem que há sessão, nem que não há. */
function SessionPending() {
  const { error, refetch, isFetching } = useQuery(sessionQuery)

  return (
    <main className="mx-auto flex min-h-dvh w-full max-w-lg flex-col items-center justify-center p-4">
      {error && !isFetching ? (
        <LoadError title="Não foi possível abrir o PFM" error={error} onRetry={() => void refetch()} />
      ) : (
        <Spinner label="Verificando a sessão" />
      )}
    </main>
  )
}
