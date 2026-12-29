import { QueryClient } from '@tanstack/react-query'

import { ApiError } from '@/services/api'

const MAX_RETRIES = 2

/** Só vale repetir falha passageira. Um 4xx (sessão, validação, regra) daria a mesma resposta. */
export function shouldRetryQuery(failureCount: number, error: Error) {
  if (failureCount >= MAX_RETRIES || !(error instanceof ApiError)) return false
  return error.kind === 'network' || error.kind === 'timeout' || (error.status !== undefined && error.status >= 500)
}

/** Dados financeiros ficam só em memória: nenhum cache é gravado no navegador. */
export function createQueryClient() {
  return new QueryClient({
    defaultOptions: {
      queries: { retry: shouldRetryQuery, staleTime: 30_000 },
      // Escrita nunca é repetida sozinha: poderia lançar o mesmo valor duas vezes.
      mutations: { retry: false },
    },
  })
}
