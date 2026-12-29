import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Archive, ArchiveRestore, ArrowLeftRight, EllipsisVertical, Pencil, Plus } from 'lucide-react'
import { useState } from 'react'
import { Link } from 'react-router'
import { toast } from 'sonner'

import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { errorMessage } from '@/services/api'

import { allCategoriesKey, unarchiveCategory, type Category, type CategoryItem } from './categories-api'
import { ArchiveCategoryDialog, CreateCategoryDialog, RenameCategoryDialog } from './category-dialogs'

/** Categoria principal com as subcategorias logo abaixo. */
export function CategoryRow({ category }: { category: Category }) {
  return (
    <li className="py-3 first:pt-0 last:pb-0">
      <CategoryLine category={category} parent={category} />
      {category.subcategories.length > 0 && (
        <ul aria-label={`Subcategorias de ${category.name}`} className="mt-1 ml-3 border-l pl-4">
          {category.subcategories.map((sub) => (
            <li key={sub.id}>
              <CategoryLine category={sub} />
            </li>
          ))}
        </ul>
      )}
    </li>
  )
}

/** `parent` só vem na principal, que pode receber subcategorias. */
function CategoryLine({ category, parent }: { category: CategoryItem; parent?: Category }) {
  const client = useQueryClient()
  const [dialog, setDialog] = useState<'create' | 'rename' | 'archive' | null>(null)
  const close = () => setDialog(null)
  const unarchive = useMutation({
    mutationFn: async () => {
      await unarchiveCategory(category.id)
      await client.invalidateQueries({ queryKey: allCategoriesKey })
    },
    onSuccess: () => toast.success(`Categoria “${category.name}” reativada.`),
    onError: (error) => toast.error(errorMessage(error)),
  })

  return (
    <div className="flex items-center gap-3">
      <div className="flex min-w-0 flex-1 flex-wrap items-center gap-x-3 gap-y-1">
        <span className={parent ? 'font-medium wrap-anywhere' : 'text-sm wrap-anywhere'}>{category.name}</span>
        {category.isGlobal && <Badge>Padrão do PFM</Badge>}
        {category.isArchived && <Badge variant="warning">Arquivada</Badge>}
      </div>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="ghost" size="icon" aria-label={`Ações de ${category.name}`} loading={unarchive.isPending}>
            {!unarchive.isPending && <EllipsisVertical aria-hidden />}
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent>
          <DropdownMenuItem asChild>
            <Link to={`/movimentacoes?categoria=${category.id}`}>
              <ArrowLeftRight aria-hidden />
              Ver movimentações
            </Link>
          </DropdownMenuItem>
          {parent && !parent.isArchived && (
            <DropdownMenuItem onSelect={() => setDialog('create')}>
              <Plus aria-hidden />
              Criar subcategoria
            </DropdownMenuItem>
          )}
          {/* As categorias padrão são somente leitura: a API recusa qualquer alteração nelas. */}
          {!category.isGlobal && (
            <DropdownMenuItem onSelect={() => setDialog('rename')}>
              <Pencil aria-hidden />
              Renomear
            </DropdownMenuItem>
          )}
          {!category.isGlobal && !category.isArchived && (
            <DropdownMenuItem onSelect={() => setDialog('archive')}>
              <Archive aria-hidden />
              Arquivar
            </DropdownMenuItem>
          )}
          {!category.isGlobal && category.isArchived && (
            <DropdownMenuItem onSelect={() => unarchive.mutate()}>
              <ArchiveRestore aria-hidden />
              Reativar
            </DropdownMenuItem>
          )}
        </DropdownMenuContent>
      </DropdownMenu>
      {dialog === 'create' && <CreateCategoryDialog kind={category.kind} parent={parent} onClose={close} />}
      {dialog === 'rename' && <RenameCategoryDialog category={category} onClose={close} />}
      {dialog === 'archive' && <ArchiveCategoryDialog category={category} onClose={close} />}
    </div>
  )
}
