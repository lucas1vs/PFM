import { describe, expect, it } from 'vitest'

import { amountViewOf, canReverse, editableFieldsOf, situationOf, typeLabelOf } from './transaction-view'
import type { Transaction } from './transactions-api'

const make = (changes: Partial<Transaction>): Transaction => ({
  id: '1',
  type: 'Expense',
  status: 'Confirmed',
  amount: 10,
  date: '2026-12-29',
  description: null,
  sourceId: 'a',
  destinationSourceId: null,
  categoryId: 'c',
  reversalOfId: null,
  reversedAt: null,
  ...changes,
})
const REVERSED = '2026-12-29T15:00:00+00:00'

describe('sinal e cor do valor', () => {
  it.each([
    ['receita entra', make({ type: 'Income' }), '+', 'income'],
    ['despesa sai', make({ type: 'Expense' }), '−', 'expense'],
    ['transferência não é uma nem outra', make({ type: 'Transfer' }), '', 'neutral'],
    ['pagamento de fatura sai, sem ser despesa', make({ type: 'CardPayment' }), '−', 'neutral'],
    ['ajuste positivo', make({ type: 'Adjustment' }), '+', 'neutral'],
    ['ajuste negativo', make({ type: 'Adjustment', amount: -10 }), '−', 'neutral'],
    ['despesa pendente não aparece como paga', make({ status: 'Pending' }), '−', 'inactive'],
    ['receita cancelada', make({ type: 'Income', status: 'Canceled' }), '+', 'inactive'],
    ['despesa estornada', make({ reversedAt: REVERSED }), '−', 'inactive'],
    ['estorno de despesa devolve o dinheiro', make({ reversalOfId: '0' }), '+', 'neutral'],
    ['estorno de receita tira o dinheiro', make({ type: 'Income', reversalOfId: '0' }), '−', 'neutral'],
    ['estorno de ajuste negativo', make({ type: 'Adjustment', amount: -10, reversalOfId: '0' }), '+', 'neutral'],
    ['estorno de transferência', make({ type: 'Transfer', reversalOfId: '0' }), '', 'neutral'],
  ])('%s', (_, transaction, sign, tone) => {
    expect(amountViewOf(transaction)).toMatchObject({ sign, tone })
  })
})

// Situação, o que pode ser editado e se pode ser estornada: o que a API aceita em cada caso.
it.each([
  ['Pendente', make({ status: 'Pending' }), 'all', false],
  ['Pendente', make({ status: 'Pending', type: 'Transfer' }), 'all', false],
  ['Pendente', make({ status: 'Pending', type: 'Adjustment' }), 'description', false],
  ['Confirmada', make({}), 'classification', true],
  ['Confirmada', make({ type: 'Transfer' }), 'description', true],
  ['Confirmada', make({ reversalOfId: '0' }), 'description', false],
  ['Estornada', make({ reversedAt: REVERSED }), 'description', false],
  ['Cancelada', make({ status: 'Canceled' }), 'none', false],
])('%s: %o', (label, transaction, editable, reversible) => {
  expect(situationOf(transaction).label).toBe(label)
  expect(editableFieldsOf(transaction)).toBe(editable)
  expect(canReverse(transaction)).toBe(reversible)
})

it('o estorno é identificado pelo tipo do original', () => {
  expect(typeLabelOf(make({ reversalOfId: '0' }))).toBe('Estorno de despesa')
})
