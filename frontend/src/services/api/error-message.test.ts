import { describe, expect, it } from 'vitest'

import { ApiError, type ApiErrorKind } from './api-error'
import { errorMessage, mayHaveBeenSaved } from './error-message'

const apiError = (kind: ApiErrorKind, status?: number, retryAfterSeconds?: number) =>
  new ApiError({ kind, status, retryAfterSeconds, message: 'Mensagem da API.' })

it.each([
  ['da API', apiError('http', 422), 'Mensagem da API.'],
  ['429 sem espera informada', apiError('http', 429), 'Mensagem da API.'],
  ['429 com 1 segundo', apiError('http', 429, 1), 'Muitas tentativas. Tente de novo em 1 segundo.'],
  ['429 com 59 segundos', apiError('http', 429, 59), 'Muitas tentativas. Tente de novo em 59 segundos.'],
  ['429 com 60 segundos', apiError('http', 429, 60), 'Muitas tentativas. Tente de novo em 1 minuto.'],
  ['429 com 61 segundos', apiError('http', 429, 61), 'Muitas tentativas. Tente de novo em 2 minutos.'],
  ['de programação', new TypeError('x is undefined'), 'Ocorreu um erro inesperado. Tente novamente em instantes.'],
])('mensagem de erro %s', (_, error, expected) => {
  expect(errorMessage(error)).toBe(expected)
})

describe('escrita que pode ter sido gravada', () => {
  it.each([
    ['conexão caiu', apiError('network'), true],
    ['tempo esgotado', apiError('timeout'), true],
    ['sucesso fora do formato', apiError('invalid-response', 201), true],
    ['proxy sem resposta da API (504)', apiError('http', 504), true],
    ['recusa por regra (422)', apiError('http', 422), false],
    ['erro interno (500)', apiError('http', 500), false],
    ['token CSRF recusado', new ApiError({ kind: 'csrf-rejected', message: '', notExecuted: true }), false],
    ['rede caiu antes do envio', new ApiError({ kind: 'network', message: '', notExecuted: true }), false],
    ['erro de programação', new TypeError('x'), false],
  ])('%s: %s', (_, error, expected) => {
    expect(mayHaveBeenSaved(error)).toBe(expected)
  })
})
