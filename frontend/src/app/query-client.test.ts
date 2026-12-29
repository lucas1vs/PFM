import { expect, it } from 'vitest'

import { ApiError, type ApiErrorKind } from '@/services/api'

import { createQueryClient, shouldRetryQuery } from './query-client'

const apiError = (kind: ApiErrorKind, status?: number) => new ApiError({ kind, status, message: 'erro' })

it.each([
  ['sem conexão', apiError('network'), true],
  ['tempo esgotado', apiError('timeout'), true],
  ['erro 503', apiError('http', 503), true],
  ['sessão terminada (401)', apiError('http', 401), false],
  ['regra de negócio (422)', apiError('http', 422), false],
  ['limite de tentativas (429)', apiError('http', 429), false],
  ['resposta fora do formato', apiError('invalid-response', 200), false],
  ['erro de programação', new TypeError('x'), false],
])('consulta com %s: repetir = %s', (_, error, expected) => {
  expect(shouldRetryQuery(0, error)).toBe(expected)
  expect(shouldRetryQuery(2, error)).toBe(false)
})

it('escrita nunca é repetida sozinha', () => {
  expect(createQueryClient().getDefaultOptions().mutations?.retry).toBe(false)
})
