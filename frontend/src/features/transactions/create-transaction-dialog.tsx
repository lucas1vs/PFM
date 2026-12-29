import { zodResolver } from '@hookform/resolvers/zod'
import { useQueryClient } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { toast } from 'sonner'

import { FormDialog } from '@/components/form/form-dialog'
import { useFormAction } from '@/components/form/use-form-action'
import { parseAmount } from '@/lib/amount-input'
import { today } from '@/lib/dates'

import { TransactionFields } from './transaction-fields'
import { fieldsOf, transactionFormSchema, type EntryType, type TransactionFormValues } from './transaction-form-schema'
import { createTransaction, saveAndRefresh, type NewTransaction } from './transactions-api'

const texts: Record<EntryType, { title: string; description: string; submit: string; done: string }> = {
  Income: {
    title: 'Nova receita',
    description: 'Dinheiro que entra numa das suas fontes.',
    submit: 'Registrar receita',
    done: 'Receita registrada.',
  },
  Expense: {
    title: 'Nova despesa',
    description: 'Dinheiro que sai de uma das suas fontes.',
    submit: 'Registrar despesa',
    done: 'Despesa registrada.',
  },
  Transfer: {
    title: 'Nova transferência',
    description: 'Move dinheiro entre duas fontes suas. Não conta como receita nem como despesa.',
    submit: 'Transferir',
    done: 'Transferência registrada.',
  },
}

export function CreateTransactionDialog({ type, onClose }: { type: EntryType; onClose: () => void }) {
  const client = useQueryClient()
  const fields = [...fieldsOf(type), 'pending' as const]
  const form = useForm({
    resolver: zodResolver(transactionFormSchema(fields)),
    defaultValues: {
      amount: '',
      date: today(),
      description: '',
      sourceId: '',
      destinationSourceId: '',
      categoryId: '',
      pending: false,
    },
  })

  const onSubmit = useFormAction(form, async (values) => {
    await saveAndRefresh(client, () => createTransaction(toRequest(type, values)))
    toast.success(values.pending ? 'Registrada como pendente. O saldo não mudou.' : texts[type].done)
    onClose()
  })

  return (
    <FormDialog
      title={texts[type].title}
      description={texts[type].description}
      submitLabel={texts[type].submit}
      control={form.control}
      onSubmit={onSubmit}
      onClose={onClose}
    >
      <TransactionFields control={form.control} type={type} fields={fields} />
    </FormDialog>
  )
}

function toRequest(type: EntryType, values: TransactionFormValues): NewTransaction {
  const amount = parseAmount(values.amount).value
  if (amount === undefined) throw new Error('Valor não validado.')

  return {
    type,
    amount,
    date: values.date,
    description: values.description || undefined,
    sourceId: values.sourceId,
    ...(type === 'Transfer' ? { destinationSourceId: values.destinationSourceId } : { categoryId: values.categoryId }),
    pending: values.pending,
  }
}
