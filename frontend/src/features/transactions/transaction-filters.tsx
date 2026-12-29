import { zodResolver } from '@hookform/resolvers/zod'
import { useQuery } from '@tanstack/react-query'
import { SlidersHorizontal } from 'lucide-react'
import { useId, useState } from 'react'
import { useForm } from 'react-hook-form'
import { z } from 'zod'

import { DateField } from '@/components/form/date-field'
import { SelectField } from '@/components/form/select-field'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { categoriesQuery } from '@/features/categories/categories-api'
import { categoryOptionGroups } from '@/features/categories/category-options'
import { sourceOptions } from '@/features/sources/source-types'
import { sourcesQuery } from '@/features/sources/sources-api'
import { isDate } from '@/lib/dates'
import { cn } from '@/lib/utils'

import { periodProblem } from './filters'
import { statusLabels, typeInfo } from './transaction-view'
import {
  transactionStatuses,
  transactionTypes,
  type TransactionFilters,
  type TransactionStatus,
  type TransactionType,
} from './transactions-api'

/** O campo de lista não aceita valor vazio: "sem filtro" precisa de um valor próprio. */
const ALL = 'all'

const filterSchema = z
  .object({
    from: z.string(),
    to: z.string(),
    type: z.string(),
    status: z.string(),
    sourceId: z.string(),
    categoryId: z.string(),
  })
  .superRefine(({ from, to }, context) => {
    const message = periodProblem(from, to)
    if (message) context.addIssue({ code: 'custom', path: [isDate(from) ? 'to' : 'from'], message })
  })

interface TransactionFiltersFormProps {
  filters: TransactionFilters
  onApply: (filters: TransactionFilters) => void
  onClear: () => void
}

/** Só consulta ao clicar em "Filtrar": uma data pela metade não vira uma busca. */
export function TransactionFiltersForm({ filters, onApply, onClear }: TransactionFiltersFormProps) {
  const panelId = useId()
  const [isOpen, setIsOpen] = useState(false)
  const { data: sources = [] } = useQuery(sourcesQuery({ includeArchived: true }))
  const { data: categories = [] } = useQuery(categoriesQuery({ includeArchived: true }))
  const { control, handleSubmit } = useForm({
    resolver: zodResolver(filterSchema),
    defaultValues: {
      from: filters.from,
      to: filters.to,
      type: filters.type ?? ALL,
      status: filters.status ?? ALL,
      sourceId: filters.sourceId ?? ALL,
      categoryId: filters.categoryId ?? ALL,
    },
  })

  const onSubmit = handleSubmit((values) => {
    onApply({
      from: values.from,
      to: values.to,
      type: chosen(values.type) as TransactionType | undefined,
      status: chosen(values.status) as TransactionStatus | undefined,
      sourceId: chosen(values.sourceId),
      categoryId: chosen(values.categoryId),
      page: 1,
    })
    setIsOpen(false)
  })

  return (
    <Card>
      <Button
        variant="secondary"
        className="lg:hidden"
        aria-expanded={isOpen}
        aria-controls={panelId}
        onClick={() => setIsOpen(!isOpen)}
      >
        <SlidersHorizontal aria-hidden />
        Filtros
      </Button>
      <form
        id={panelId}
        noValidate
        aria-label="Filtros"
        onSubmit={onSubmit}
        className={cn('grid gap-4 sm:grid-cols-2 lg:grid lg:grid-cols-3', !isOpen && 'hidden')}
      >
        <DateField control={control} name="from" label="De" hideOptional />
        <DateField control={control} name="to" label="Até" hideOptional />
        <SelectField
          control={control}
          name="type"
          label="Tipo"
          hideOptional
          options={[
            { value: ALL, label: 'Todos' },
            ...transactionTypes.map((value) => ({ value, label: typeInfo[value].label })),
          ]}
        />
        <SelectField
          control={control}
          name="status"
          label="Situação"
          hideOptional
          options={[
            { value: ALL, label: 'Todas' },
            ...transactionStatuses.map((value) => ({ value, label: statusLabels[value] })),
          ]}
        />
        <SelectField
          control={control}
          name="sourceId"
          label="Fonte"
          hideOptional
          options={[{ value: ALL, label: 'Todas' }]}
          groups={sourceOptions(sources)}
        />
        <SelectField
          control={control}
          name="categoryId"
          label="Categoria"
          hideOptional
          options={[{ value: ALL, label: 'Todas' }]}
          groups={categoryOptionGroups(categories)}
        />
        <div className="flex flex-wrap gap-3 sm:col-span-2 lg:col-span-3">
          <Button type="submit" size="sm">
            Filtrar
          </Button>
          <Button variant="ghost" size="sm" onClick={onClear}>
            Limpar filtros
          </Button>
        </div>
      </form>
    </Card>
  )
}

const chosen = (value: string) => (value === ALL ? undefined : value)
