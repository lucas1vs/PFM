import { z } from 'zod'

import { ApiError } from './api-error'
import { createCsrfTokenStore } from './csrf-token'
import { isCsrfRejection, parseProblemDetails, toApiError } from './problem-details'

/** Caminho dentro da API, sem o prefixo: `/transactions`. */
export type ApiPath = `/${string}`

type QueryValue = string | number | boolean | null | undefined

export interface RequestOptions {
  /** Parâmetros da URL. `null` e `undefined` ficam de fora. */
  query?: Record<string, QueryValue>
  signal?: AbortSignal
}

export interface WriteOptions extends RequestOptions {
  body?: unknown
  /**
   * Marque em login, confirmação do código, troca de senha e logout. O token CSRF é descartado ao final, com sucesso
   * ou erro: um logout com 500, por exemplo, encerra a sessão atual mesmo assim.
   */
  changesSession?: boolean
}

/** Com `schema`, a resposta é validada e tipada por ele. */
interface WithSchema<TSchema extends z.ZodType> {
  schema: TSchema
}

interface WriteMethod {
  <TSchema extends z.ZodType>(path: ApiPath, options: WriteOptions & WithSchema<TSchema>): Promise<z.output<TSchema>>
  /** Sem `schema`, o corpo da resposta é ignorado. */
  (path: ApiPath, options?: WriteOptions): Promise<void>
}

export interface ApiClient {
  get<TSchema extends z.ZodType>(
    path: ApiPath,
    options: RequestOptions & WithSchema<TSchema>,
  ): Promise<z.output<TSchema>>
  post: WriteMethod
  put: WriteMethod
  patch: WriteMethod
  delete: WriteMethod
  /**
   * Informa de quem são os dados na tela (`null` sem sessão). Toda escrita sai com um token emitido para esse usuário;
   * se o cookie já for de outra conta, ela nem é enviada.
   */
  bindUser(userId: string | null): void
}

interface ApiClientConfig {
  baseUrl: string
  timeoutMs?: number
}

type Method = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'

/** Resposta já lida por inteiro: conexão que cai no meio do corpo também passa pelo tratamento do `send`. */
export interface ApiResponse {
  ok: boolean
  status: number
  headers: Headers
  text: string
}

type InternalOptions = WriteOptions & Partial<WithSchema<z.ZodType>>

const CSRF_HEADER = 'X-CSRF-TOKEN'
const DEFAULT_TIMEOUT_MS = 30_000

const csrfResponseSchema = z.object({ token: z.string().min(1) })
const currentUserSchema = z.object({ id: z.string() })

