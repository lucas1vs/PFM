import { useQuery } from '@tanstack/react-query'
import { Link, useLocation, useParams } from 'react-router'
import { z } from 'zod'

import { BackLink } from '@/components/back-link'
import { Detail, DetailList } from '@/components/detail-list'
import { ListSkeleton } from '@/components/list-skeleton'
import { LoadError } from '@/components/load-error'
import { Card } from '@/components/ui/card'
import { formatDate } from '@/lib/format'

import { TransactionActions } from './transaction-actions'
import { TransactionAmount } from './transaction-amount'
import { SituationBadge } from './transaction-list'
import { situationOf, typeLabelOf } from './transaction-view'
import { transactionQuery, type Transaction } from './transactions-api'
import { useNames } from './use-names'

const stateSchema = z.object({ listSearch: z.string() }).catch({ listSearch: '' })

export function TransactionPage() {
  const { id = '' } = useParams()
  const { listSearch } = stateSchema.parse(useLocation().state)
  const { data: transaction, error, refetch } = useQuery(transactionQuery(id))

  return (
    <div className="flex flex-col gap-6">
      <BackLink to={`/movimentacoes${listSearch}`}>Todas as movimentações</BackLink>
      {transaction ? (
        <TransactionDetails transaction={transaction} />
      ) : error ? (
        <LoadError title="Não foi possível abrir a movimentação" error={error} onRetry={() => void refetch()} />
      ) : (
        <ListSkeleton label="Carregando movimentação" rows={2} />
      )}
    </div>
  )
}

function TransactionDetails({ transaction }: { transaction: Transaction }) {
  const { sourceName, categoryName, belongsToOtherModule, isLoaded } = useNames()
  const { sourceId, destinationSourceId, categoryId, reversalOfId } = transaction

  return (
    <Card className="max-w-3xl gap-6">
      <div className="flex flex-col gap-2">
        <h2 className="text-lg font-semibold wrap-anywhere">{transaction.description ?? 'Sem descrição'}</h2>
        <TransactionAmount transaction={transaction} className="text-lg sm:text-xl" />
      </div>
      <DetailList>
        <Detail label="Tipo">{typeLabelOf(transaction)}</Detail>
        <Detail label="Data">{formatDate(transaction.date)}</Detail>
        <Detail label="Situação">
          <SituationBadge transaction={transaction} />
          <p className="mt-2 text-sm text-foreground-secondary">{situationOf(transaction).explanation}</p>
        </Detail>
        {categoryId !== null && <Detail label="Categoria">{categoryName(categoryId)}</Detail>}
        {destinationSourceId === null ? (
          <Detail label="Fonte">{sourceName(sourceId)}</Detail>
        ) : (
          <>
            <Detail label="De">{sourceName(sourceId)}</Detail>
            <Detail label="Para">{sourceName(destinationSourceId)}</Detail>
          </>
        )}
        {reversalOfId !== null && (
          <Detail label="Desfaz">
            <Link to={`/movimentacoes/${reversalOfId}`} className="text-primary-hover hover:underline">
              Ver a movimentação original
            </Link>
          </Detail>
        )}
      </DetailList>
      {/* Antes das fontes carregarem não dá para saber de qual módulo ela é. */}
      {isLoaded &&
        (belongsToOtherModule(transaction) ? (
          <p className="text-sm text-foreground-secondary">
            Esta movimentação é de um cartão ou de uma caixinha e será alterada na tela dele, que ainda não está
            disponível.
          </p>
        ) : (
          <TransactionActions transaction={transaction} />
        ))}
    </Card>
  )
}
