import { afterEach, expect, it, vi } from 'vitest'

import { daysBetween, monthOf, today } from './dates'

afterEach(() => vi.useRealTimers())

it.each([
  // 23h59 em Brasília ainda é o mesmo dia, embora em UTC já seja o seguinte.
  ['2026-12-30T02:59:00Z', '2026-12-29'],
  ['2026-12-30T03:00:00Z', '2026-12-30'],
])('em %s, hoje é %s, o dia de Brasília', (instant, expected) => {
  vi.useFakeTimers({ now: new Date(instant) })
  expect(today()).toBe(expected)
})

it.each([
  ['2026-12-29', '2026-12-01', '2026-12-31'],
  ['2026-02-10', '2026-02-01', '2026-02-28'],
  ['2028-02-10', '2028-02-01', '2028-02-29'],
])('mês de %s: de %s a %s', (date, from, to) => {
  expect(monthOf(date)).toEqual({ from, to })
})

it('conta o primeiro e o último dia do período', () => {
  expect(daysBetween('2026-12-29', '2026-12-29')).toBe(1)
  expect(daysBetween('2026-01-01', '2026-12-31')).toBe(365)
})
