import { afterEach, beforeEach, expect, it, vi } from 'vitest'

import { filtersFromUrl, filtersToUrl, periodProblem } from './filters'
import type { TransactionFilters } from './transactions-api'

const ID = '73438c82-767f-4c0f-aabe-70de8ef95fd8'
const DECEMBER = { from: '2026-12-01', to: '2026-12-31', page: 1 }

beforeEach(() => vi.useFakeTimers({ now: new Date('2026-12-29T15:00:00Z') }))
afterEach(() => vi.useRealTimers())

const read = (search: string) => filtersFromUrl(new URLSearchParams(search))

it('sem nada na URL, mostra o mês atual', () => {
  expect(read('')).toEqual(DECEMBER)
})

it('ida e volta pela URL não perde nenhum filtro', () => {
  const filters: TransactionFilters = {
    from: '2026-01-01',
    to: '2026-06-30',
    type: 'Transfer',
    status: 'Pending',
    sourceId: ID,
    categoryId: ID,
    page: 3,
  }
  expect(filtersFromUrl(filtersToUrl(filters))).toEqual(filters)
})

it.each([
  ['datas invertidas', 'de=2026-12-31&ate=2026-12-01'],
  ['data que não existe', 'de=2026-02-30&ate=2026-03-01'],
  ['período maior que o da API', 'de=2024-01-01&ate=2026-12-01'],
  ['só metade do período', 'de=2026-11-01'],
  ['tipo, situação, fonte e página inventados', 'tipo=Gift&situacao=Reversed&fonte=1&pagina=-2'],
])('ignora valor inválido na URL: %s', (_, search) => {
  expect(read(search)).toEqual(DECEMBER)
})

it('aplica o limite de 366 dias da API', () => {
  expect(periodProblem('2028-01-01', '2028-12-31')).toBeNull()
  expect(periodProblem('2027-12-31', '2028-12-31')).toBe('O período deve ter no máximo 366 dias.')
  expect(periodProblem('', '2028-12-31')).toBe('Informe o início e o fim do período.')
})
