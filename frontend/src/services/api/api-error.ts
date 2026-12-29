/**
 * - `http`: a API respondeu com status de erro;
 * - `network`: não houve resposta (sem conexão, servidor fora do ar);
 * - `timeout`: a resposta demorou demais;
 * - `invalid-response`: a resposta veio com sucesso, mas fora do formato combinado;
 * - `csrf-rejected`: a API recusou o token CSRF antes de executar a escrita. Não prova que a sessão terminou;
 * - `session-changed`: o cookie agora é de outro usuário (login em outra aba), e a escrita nem foi enviada.
 *
 * Requisição cancelada por quem chamou não é erro da API: continua sendo o `AbortError` do navegador.
 */
export type ApiErrorKind = 'http' | 'network' | 'timeout' | 'invalid-response' | 'csrf-rejected' | 'session-changed'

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
  /** Certeza de que a API não executou a operação: ela foi recusada antes, ou nem chegou a ser enviada. */
  notExecuted?: boolean
  cause?: unknown
}

export class ApiError extends Error {
  readonly kind: ApiErrorKind
  readonly status: number | undefined
  readonly fieldErrors: Readonly<Record<string, string[]>>
  readonly traceId: string | undefined
  readonly retryAfterSeconds: number | undefined
  readonly notExecuted: boolean

  constructor(details: ApiErrorDetails) {
    super(details.message, { cause: details.cause })
    this.name = 'ApiError'
    this.kind = details.kind
    this.status = details.status
    this.fieldErrors = details.fieldErrors ?? {}
    this.traceId = details.traceId
    this.retryAfterSeconds = details.retryAfterSeconds
    this.notExecuted = details.notExecuted ?? false
  }

  /** O mesmo erro, com a certeza de que a operação não foi executada. */
  asNotExecuted() {
    const { kind, message, status, fieldErrors, traceId, retryAfterSeconds } = this
    return new ApiError({
      kind,
      message,
      status,
      fieldErrors: { ...fieldErrors },
      traceId,
      retryAfterSeconds,
      notExecuted: true,
      cause: this,
    })
  }
}
