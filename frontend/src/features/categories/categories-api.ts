import { queryOptions } from '@tanstack/react-query'
import { z } from 'zod'

import { api } from '@/services/api'

const kindSchema = z.enum(['Income', 'Expense'])

const baseSchema = z.object({
  id: z.guid(),
  name: z.string(),
  kind: kindSchema,
  parentId: z.guid().nullable(),
  isGlobal: z.boolean(),
  isArchived: z.boolean(),
})

/** São no máximo dois níveis: a subcategoria não tem filhas. */
const categorySchema = baseSchema.extend({ subcategories: z.array(baseSchema) })

export type CategoryKind = z.infer<typeof kindSchema>
export type Category = z.infer<typeof categorySchema>
/** O que principal e subcategoria têm em comum. */
export type CategoryItem = z.infer<typeof baseSchema>

export const allCategoriesKey = ['categories']

/** Árvore com as categorias do usuário e as padrão (`isGlobal`). */
export const categoriesQuery = ({ includeArchived }: { includeArchived: boolean }) =>
  queryOptions({
    queryKey: [...allCategoriesKey, { includeArchived }],
    queryFn: ({ signal }) =>
      api.get('/categories', { schema: z.array(categorySchema), query: { includeArchived }, signal }),
  })

export const createCategory = (body: { name: string; kind: CategoryKind } | { name: string; parentId: string }) =>
  api.post('/categories', { body })

export const renameCategory = (id: string, name: string) => api.patch(`/categories/${id}`, { body: { name } })

export const archiveCategory = (id: string) => api.post(`/categories/${id}/archive`)

export const unarchiveCategory = (id: string) => api.post(`/categories/${id}/unarchive`)
