import { expect, it } from 'vitest'

import { formatCurrency, formatDate } from './format'

it.each([
  [1234.5, 'R$ 1.234,50'],
  [0, 'R$ 0,00'],
  [-10, '-R$ 10,00'],
])('formata %d em reais', (value, expected) => {
  expect(formatCurrency(value).replaceAll('\u00a0', ' ')).toBe(expected)
})

it('formata a data sem mudar o dia', () => {
  expect(formatDate('2026-12-01')).toBe('01/12/2026')
})
