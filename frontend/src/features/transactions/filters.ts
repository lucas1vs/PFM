import { z } from 'zod'

import { INVALID_DATE_MESSAGE } from '@/lib/date-input'
import { daysBetween, isDate, monthOf, today } from '@/lib/dates'

import { MAX_PERIOD_DAYS, transactionStatuses, transactionTypes, type TransactionFilters } from './transactions-api'

/** Problema do período, com as regras da API; `null` se está certo. */
export function periodProblem(from: string, to: string) {
  if (from === '' || to === '') return 'Informe o início e o fim do período.'
  if (!isDate(from) || !isDate(to)) return INVALID_DATE_MESSAGE
  if (to < from) return 'O fim do período não pode ser anterior ao início.'
  if (daysBetween(from, to) > MAX_PERIOD_DAYS) return `O período deve ter no máximo ${MAX_PERIOD_DAYS} dias.`
  return null
}

const optional = <TSchema extends z.ZodType>(schema: TSchema) => schema.optional().catch(undefined)

/** Os filtros ficam na URL: voltar, recarregar e abrir em outra aba mantêm a mesma lista. */
const urlSchema = z.object({
  de: optional(z.iso.date()),
  ate: optional(z.iso.date()),
  tipo: optional(z.enum(transactionTypes)),
  situacao: optional(z.enum(transactionStatuses)),
  fonte: optional(z.guid()),
  categoria: optional(z.guid()),
  pagina: z.coerce.number().int().min(1).max(1_000_000).catch(1),
})

/** Valor inválido na URL é ignorado; sem período válido, vale o mês atual. */
export function filtersFromUrl(params: URLSearchParams): TransactionFilters {
  const { de, ate, tipo, situacao, fonte, categoria, pagina } = urlSchema.parse(Object.fromEntries(params))
  const hasPeriod = de !== undefined && ate !== undefined && periodProblem(de, ate) === null

  return {
    ...(hasPeriod ? { from: de, to: ate } : monthOf(today())),
    type: tipo,
    status: situacao,
    sourceId: fonte,
    categoryId: categoria,
    page: pagina,
  }
}

export function filtersToUrl({ from, to, type, status, sourceId, categoryId, page }: TransactionFilters) {
  const params = new URLSearchParams({ de: from, ate: to })
  if (type) params.set('tipo', type)
  if (status) params.set('situacao', status)
  if (sourceId) params.set('fonte', sourceId)
  if (categoryId) params.set('categoria', categoryId)
  if (page > 1) params.set('pagina', String(page))
  return params
}