export function createApiClient({ baseUrl, timeoutMs = DEFAULT_TIMEOUT_MS }: ApiClientConfig): ApiClient {
  let boundUserId: string | null = null

  /**
   * A API só aceita o token junto com a sessão do usuário para quem ele foi emitido. Conferindo de quem é a sessão
   * depois de recebê-lo, e antes de usá-lo, sabe-se que o token é do usuário desta tela. Se o cookie mudar depois disso,
   * é a própria API que recusa a escrita: não sobra intervalo em que os dados de um caiam na conta de outro.
   */
  const csrf = createCsrfTokenStore(async () => {
    const userId = boundUserId
    const response = await send('GET', '/auth/csrf', {})
    if (!response.ok) throw toApiError(response, parseProblemDetails(response.text))
    const { token } = parseBody(response, csrfResponseSchema)
    if (userId !== null) await ensureCookieBelongsTo(userId)
    return token
  })

  async function send(method: Method, path: ApiPath, options: WriteOptions, csrfToken?: string): Promise<ApiResponse> {
    const headers = new Headers({ Accept: 'application/json' })
    if (options.body !== undefined) headers.set('Content-Type', 'application/json')
    if (csrfToken !== undefined) headers.set(CSRF_HEADER, csrfToken)

    const timeout = AbortSignal.timeout(timeoutMs)
    try {
      const response = await fetch(baseUrl + path + toQueryString(options.query), {
        method,
        headers,
        body: options.body === undefined ? undefined : JSON.stringify(options.body),
        credentials: 'include',
        // A API nunca redireciona; seguir um redirecionamento poderia levar o token CSRF para outro lugar.
        redirect: 'error',
        signal: options.signal ? AbortSignal.any([options.signal, timeout]) : timeout,
      })
      return { ok: response.ok, status: response.status, headers: response.headers, text: await response.text() }
    } catch (cause) {
      if (options.signal?.aborted) throw cause
      throw timeout.aborted
        ? new ApiError({ kind: 'timeout', message: 'A resposta demorou demais. Tente novamente.', cause })
        : new ApiError({
            kind: 'network',
            message: 'Não foi possível conectar ao servidor. Verifique sua conexão.',
            cause,
          })
    }
  }

  async function read(path: ApiPath, options: InternalOptions) {
    const response = await send('GET', path, options)
    if (!response.ok) throw toApiError(response, parseProblemDetails(response.text))
    return parseBody(response, options.schema)
  }

  /** O cookie é o mesmo em todas as abas: outra conta pode ter entrado sem esta tela saber. */
  async function ensureCookieBelongsTo(userId: string) {
    const response = await send('GET', '/auth/me', {})
    if (!response.ok) throw toApiError(response, parseProblemDetails(response.text))
    if (parseBody(response, currentUserSchema).id !== userId) {
      throw new ApiError({
        kind: 'session-changed',
        message: 'Outra conta entrou neste navegador. A operação não foi feita.',
      })
    }
  }

  /**
   * Uma escrita é enviada no máximo uma vez. Se o token for recusado, a sessão pode ter terminado ou ser de outra conta,
   * e quem decide se repete é o usuário, já vendo a tela atualizada: aqui só se descarta o token.
   */
  async function write(method: Method, path: ApiPath, options: InternalOptions = {}) {
    try {
      const token = await csrf.get().catch((error: unknown) => {
        // Sem token, a escrita não sai: esta falha de rede não deixa dúvida se algo foi gravado.
        throw error instanceof ApiError ? error.asNotExecuted() : error
      })
      const response = await send(method, path, options, token)
      if (response.ok) return parseBody(response, options.schema)

      const problem = parseProblemDetails(response.text)
      if (!isCsrfRejection(response.status, problem)) throw toApiError(response, problem)

      await csrf.invalidateIfCurrent(token)
      throw new ApiError({
        kind: 'csrf-rejected',
        status: response.status,
        notExecuted: true,
        message: 'Por segurança, a operação não foi feita. Confira os dados e tente de novo.',
      })
    } finally {
      if (options.changesSession) csrf.invalidate()
    }
  }

  // O tipo de retorno de cada chamada vem do schema recebido, que o parseBody já aplicou.
  const writeMethod = (method: Method) =>
    ((path: ApiPath, options?: InternalOptions) => write(method, path, options)) as WriteMethod

  return {
    get: read as ApiClient['get'],
    post: writeMethod('POST'),
    put: writeMethod('PUT'),
    patch: writeMethod('PATCH'),
    delete: writeMethod('DELETE'),
    bindUser: (userId) => {
      if (userId === boundUserId) return
      boundUserId = userId
      csrf.invalidate()
    },
  }
}

/** Corpo vazio (204) vira `undefined`; se a rota pode responder com ou sem corpo, use `schema.optional()`. */
function parseBody<TSchema extends z.ZodType>(response: ApiResponse, schema: TSchema): z.output<TSchema>
function parseBody(response: ApiResponse, schema: z.ZodType | undefined): unknown
function parseBody({ status, text }: ApiResponse, schema: z.ZodType | undefined) {
  if (!schema) return undefined

  try {
    return schema.parse(text === '' ? undefined : JSON.parse(text))
  } catch (cause) {
    throw new ApiError({
      kind: 'invalid-response',
      status,
      message: 'O servidor enviou uma resposta inesperada. Tente novamente.',
      cause,
    })
  }
}

function toQueryString(query: RequestOptions['query']) {
  const params = new URLSearchParams()
  for (const [name, value] of Object.entries(query ?? {})) {
    if (value !== null && value !== undefined) params.set(name, String(value))
  }
  return params.size > 0 ? `?${params.toString()}` : ''
}
