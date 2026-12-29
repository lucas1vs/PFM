import { expect, it } from 'vitest'

import { formatCurrency, formatDate, formatInstantDay } from './format'

it.each([
  [1234.5, 'R$ 1.234,50'],
  [0, 'R$ 0,00'],
  [-10, '-R$ 10,00'],
])('formata %d em reais', (value, expected) => {
  expect(formatCurrency(value).replaceAll('\u00a0', ' ')).toBe(expected)
})

it.each([
  ['2026-12-01', '01/12/2026'],
  ['2026-02-28', '28/02/2026'],
  ['2026-12-31', '31/12/2026'],
  ['2027-01-01', '01/01/2027'],
])('formata a data civil %s sem mudar o dia', (date, expected) => {
  expect(formatDate(date)).toBe(expected)
})

it.each([
  // O mesmo instante em três fusos: é um dia só.
  ['2026-12-30T01:00:00+00:00', '29/12/2026'],
  ['2026-12-29T22:00:00-03:00', '29/12/2026'],
  ['2026-12-30T10:00:00+09:00', '29/12/2026'],
  // Virada do ano: a meia-noite de Brasília são 3h em UTC.
  ['2027-01-01T02:59:59Z', '31/12/2026'],
  ['2027-01-01T03:00:00Z', '01/01/2027'],
])('formata o instante %s com o dia de Brasília', (instant, expected) => {
  expect(formatInstantDay(instant)).toBe(expected)
})
