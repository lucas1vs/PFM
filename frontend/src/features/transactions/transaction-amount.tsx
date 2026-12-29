import { formatCurrency } from '@/lib/format'
import { cn } from '@/lib/utils'

import { amountViewOf, situationOf, typeLabelOf } from './transaction-view'
import type { Transaction } from './transactions-api'

const tones = {
  income: 'text-income',
  expense: 'text-expense',
  neutral: 'text-foreground',
  inactive: 'text-foreground-secondary',
}

/**
 * Valor da movimentação. Verde e vermelho só no que já aconteceu e vale: a pendente, a cancelada e a estornada ficam
 * apagadas, para ninguém contar com elas.
 */
export function TransactionAmount({ transaction, className }: { transaction: Transaction; className?: string }) {
  const { icon: Icon, sign, tone } = amountViewOf(transaction)
  const { label: situation } = situationOf(transaction)

  return (
    <span
      className={cn(
        'inline-flex items-center gap-1 font-medium whitespace-nowrap tabular-nums',
        tones[tone],
        className,
      )}
    >
      <Icon className="size-4 shrink-0" aria-hidden />
      <span className="sr-only">
        {typeLabelOf(transaction)} {situation.toLowerCase()}:{' '}
      </span>
      <span className={transaction.status === 'Canceled' ? 'line-through' : undefined}>
        {sign} {formatCurrency(Math.abs(transaction.amount))}
      </span>
    </span>
  )
}
