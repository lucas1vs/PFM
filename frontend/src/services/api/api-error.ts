/**
 * - `http`: a API respondeu com status de erro;
 * - `network`: não houve resposta (sem conexão, servidor fora do ar);
 * - `timeout`: a resposta demorou demais;
 * - `invalid-response`: a resposta veio com sucesso, mas fora do formato combinado;
 * - `session-changed`: o cookie agora é de outro usuário (login em outra aba), e a escrita não foi feita.
 *
 * Requisição cancelada por quem chamou não é erro da API: continua sendo o `AbortError` do navegador.
 */
export type ApiErrorKind = 'http' | 'network' | 'timeout' | 'invalid-response' | 'session-changed'

export interface ApiErrorDetails {
  kind: ApiErrorKind
  /** Mensagem em português, pronta para mostrar ao usuário. */
  message: string
  status?: number
  /** Erros por campo, com o nome em camelCase, como nos formulários e no JSON enviado. */
  fieldErrors?: Record<string, string[]>
  /** Identifica um erro 500 no log da API. */
  traceId?: string
  /** Espera pedida pela API num 429. */
  retryAfterSeconds?: number
  cause?: unknown
}

export class ApiError extends Error {
  readonly kind: ApiErrorKind
  readonly status: number | undefined
  readonly fieldErrors: Readonly<Record<string, string[]>>
  readonly traceId: string | undefined
  readonly retryAfterSeconds: number | undefined

  constructor(details: ApiErrorDetails) {
    super(details.message, { cause: details.cause })
    this.name = 'ApiError'
    this.kind = details.kind
    this.status = details.status
    this.fieldErrors = details.fieldErrors ?? {}
    this.traceId = details.traceId
    this.retryAfterSeconds = details.retryAfterSeconds
  }
}
