import { useQuery } from '@tanstack/react-query'
import { useWatch, type Control } from 'react-hook-form'
import { Link } from 'react-router'

import { CheckboxField } from '@/components/form/checkbox-field'
import { DateField } from '@/components/form/date-field'
import { SelectField } from '@/components/form/select-field'
import { TextField } from '@/components/form/text-field'
import { Alert } from '@/components/ui/alert'
import { categoriesQuery } from '@/features/categories/categories-api'
import { categoryOptions } from '@/features/categories/category-options'
import { sourceOptions } from '@/features/sources/source-types'
import { sourcesQuery } from '@/features/sources/sources-api'
import { errorMessage } from '@/services/api'

import type { EntryType, FieldName, TransactionFormValues } from './transaction-form-schema'

interface TransactionFieldsProps {
  control: Control<TransactionFormValues>
  type: EntryType
  fields: FieldName[]
  /** Na edição, o que já estava escolhido continua na lista mesmo arquivado. */
  current?: { sourceId: string; destinationSourceId: string | null; categoryId: string | null }
}

const sourceLabels: Record<EntryType, string> = {
  Income: 'Fonte que recebe',
  Expense: 'Fonte usada',
  Transfer: 'De',
}

export function TransactionFields({ control, type, fields, current }: TransactionFieldsProps) {
  const sources = useQuery(sourcesQuery({ includeArchived: true }))
  const categories = useQuery(categoriesQuery({ includeArchived: true }))
  const originId = useWatch({ control, name: 'sourceId' })
  const has = (field: FieldName) => fields.includes(field)

  const currentIds = [current?.sourceId, current?.destinationSourceId, current?.categoryId]
  const usableSources = (sources.data ?? []).filter(({ id, isArchived }) => !isArchived || currentIds.includes(id))
  const usableCategories = (categories.data ?? [])
    .filter(({ kind }) => kind === type)
    .map((category) => ({
      ...category,
      subcategories: category.subcategories.filter(
        ({ id, isArchived }) => (!isArchived && !category.isArchived) || currentIds.includes(id),
      ),
    }))
    .filter(({ id, isArchived, subcategories }) => !isArchived || currentIds.includes(id) || subcategories.length > 0)

  const loadError = sources.error ?? categories.error
  const missing = has('sourceId') && sources.data !== undefined && missingSources(type, usableSources.length)

  return (
    <>
      {loadError && (
        <Alert variant="error" title="Não foi possível carregar as opções">
          {errorMessage(loadError)}
        </Alert>
      )}
      {missing && (
        <Alert variant="warning" title={missing}>
          <Link to="/fontes" className="text-primary-hover hover:underline">
            Ir para fontes financeiras
          </Link>
        </Alert>
      )}
      {has('amount') && (
        <TextField
          control={control}
          name="amount"
          label="Valor (R$)"
          placeholder="0,00"
          inputMode="decimal"
          autoComplete="off"
          required
        />
      )}
      {has('date') && <DateField control={control} name="date" label="Data" required />}
      {has('sourceId') && (
        <SelectField
          control={control}
          name="sourceId"
          label={sourceLabels[type]}
          groups={sourceOptions(usableSources)}
          disabled={!sources.data}
          required
        />
      )}
      {has('destinationSourceId') && (
        <SelectField
          control={control}
          name="destinationSourceId"
          label="Para"
          groups={sourceOptions(usableSources.filter(({ id }) => id !== originId))}
          disabled={!sources.data}
          required
        />
      )}
      {has('categoryId') && (
        <SelectField
          control={control}
          name="categoryId"
          label="Categoria"
          options={categoryOptions(usableCategories)}
          disabled={!categories.data}
          required
        />
      )}
      {has('description') && <TextField control={control} name="description" label="Descrição" autoComplete="off" />}
      {has('pending') && (
        <CheckboxField
          control={control}
          name="pending"
          label="Registrar como pendente"
          hint="Ainda não aconteceu: só entra no saldo quando você confirmar."
        />
      )}
    </>
  )
}

function missingSources(type: EntryType, count: number) {
  if (type === 'Transfer') return count < 2 && 'Para transferir, você precisa de duas fontes ativas.'
  return count === 0 && 'Cadastre uma fonte financeira ativa antes.'
}
