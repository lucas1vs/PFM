import { zodResolver } from '@hookform/resolvers/zod'
import { useQueryClient } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { toast } from 'sonner'
import { z } from 'zod'

import { DateField } from '@/components/form/date-field'
import { FormDialog } from '@/components/form/form-dialog'
import { TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { INVALID_DATE_MESSAGE } from '@/lib/date-input'
import { isDate, today } from '@/lib/dates'
import { formatCurrency } from '@/lib/format'

import { reverseTransaction, saveAndRefresh, type Transaction } from './transactions-api'

const reverseSchema = ({ date: originalDate }: Transaction) =>
  z.object({
    date: z
      .string()
      .min(1, 'Data é obrigatória.')
      .refine(isDate, { error: INVALID_DATE_MESSAGE, abort: true })
      .refine((date) => date <= today(), 'A data do estorno não pode ser futura.')
      .refine((date) => date >= originalDate, 'A data do estorno não pode ser anterior à do lançamento.'),
    description: z.string().trim().max(200, 'Descrição deve ter no máximo 200 caracteres.'),
  })

/** O estorno não apaga nada: a API cria um lançamento inverso, e os dois ficam no histórico. */
export function ReverseTransactionDialog({ transaction, onClose }: { transaction: Transaction; onClose: () => void }) {
  const client = useQueryClient()
  const form = useForm({
    resolver: zodResolver(reverseSchema(transaction)),
    defaultValues: { date: today(), description: '' },
  })

  const onSubmit = useFormAction(form, async ({ date, description }) => {
    await saveAndRefresh(client, () =>
      reverseTransaction(transaction.id, { date, description: description || undefined }),
    )
    toast.success('Movimentação estornada.')
    onClose()
  })

  return (
    <FormDialog
      title="Estornar movimentação?"
      description={`Um lançamento inverso de ${formatCurrency(Math.abs(transaction.amount))} será criado, e os dois ficam no histórico. Um estorno não pode ser desfeito.`}
      submitLabel="Estornar"
      control={form.control}
      onSubmit={onSubmit}
      onClose={onClose}
    >
      <DateField
        control={form.control}
        name="date"
        label="Data do estorno"
        min={transaction.date}
        max={today()}
        required
      />
      <TextField
        control={form.control}
        name="description"
        label="Descrição"
        hint="Sem ela, vale a da movimentação original."
        autoComplete="off"
      />
    </FormDialog>
  )
}
