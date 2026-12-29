import { useQuery } from '@tanstack/react-query'
import { Plus, Wallet } from 'lucide-react'
import { useId, useState } from 'react'
import { Link } from 'react-router'

import { PageActions } from '@/components/layout/page-actions'
import { ListSkeleton } from '@/components/list-skeleton'
import { LoadError } from '@/components/load-error'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { EmptyState } from '@/components/ui/empty-state'
import { Label } from '@/components/ui/label'
import { formatCurrency } from '@/lib/format'

import { SourceActions } from './source-actions'
import { CreateSourceDialog } from './source-dialogs'
import { groupSources, sourceGroups, sourceTypes, type SourceGroup } from './source-types'
import { availabilityQuery, sourcesQuery, type Source } from './sources-api'

export function SourcesPage() {
  const archivedId = useId()
  const [includeArchived, setIncludeArchived] = useState(false)
  const [isCreating, setIsCreating] = useState(false)
  const { data: sources, error, refetch } = useQuery(sourcesQuery({ includeArchived }))

  return (
    <div className="flex flex-col gap-6">
      <PageActions>
        <Button size="sm" className="px-3 sm:px-4" onClick={() => setIsCreating(true)}>
          <Plus aria-hidden />
          <span className="sr-only sm:not-sr-only">Nova fonte</span>
        </Button>
      </PageActions>

      <div className="flex items-center gap-3">
        <Checkbox
          id={archivedId}
          checked={includeArchived}
          onCheckedChange={(checked) => setIncludeArchived(checked === true)}
        />
        <Label htmlFor={archivedId}>Mostrar arquivadas</Label>
      </div>

      {sources ? (
        <SourceGroups sources={sources} onCreate={() => setIsCreating(true)} />
      ) : error ? (
        <LoadError title="Não foi possível carregar as fontes" error={error} onRetry={() => void refetch()} />
      ) : (
        <ListSkeleton label="Carregando fontes" />
      )}

      {isCreating && <CreateSourceDialog onClose={() => setIsCreating(false)} />}
    </div>
  )
}

function SourceGroups({ sources, onCreate }: { sources: Source[]; onCreate: () => void }) {
  if (sources.length === 0) {
    return (
      <EmptyState
        icon={Wallet}
        title="Nenhuma fonte financeira"
        description="Cadastre a primeira para registrar receitas e despesas: uma conta, a carteira ou um vale."
        action={<Button onClick={onCreate}>Criar a primeira fonte</Button>}
      />
    )
  }

  return groupSources(sources)
    .filter((group) => group.sources.length > 0)
    .map(({ group, sources: items }) => <SourceGroupCard key={group} group={group} sources={items} />)
}

/** Os dois grupos nunca são somados num número só: benefício não é dinheiro livre. */
function SourceGroupCard({ group, sources }: { group: SourceGroup; sources: Source[] }) {
  const titleId = useId()
  const { title, description } = sourceGroups[group]

  return (
    <Card role="region" aria-labelledby={titleId}>
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="flex min-w-0 flex-col gap-1">
          <h2 id={titleId} className="font-semibold">
            {title}
          </h2>
          <p className="text-sm text-foreground-secondary">{description}</p>
        </div>
        <GroupTotal group={group} />
      </div>
      <ul className="divide-y">
        {sources.map((source) => (
          <SourceRow key={source.id} source={source} />
        ))}
      </ul>
    </Card>
  )
}

/** Total calculado pela API. Se ela não responder, a lista continua útil sem ele. */
function GroupTotal({ group }: { group: SourceGroup }) {
  const { data } = useQuery(availabilityQuery)
  if (!data) return null

  const { total, sources } = group === 'general' ? data.freeMoney : data.benefits
  return (
    <div className="sm:text-right">
      <p className="text-lg font-semibold tabular-nums">
        <span className="sr-only">Total: </span>
        {formatCurrency(total)}
      </p>
      {sources.some((source) => source.isArchived) && (
        <p className="text-xs text-foreground-secondary">Inclui fontes arquivadas com saldo</p>
      )}
    </div>
  )
}

function SourceRow({ source }: { source: Source }) {
  const { label, icon: Icon } = sourceTypes[source.type]

  return (
    <li className="flex items-center gap-3 py-3 first:pt-0 last:pb-0">
      <span className="hidden size-10 shrink-0 items-center justify-center rounded-full bg-surface-elevated text-foreground-secondary sm:flex">
        <Icon className="size-5" aria-hidden />
      </span>
      <div className="flex min-w-0 flex-1 flex-col gap-1 sm:flex-row sm:items-center sm:gap-3">
        <div className="min-w-0 flex-1">
          <Link to={`/fontes/${source.id}`} className="block truncate font-medium hover:underline">
            {source.name}
          </Link>
          <p className="flex flex-wrap items-center gap-2 text-sm text-foreground-secondary">
            {label}
            {source.isArchived && <Badge>Arquivada</Badge>}
          </p>
        </div>
        <p className="font-medium whitespace-nowrap tabular-nums">
          <span className="sr-only">Saldo: </span>
          {formatCurrency(source.balance)}
        </p>
      </div>
      <SourceActions source={source} />
    </li>
  )
}
