import { MutationCache, QueryCache, QueryClient } from '@tanstack/react-query'
import { toast } from 'sonner'

import { handleSessionError, isUserData } from '@/features/auth/session'
import { ApiError, errorMessage } from '@/services/api'

const MAX_RETRIES = 2

/** Só vale repetir falha passageira. Um 4xx (sessão, validação, regra) daria a mesma resposta. */
export function shouldRetryQuery(failureCount: number, error: Error) {
  if (failureCount >= MAX_RETRIES || !(error instanceof ApiError)) return false
  return error.kind === 'network' || error.kind === 'timeout' || (error.status !== undefined && error.status >= 500)
}

/** Dados financeiros ficam só em memória: nenhum cache é gravado no navegador. */
export function createQueryClient() {
  const onError = (error: Error): void => handleSessionError(error, client)

  const client: QueryClient = new QueryClient({
    // Qualquer consulta ou escrita pode ser a primeira a descobrir que a sessão acabou.
    queryCache: new QueryCache({
      onError: (error, query) => {
        onError(error)
        if (query.state.data !== undefined && isUserData(query)) warnAboutOldData(error)
      },
    }),
    mutationCache: new MutationCache({ onError }),
    defaultOptions: {
      queries: { retry: shouldRetryQuery, staleTime: 30_000 },
      // Escrita nunca é repetida sozinha: poderia lançar o mesmo valor duas vezes.
      mutations: { retry: false },
    },
  })
  return client
}

/** Sem dados, a tela mostra o próprio erro. Se já tinha, continua com os antigos, e isso precisa ser dito. */
function warnAboutOldData(error: Error) {
  // No fim da sessão, a tela inteira sai.
  if (error instanceof ApiError && error.status === 401) return
  toast.warning('Os valores na tela podem estar desatualizados', { id: 'old-data', description: errorMessage(error) })
}
