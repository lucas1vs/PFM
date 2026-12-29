import { zodResolver } from '@hookform/resolvers/zod'
import { useQueryClient } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { toast } from 'sonner'

import { FormDialog } from '@/components/form/form-dialog'
import { useFormAction } from '@/components/form/use-form-action'
import { parseAmount, toAmountInput } from '@/lib/amount-input'

import { TransactionFields } from './transaction-fields'
import { fieldsOf, transactionFormSchema, type EntryType, type FieldName } from './transaction-form-schema'
import { editableFieldsOf } from './transaction-view'
import { saveAndRefresh, updateTransaction, type Transaction, type TransactionChanges } from './transactions-api'

const descriptions = {
  all: 'Como ainda está pendente, tudo pode mudar, menos o tipo.',
  classification:
    'Já confirmada: só a descrição e a categoria podem mudar. Para corrigir valor, data ou fonte, estorne e registre de novo.',
  description: 'Só a descrição pode mudar.',
}

interface EditTransactionDialogProps {
  transaction: Transaction
  onClose: () => void
}

export function EditTransactionDialog({ transaction, onClose }: EditTransactionDialogProps) {
  const client = useQueryClient()
  const editable = editableFieldsOf(transaction)
  // A tela só abre esta edição quando há o que mudar.
  const mode = editable === 'none' ? 'description' : editable
  // Fora de receita, despesa e transferência só a descrição muda, e ela não depende do tipo.
  const type = transaction.type as EntryType
  const fields: FieldName[] =
    mode === 'all' ? fieldsOf(type) : mode === 'classification' ? ['description', 'categoryId'] : ['description']

  const form = useForm({
    resolver: zodResolver(transactionFormSchema(fields)),
    defaultValues: {
      amount: toAmountInput(transaction.amount),
      date: transaction.date,
      description: transaction.description ?? '',
      sourceId: transaction.sourceId,
      destinationSourceId: transaction.destinationSourceId ?? '',
      categoryId: transaction.categoryId ?? '',
      pending: false,
    },
  })

  const onSubmit = useFormAction(form, async (values) => {
    const next = { ...values, amount: parseAmount(values.amount).value }
    const current = { ...transaction, description: transaction.description ?? '' }
    // Só o que mudou: reenviar uma fonte já arquivada, por exemplo, faria a API recusar até a troca da descrição.
    const changes: TransactionChanges = Object.fromEntries(
      fields.flatMap((field) =>
        field !== 'pending' && next[field] !== current[field] ? [[field, next[field]] as const] : [],
      ),
    )

    if (Object.keys(changes).length > 0) {
      await saveAndRefresh(client, () => updateTransaction(transaction.id, changes))
      toast.success('Movimentação atualizada.')
    }
    onClose()
  })

  return (
    <FormDialog
      title="Editar movimentação"
      description={descriptions[mode]}
      submitLabel="Salvar"
      control={form.control}
      onSubmit={onSubmit}
      onClose={onClose}
    >
      <TransactionFields control={form.control} type={type} fields={fields} current={transaction} />
    </FormDialog>
  )
}
