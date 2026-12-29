import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { ArrowLeftRight, ChevronLeft, ChevronRight } from 'lucide-react'
import { useSearchParams } from 'react-router'

import { PageActions } from '@/components/layout/page-actions'
import { ListSkeleton } from '@/components/list-skeleton'
import { LoadError } from '@/components/load-error'
import { Button } from '@/components/ui/button'
import { EmptyState } from '@/components/ui/empty-state'
import { formatDate } from '@/lib/format'
import { cn } from '@/lib/utils'

import { filtersFromUrl, filtersToUrl } from './filters'
import { NewTransactionMenu } from './new-transaction-menu'
import { TransactionFiltersForm } from './transaction-filters'
import { TransactionList } from './transaction-list'
import { PAGE_SIZE, transactionsQuery, type TransactionFilters } from './transactions-api'

export function TransactionsPage() {
  const [params, setParams] = useSearchParams()
  const filters = filtersFromUrl(params)
  const { data, error, refetch, isPlaceholderData } = useQuery({
    ...transactionsQuery(filters),
    placeholderData: keepPreviousData,
  })

  const apply = (next: TransactionFilters) => setParams(filtersToUrl(next))

  return (
    <div className="flex flex-col gap-6">
      <PageActions>
        <NewTransactionMenu />
      </PageActions>

      {/* A chave refaz o formulário quando a URL muda por fora dele (voltar do navegador, limpar). */}
      <TransactionFiltersForm
        key={filtersToUrl({ ...filters, page: 1 }).toString()}
        filters={filters}
        onApply={apply}
        onClear={() => setParams({})}
      />

      {!data ? (
        error ? (
          <LoadError title="Não foi possível carregar as movimentações" error={error} onRetry={() => void refetch()} />
        ) : (
          <ListSkeleton label="Carregando movimentações" rows={6} />
        )
      ) : data.totalCount === 0 ? (
        <EmptyState
          icon={ArrowLeftRight}
          title="Nenhuma movimentação encontrada"
          description={`De ${formatDate(filters.from)} a ${formatDate(filters.to)}, com os filtros escolhidos.`}
        />
      ) : (
        <div
          aria-busy={isPlaceholderData}
          className={cn('flex flex-col gap-4 transition-opacity', isPlaceholderData && 'opacity-60')}
        >
          {data.items.length > 0 && <TransactionList transactions={data.items} />}
          <Pagination
            page={filters.page}
            totalCount={data.totalCount}
            onChange={(page) => apply({ ...filters, page })}
          />
        </div>
      )}
    </div>
  )
}

interface PaginationProps {
  page: number
  totalCount: number
  onChange: (page: number) => void
}

function Pagination({ page, totalCount, onChange }: PaginationProps) {
  const lastPage = Math.ceil(totalCount / PAGE_SIZE)
  // Um endereço antigo pode apontar para uma página que não existe mais: "anterior" leva para a última que existe.
  const previous = Math.min(page - 1, lastPage)

  return (
    <nav aria-label="Páginas" className="flex flex-wrap items-center justify-between gap-3">
      <p className="text-sm text-foreground-secondary" aria-live="polite">
        {totalCount === 1 ? '1 movimentação' : `${totalCount} movimentações`} · página {page} de {lastPage}
      </p>
      {(lastPage > 1 || page > 1) && (
        <div className="flex gap-2">
          <Button variant="secondary" size="sm" disabled={page <= 1} onClick={() => onChange(previous)}>
            <ChevronLeft aria-hidden />
            Anterior
          </Button>
          <Button variant="secondary" size="sm" disabled={page >= lastPage} onClick={() => onChange(page + 1)}>
            Próxima
            <ChevronRight aria-hidden />
          </Button>
        </div>
      )}
    </nav>
  )
}
