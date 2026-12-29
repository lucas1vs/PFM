import { useQuery } from '@tanstack/react-query'
import { Plus, Tags } from 'lucide-react'
import { useId, useState } from 'react'

import { PageActions } from '@/components/layout/page-actions'
import { ListSkeleton } from '@/components/list-skeleton'
import { LoadError } from '@/components/load-error'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { EmptyState } from '@/components/ui/empty-state'
import { Label } from '@/components/ui/label'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'

import { categoriesQuery, type Category, type CategoryKind } from './categories-api'
import { CreateCategoryDialog } from './category-dialogs'
import { kindLabels } from './category-options'
import { CategoryRow } from './category-row'

const kinds: CategoryKind[] = ['Expense', 'Income']

export function CategoriesPage() {
  const archivedId = useId()
  const [kind, setKind] = useState<CategoryKind>('Expense')
  const [includeArchived, setIncludeArchived] = useState(false)
  const [isCreating, setIsCreating] = useState(false)
  const { data: categories, error, refetch } = useQuery(categoriesQuery({ includeArchived }))

  return (
    <Tabs value={kind} onValueChange={(value) => setKind(value as CategoryKind)} className="gap-6">
      <PageActions>
        <Button size="sm" className="px-3 sm:px-4" onClick={() => setIsCreating(true)}>
          <Plus aria-hidden />
          <span className="sr-only sm:not-sr-only">Nova categoria</span>
        </Button>
      </PageActions>

      <TabsList aria-label="Tipo de categoria">
        {kinds.map((value) => (
          <TabsTrigger key={value} value={value}>
            {kindLabels[value].many}
          </TabsTrigger>
        ))}
      </TabsList>

      <div className="flex items-center gap-3">
        <Checkbox
          id={archivedId}
          checked={includeArchived}
          onCheckedChange={(checked) => setIncludeArchived(checked === true)}
        />
        <Label htmlFor={archivedId}>Mostrar arquivadas</Label>
      </div>

      {kinds.map((value) => (
        <TabsContent key={value} value={value}>
          {categories ? (
            <CategoryList kind={value} categories={categories.filter((category) => category.kind === value)} />
          ) : error ? (
            <LoadError title="Não foi possível carregar as categorias" error={error} onRetry={() => void refetch()} />
          ) : (
            <ListSkeleton label="Carregando categorias" />
          )}
        </TabsContent>
      ))}

      {isCreating && <CreateCategoryDialog kind={kind} onClose={() => setIsCreating(false)} />}
    </Tabs>
  )
}

function CategoryList({ kind, categories }: { kind: CategoryKind; categories: Category[] }) {
  if (categories.length === 0) {
    return (
      <EmptyState
        icon={Tags}
        title={`Nenhuma categoria de ${kindLabels[kind].one}`}
        description="Crie uma categoria para organizar as movimentações."
      />
    )
  }

  return (
    <Card>
      <ul className="divide-y">
        {categories.map((category) => (
          <CategoryRow key={category.id} category={category} />
        ))}
      </ul>
    </Card>
  )
}
