import { z } from 'zod'

import { parseAmount } from '@/lib/amount-input'
import { INVALID_DATE_MESSAGE } from '@/lib/date-input'
import { isDate, today } from '@/lib/dates'

/** Tipos que o usuário registra. Os outros são de telas próprias. */
export type EntryType = 'Income' | 'Expense' | 'Transfer'

export type FieldName =
  'amount' | 'date' | 'description' | 'sourceId' | 'destinationSourceId' | 'categoryId' | 'pending'

export function fieldsOf(type: EntryType): FieldName[] {
  const own: FieldName = type === 'Transfer' ? 'destinationSourceId' : 'categoryId'
  return ['amount', 'date', 'description', 'sourceId', own]
}

const MIN_DATE = '1900-01-01'

/**
 * Regras do `TransactionValidators` da API, só para os campos que estão na tela. As que dependem do cadastro (fonte
 * arquivada, tipo da categoria) já saem das opções, e a API confere tudo de novo.
 */
export function transactionFormSchema(fields: FieldName[]) {
  return z
    .object({
      amount: z.string(),
      date: z.string(),
      description: z.string().trim().max(200, 'Descrição deve ter no máximo 200 caracteres.'),
      sourceId: z.string(),
      destinationSourceId: z.string(),
      categoryId: z.string(),
      pending: z.boolean(),
    })
    .superRefine((values, context) => {
      const check = (field: FieldName, message: string | null | undefined | false) => {
        if (message && fields.includes(field)) context.addIssue({ code: 'custom', path: [field], message })
      }

      check('amount', parseAmount(values.amount).problem)
      check('date', values.date === '' && 'Data é obrigatória.')
      check('date', values.date !== '' && !isDate(values.date) && INVALID_DATE_MESSAGE)
      check('date', isDate(values.date) && values.date < MIN_DATE && 'Confira o ano da data.')
      check('sourceId', values.sourceId === '' && 'Fonte é obrigatória.')
      check('destinationSourceId', values.destinationSourceId === '' && 'Fonte de destino é obrigatória.')
      check(
        'destinationSourceId',
        values.destinationSourceId !== '' &&
          values.destinationSourceId === values.sourceId &&
          'A fonte de origem e a de destino devem ser diferentes.',
      )
      check('categoryId', values.categoryId === '' && 'Categoria é obrigatória.')
      check(
        'pending',
        isDate(values.date) && values.date > today() && !values.pending && 'Com data futura, marque como pendente.',
      )
    })
}

export type TransactionFormValues = z.infer<ReturnType<typeof transactionFormSchema>>
