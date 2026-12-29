import { afterEach, beforeEach, expect, it, vi } from 'vitest'

import { fieldsOf, transactionFormSchema, type EntryType, type TransactionFormValues } from './transaction-form-schema'

beforeEach(() => vi.useFakeTimers({ now: new Date('2026-12-29T15:00:00Z') }))
afterEach(() => vi.useRealTimers())

const valid: TransactionFormValues = {
  amount: '10,00',
  date: '2026-12-29',
  description: '',
  sourceId: 'a',
  destinationSourceId: 'b',
  categoryId: 'c',
  pending: false,
}

function problemsOf(type: EntryType, changes: Partial<TransactionFormValues>) {
  const { error } = transactionFormSchema([...fieldsOf(type), 'pending']).safeParse({ ...valid, ...changes })
  return error?.issues.map(({ path, message }) => [path.join('.'), message]) ?? []
}

it('receita e despesa exigem categoria e não conhecem destino', () => {
  for (const type of ['Income', 'Expense'] as const) {
    expect(problemsOf(type, { destinationSourceId: '' })).toEqual([])
    expect(problemsOf(type, { categoryId: '' })).toEqual([['categoryId', 'Categoria é obrigatória.']])
  }
})

it('transferência exige destino diferente da origem e não conhece categoria', () => {
  expect(problemsOf('Transfer', { categoryId: '' })).toEqual([])
  expect(problemsOf('Transfer', { destinationSourceId: '' })).toEqual([
    ['destinationSourceId', 'Fonte de destino é obrigatória.'],
  ])
  expect(problemsOf('Transfer', { destinationSourceId: 'a' })).toEqual([
    ['destinationSourceId', 'A fonte de origem e a de destino devem ser diferentes.'],
  ])
})

it('com data futura, só como pendente', () => {
  expect(problemsOf('Expense', { date: '2026-12-30' })).toEqual([['pending', 'Com data futura, marque como pendente.']])
  expect(problemsOf('Expense', { date: '2026-12-30', pending: true })).toEqual([])
})

it.each([
  [{ amount: '0' }, 'amount', 'O valor deve ser maior que zero.'],
  [{ date: '' }, 'date', 'Data é obrigatória.'],
  [{ date: '0026-12-29' }, 'date', 'Confira o ano da data.'],
  [{ sourceId: '' }, 'sourceId', 'Fonte é obrigatória.'],
  [{ description: 'x'.repeat(201) }, 'description', 'Descrição deve ter no máximo 200 caracteres.'],
])('recusa %o', (changes, field, message) => {
  expect(problemsOf('Expense', changes)).toEqual([[field, message]])
})
