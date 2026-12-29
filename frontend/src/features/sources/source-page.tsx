import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link, useParams } from 'react-router'

import { BackLink } from '@/components/back-link'
import { Detail, DetailList } from '@/components/detail-list'
import { ListSkeleton } from '@/components/list-skeleton'
import { LoadError } from '@/components/load-error'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardFooter, CardHeader, CardTitle } from '@/components/ui/card'
import { DateInput } from '@/components/ui/date-input'
import { Field } from '@/components/ui/field'
import { INVALID_DATE_MESSAGE } from '@/lib/date-input'
import { isDate, today } from '@/lib/dates'
import { formatCurrency, formatDate } from '@/lib/format'
import { errorMessage } from '@/services/api'

import { SourceActions } from './source-actions'
import { sourceGroups, sourceTypes } from './source-types'
import { balanceOnQuery, sourceQuery, type Source } from './sources-api'

export function SourcePage() {
  const { id = '' } = useParams()
  const { data: source, error, refetch } = useQuery(sourceQuery(id))

  return (
    <div className="flex flex-col gap-6">
      <BackLink to="/fontes">Todas as fontes</BackLink>
      {source ? (
        <SourceDetails source={source} />
      ) : error ? (
        <LoadError title="Não foi possível abrir a fonte" error={error} onRetry={() => void refetch()} />
      ) : (
        <ListSkeleton label="Carregando fonte" rows={2} />
      )}
    </div>
  )
}

function SourceDetails({ source }: { source: Source }) {
  const { label, group } = sourceTypes[source.type]

  return (
    <div className="grid items-start gap-6 lg:grid-cols-3">
      <Card className="lg:col-span-2">
        <div className="flex items-start justify-between gap-4">
          <CardHeader className="min-w-0">
            <h2 className="text-lg font-semibold wrap-anywhere">{source.name}</h2>
            <p className="text-sm text-foreground-secondary">{label}</p>
          </CardHeader>
          <SourceActions source={source} />
        </div>
        <DetailList>
          <Detail label="Saldo atual">
            <span className="text-lg font-semibold whitespace-nowrap tabular-nums sm:text-xl">
              {formatCurrency(source.balance)}
            </span>
          </Detail>
          <Detail label="Situação">
            <Badge variant={source.isArchived ? 'neutral' : 'success'}>
              {source.isArchived ? 'Arquivada' : 'Ativa'}
            </Badge>
          </Detail>
          <Detail label="Uso">{sourceGroups[group].title}</Detail>
        </DetailList>
        <p className="text-sm text-foreground-secondary">
          Só movimentações confirmadas entram no saldo.
          {source.isArchived && ' Arquivada, esta fonte não recebe movimentações novas.'}
        </p>
        <CardFooter>
          <Button asChild variant="secondary" size="sm">
            <Link to={`/movimentacoes?fonte=${source.id}`}>Ver movimentações</Link>
          </Button>
        </CardFooter>
      </Card>
      <BalanceOnDate sourceId={source.id} />
    </div>
  )
}

function dateProblem(date: string) {
  if (!isDate(date)) return INVALID_DATE_MESSAGE
  return date > today() ? 'A data não pode ser futura.' : 'Confira o ano da data.'
}

function BalanceOnDate({ sourceId }: { sourceId: string }) {
  const [date, setDate] = useState('')
  const isComplete = isDate(date) && date >= '1900-01-01' && date <= today()
  // Só reclama depois que a data foi digitada inteira.
  const problem = date.length < 'dd/mm/aaaa'.length || isComplete ? undefined : dateProblem(date)
  const { data, error, isFetching } = useQuery({ ...balanceOnQuery(sourceId, date), enabled: isComplete })

  return (
    <Card>
      <CardTitle className="text-base">Saldo em outra data</CardTitle>
      <Field label="Data" hint="Saldo no fim do dia escolhido, até hoje." error={problem} required>
        {(aria) => <DateInput {...aria} max={today()} value={date} onChange={setDate} />}
      </Field>
      <p aria-live="polite" className="min-h-6">
        {isComplete && isFetching && <span className="text-foreground-secondary">Consultando…</span>}
        {isComplete && !isFetching && error && <span className="text-error">{errorMessage(error)}</span>}
        {isComplete && !isFetching && data && (
          <>
            Em {formatDate(data.date)}: <strong className="tabular-nums">{formatCurrency(data.balance)}</strong>
          </>
        )}
      </p>
    </Card>
  )
}
