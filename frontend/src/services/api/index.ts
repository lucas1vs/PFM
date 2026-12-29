import { env } from '@/lib/env'

import { createApiClient } from './client'

export { ApiError, type ApiErrorKind } from './api-error'
export { errorMessage, mayHaveBeenSaved } from './error-message'
export type { ApiPath, RequestOptions, WriteOptions } from './client'

/** Único cliente da aplicação: os serviços de cada funcionalidade usam este, nunca `fetch` direto. */
export const api = createApiClient({ baseUrl: env.apiBaseUrl })
