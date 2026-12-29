import { Link, useLocation } from 'react-router'

import { Badge } from '@/components/ui/badge'
import { Card } from '@/components/ui/card'
import { useMediaQuery } from '@/hooks/use-media-query'
import { formatDate } from '@/lib/format'

import { TransactionAmount } from './transaction-amount'
import { situationOf, typeLabelOf } from './transaction-view'
import type { Transaction } from './transactions-api'
import { sourcesText, useNames, type Names } from './use-names'

/** Igual ao breakpoint `xl` do Tailwind: abaixo dele, as cinco colunas ficam apertadas, e a tabela vira uma lista. */
const TABLE_QUERY = '(min-width: 80rem)'

interface ItemProps {
  transaction: Transaction
  names: Names
}

export function TransactionList({ transactions }: { transactions: Transaction[] }) {
  const names = useNames()
  const isWide = useMediaQuery(TABLE_QUERY)

  if (!isWide) {
    return (
      <Card>
        <ul className="divide-y" aria-label="Movimentações">
          {transactions.map((transaction) => (
            <TransactionItem key={transaction.id} transaction={transaction} names={names} />
          ))}
        </ul>
      </Card>
    )
  }

  return (
    <Card className="p-0 md:p-0">
      <table className="w-full table-fixed text-sm">
        <caption className="sr-only">Movimentações, da mais recente para a mais antiga</caption>
        <thead>
          <tr className="border-b text-left text-foreground-secondary *:px-4 *:py-3 *:font-medium">
            <th scope="col" className="w-28">
              Data
            </th>
            <th scope="col">Descrição</th>
            <th scope="col">Fonte</th>
            <th scope="col" className="w-32">
              Situação
            </th>
            <th scope="col" className="w-56 text-right">
              Valor
            </th>
          </tr>
        </thead>
        <tbody className="divide-y">
          {transactions.map((transaction) => (
            <TransactionRow key={transaction.id} transaction={transaction} names={names} />
          ))}
        </tbody>
      </table>
    </Card>
  )
}

function TransactionRow({ transaction, names }: ItemProps) {
  return (
    <tr className="*:px-4 *:py-3 hover:bg-surface-elevated">
      <td className="text-foreground-secondary tabular-nums">{formatDate(transaction.date)}</td>
      <td>
        <TransactionLink transaction={transaction} />
        <p className="truncate text-foreground-secondary">{classification(transaction, names)}</p>
      </td>
      <td className="wrap-anywhere">{sourcesText(transaction, names)}</td>
      <td>
        <SituationBadge transaction={transaction} />
      </td>
      <td className="text-right">
        <TransactionAmount transaction={transaction} />
      </td>
    </tr>
  )
}

function TransactionItem({ transaction, names }: ItemProps) {
  return (
    <li className="flex flex-col gap-2 py-4 first:pt-0 last:pb-0">
      <div className="flex items-start justify-between gap-3">
        <div className="min-w-0">
          <TransactionLink transaction={transaction} />
          <p className="text-sm wrap-anywhere text-foreground-secondary">{classification(transaction, names)}</p>
        </div>
        <SituationBadge transaction={transaction} />
      </div>
      <p className="text-sm wrap-anywhere text-foreground-secondary">{sourcesText(transaction, names)}</p>
      <div className="flex flex-wrap items-center justify-between gap-x-3 text-sm">
        <span className="text-foreground-secondary tabular-nums">{formatDate(transaction.date)}</span>
        <TransactionAmount transaction={transaction} className="text-base" />
      </div>
    </li>
  )
}

function TransactionLink({ transaction }: { transaction: Transaction }) {
  // A página de detalhes devolve à mesma lista, com os mesmos filtros.
  const { search } = useLocation()

  return (
    <Link
      to={`/movimentacoes/${transaction.id}`}
      state={{ listSearch: search }}
      className="block truncate font-medium hover:underline"
    >
      {transaction.description ?? 'Sem descrição'}
    </Link>
  )
}

export function SituationBadge({ transaction }: { transaction: Transaction }) {
  const { label, variant } = situationOf(transaction)
  return <Badge variant={variant}>{label}</Badge>
}

const classification = (transaction: Transaction, { categoryName }: Names) =>
  transaction.categoryId === null
    ? typeLabelOf(transaction)
    : `${typeLabelOf(transaction)} · ${categoryName(transaction.categoryId)}`
