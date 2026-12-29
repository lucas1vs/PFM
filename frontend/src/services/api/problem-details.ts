import { z } from 'zod'

import { ApiError } from './api-error'

/** Corpo de erro da API (`application/problem+json`). Tudo opcional: um proxy pode responder outra coisa. */
const problemDetailsSchema = z.object({
  title: z.string().nullish(),
  detail: z.string().nullish(),
  errors: z.record(z.string(), z.array(z.string())).nullish(),
  traceId: z.string().nullish(),
})

export type ProblemDetails = z.infer<typeof problemDetailsSchema>

/**
 * Título do 400 do `AntiforgeryValidationFilter`. É a única marca que diferencia essa recusa de um 400 de validação;
 * se o texto mudar no backend, a renovação automática do token para de funcionar (o erro continua sendo mostrado).
 */
const CSRF_REJECTED_TITLE = 'Token CSRF ausente ou inválido.'

/** Usadas quando não há `detail`: os títulos que o próprio ASP.NET gera nesses casos vêm em inglês. */
const MESSAGES_BY_STATUS: Record<number, string> = {
  401: 'Sua sessão terminou. Entre novamente.',
  403: 'Você não tem permissão para fazer isso.',
  404: 'Registro não encontrado.',
  429: 'Muitas tentativas. Aguarde um pouco antes de tentar novamente.',
}
const VALIDATION_MESSAGE = 'Confira os dados informados.'
const SERVER_ERROR_MESSAGE = 'Ocorreu um erro inesperado. Tente novamente em instantes.'
const FALLBACK_MESSAGE = 'Não foi possível concluir a operação.'

/** Corpo que não é um ProblemDetails (ex.: página HTML de um proxy) vira um problema sem detalhes. */
export function parseProblemDetails(text: string): ProblemDetails {
  try {
    return problemDetailsSchema.parse(JSON.parse(text))
  } catch {
    return {}
  }
}

export function isCsrfRejection(status: number, problem: ProblemDetails) {
  return status === 400 && problem.title === CSRF_REJECTED_TITLE
}

export function toApiError(response: { status: number; headers: Headers }, problem: ProblemDetails) {
  const { status } = response
  const retryAfter = Number.parseInt(response.headers.get('Retry-After') ?? '', 10)

  return new ApiError({
    kind: 'http',
    status,
    message: messageFor(status, problem),
    fieldErrors: camelCaseFields(problem.errors ?? {}),
    traceId: problem.traceId ?? undefined,
    retryAfterSeconds: Number.isNaN(retryAfter) ? undefined : retryAfter,
  })
}

function messageFor(status: number, problem: ProblemDetails) {
  if (status >= 500) return problem.detail ?? SERVER_ERROR_MESSAGE
  if (problem.errors) return VALIDATION_MESSAGE
  return problem.detail ?? MESSAGES_BY_STATUS[status] ?? problem.title ?? FALLBACK_MESSAGE
}

/** O FluentValidation usa o nome da propriedade em C#: `Items[0].Amount` → `items[0].amount`. */
function camelCaseFields(errors: Record<string, string[]>) {
  return Object.fromEntries(
    Object.entries(errors).map(([field, messages]) => [
      field.replace(/(^|\.)([A-Z])/g, (_, separator: string, letter: string) => separator + letter.toLowerCase()),
      messages,
    ]),
  )
}
