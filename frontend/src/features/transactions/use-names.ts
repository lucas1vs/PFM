import { useQuery } from '@tanstack/react-query'

import { categoriesQuery } from '@/features/categories/categories-api'
import { categoryNames } from '@/features/categories/category-options'
import { sourcesQuery } from '@/features/sources/sources-api'

import type { Transaction } from './transactions-api'

/** A movimentação só traz ids. Inclui os arquivados, que continuam no histórico. */
export function useNames() {
  const { data: sources } = useQuery(sourcesQuery({ includeArchived: true }))
  const { data: categories } = useQuery(categoriesQuery({ includeArchived: true }))

  const sourceNames = sources && new Map(sources.map(({ id, name }) => [id, name]))
  const names = categories && categoryNames(categories)

  return {
    // A API não lista as caixinhas entre as fontes: a que falta na lista é uma delas.
    sourceName: (id: string) => (sourceNames ? (sourceNames.get(id) ?? 'Caixinha') : '…'),
    categoryName: (id: string) => (names ? (names.get(id) ?? 'Categoria não encontrada') : '…'),
    /**
     * Pagamento de fatura e movimentação de caixinha têm regras próprias (limite do cartão, saldo da caixinha) e telas
     * próprias, em outra entrega: aqui só são mostradas.
     */
    belongsToOtherModule: ({ type, sourceId, destinationSourceId }: Transaction) =>
      type === 'CardPayment' ||
      !sourceNames?.has(sourceId) ||
      (destinationSourceId !== null && !sourceNames.has(destinationSourceId)),
    isLoaded: sources !== undefined,
  }
}

export type Names = ReturnType<typeof useNames>

/** "Nubank" ou, na transferência, "Nubank → Carteira". */
export function sourcesText({ sourceId, destinationSourceId }: Transaction, { sourceName }: Names) {
  return destinationSourceId === null
    ? sourceName(sourceId)
    : `${sourceName(sourceId)} → ${sourceName(destinationSourceId)}`
}
