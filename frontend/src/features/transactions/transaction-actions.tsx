import { useQueryClient } from '@tanstack/react-query'
import { Ban, Check, Pencil, Undo2 } from 'lucide-react'
import { useState } from 'react'
import { toast } from 'sonner'

import { ConfirmDialog } from '@/components/confirm-dialog'
import { Button } from '@/components/ui/button'
import { today } from '@/lib/dates'
import { formatCurrency, formatDate } from '@/lib/format'

import { EditTransactionDialog } from './edit-transaction-dialog'
import { ReverseTransactionDialog } from './reverse-transaction-dialog'
import { canReverse, editableFieldsOf } from './transaction-view'
import { cancelTransaction, confirmTransaction, saveAndRefresh, type Transaction } from './transactions-api'

/** Só as operações que a API aceita na situação atual. */
export function TransactionActions({ transaction }: { transaction: Transaction }) {
  const client = useQueryClient()
  const [dialog, setDialog] = useState<'edit' | 'confirm' | 'cancel' | 'reverse' | null>(null)
  const close = () => setDialog(null)
  const isPending = transaction.status === 'Pending'
  const isFuture = transaction.date > today()

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap gap-3">
        {isPending && (
          <Button size="sm" disabled={isFuture} onClick={() => setDialog('confirm')}>
            <Check aria-hidden />
            Confirmar
          </Button>
        )}
        {editableFieldsOf(transaction) !== 'none' && (
          <Button size="sm" variant="secondary" onClick={() => setDialog('edit')}>
            <Pencil aria-hidden />
            Editar
          </Button>
        )}
        {isPending && (
          <Button size="sm" variant="destructive" onClick={() => setDialog('cancel')}>
            <Ban aria-hidden />
            Cancelar movimentação
          </Button>
        )}
        {canReverse(transaction) && (
          <Button size="sm" variant="destructive" onClick={() => setDialog('reverse')}>
            <Undo2 aria-hidden />
            Estornar
          </Button>
        )}
      </div>
      {isPending && isFuture && (
        <p className="text-sm text-foreground-secondary">
          Pode ser confirmada a partir de {formatDate(transaction.date)}. Se já aconteceu, edite a data antes.
        </p>
      )}

      {dialog === 'edit' && <EditTransactionDialog transaction={transaction} onClose={close} />}
      {dialog === 'reverse' && <ReverseTransactionDialog transaction={transaction} onClose={close} />}
      {dialog === 'confirm' && (
        <ConfirmDialog
          title="Confirmar movimentação?"
          description={`O valor de ${formatCurrency(Math.abs(transaction.amount))} passa a contar no saldo. Depois disso, só um estorno desfaz.`}
          confirmLabel="Confirmar"
          onConfirm={async () => {
            await saveAndRefresh(client, () => confirmTransaction(transaction.id))
            toast.success('Movimentação confirmada.')
          }}
          onClose={close}
        />
      )}
      {dialog === 'cancel' && (
        <ConfirmDialog
          title="Cancelar movimentação?"
          description="Ela fica no histórico como cancelada e não pode mais ser alterada nem confirmada. O saldo não muda."
          confirmLabel="Cancelar movimentação"
          destructive
          onConfirm={async () => {
            await saveAndRefresh(client, () => cancelTransaction(transaction.id))
            toast.success('Movimentação cancelada.')
          }}
          onClose={close}
        />
      )}
    </div>
  )
}
