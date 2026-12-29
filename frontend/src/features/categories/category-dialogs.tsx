import { zodResolver } from '@hookform/resolvers/zod'
import { useQueryClient } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { toast } from 'sonner'
import { z } from 'zod'

import { ConfirmDialog } from '@/components/confirm-dialog'
import { FormDialog } from '@/components/form/form-dialog'
import { TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { nameSchema } from '@/lib/name-schema'

import {
  allCategoriesKey,
  archiveCategory,
  createCategory,
  renameCategory,
  type Category,
  type CategoryItem,
  type CategoryKind,
} from './categories-api'
import { kindLabels } from './category-options'

const formSchema = z.object({ name: nameSchema })

interface CreateCategoryDialogProps {
  kind: CategoryKind
  /** Com ela, a categoria nova é uma subcategoria. */
  parent?: Category
  onClose: () => void
}

export function CreateCategoryDialog({ kind, parent, onClose }: CreateCategoryDialogProps) {
  const client = useQueryClient()
  const form = useForm({ resolver: zodResolver(formSchema), defaultValues: { name: '' } })
  const label = kindLabels[kind].one

  const onSubmit = useFormAction(form, async ({ name }) => {
    await createCategory(parent ? { name, parentId: parent.id } : { name, kind })
    await client.invalidateQueries({ queryKey: allCategoriesKey })
    toast.success(`Categoria “${name}” criada.`)
    onClose()
  })

  return (
    <FormDialog
      title={parent ? `Nova subcategoria de “${parent.name}”` : `Nova categoria de ${label}`}
      description={
        parent
          ? `Também é uma categoria de ${label}, como a principal.`
          : `Aparece ao registrar uma ${label}. O tipo não muda depois.`
      }
      submitLabel="Criar categoria"
      control={form.control}
      onSubmit={onSubmit}
      onClose={onClose}
    >
      <TextField control={form.control} name="name" label="Nome" required />
    </FormDialog>
  )
}

export function RenameCategoryDialog({ category, onClose }: { category: CategoryItem; onClose: () => void }) {
  const client = useQueryClient()
  const form = useForm({ resolver: zodResolver(formSchema), defaultValues: { name: category.name } })

  const onSubmit = useFormAction(form, async ({ name }) => {
    await renameCategory(category.id, name)
    await client.invalidateQueries({ queryKey: allCategoriesKey })
    toast.success('Categoria renomeada.')
    onClose()
  })

  return (
    <FormDialog
      title="Renomear categoria"
      description="O nome muda também nas movimentações já registradas."
      submitLabel="Salvar"
      control={form.control}
      onSubmit={onSubmit}
      onClose={onClose}
    >
      <TextField control={form.control} name="name" label="Nome" required />
    </FormDialog>
  )
}

export function ArchiveCategoryDialog({ category, onClose }: { category: CategoryItem; onClose: () => void }) {
  const client = useQueryClient()

  return (
    <ConfirmDialog
      title={`Arquivar “${category.name}”?`}
      description={
        category.parentId === null
          ? 'Ela e as subcategorias dela deixam de aparecer nas movimentações novas. O histórico não muda, e você pode reativá-la depois.'
          : 'Ela deixa de aparecer nas movimentações novas. O histórico não muda, e você pode reativá-la depois.'
      }
      confirmLabel="Arquivar"
      onConfirm={async () => {
        await archiveCategory(category.id)
        await client.invalidateQueries({ queryKey: allCategoriesKey })
        toast.success(`Categoria “${category.name}” arquivada.`)
      }}
      onClose={onClose}
    />
  )
}
