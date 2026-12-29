import { queryOptions } from '@tanstack/react-query'
import { z } from 'zod'

import { api } from '@/services/api'

/** Caixinhas também são fontes no domínio, mas a API não as devolve nestas rotas. */
const sourceTypeSchema = z.enum(['BankAccount', 'Cash', 'MealVoucher', 'FoodVoucher', 'TransportVoucher', 'Other'])

const sourceSchema = z.object({
  id: z.guid(),
  name: z.string(),
  type: sourceTypeSchema,
  isArchived: z.boolean(),
  createdAt: z.iso.datetime({ offset: true }),
  balance: z.number(),
})

const balanceSchema = z.object({ date: z.iso.date(), balance: z.number() })

const groupSchema = z.object({ total: z.number(), sources: z.array(z.object({ isArchived: z.boolean() })) })

/** Do `/dashboard/overview`, só os totais por grupo: o resto é do dashboard, que é de outra entrega. */
const availabilitySchema = z.object({
  current: z.object({ availability: z.object({ freeMoney: groupSchema, benefits: groupSchema }) }),
})

export type SourceType = z.infer<typeof sourceTypeSchema>
export type Source = z.infer<typeof sourceSchema>

const SOURCES_KEY = 'sources'

/** Tudo o que depende de fonte ou saldo. */
export const allSourcesKey = [SOURCES_KEY]

export const sourcesQuery = ({ includeArchived }: { includeArchived: boolean }) =>
  queryOptions({
    queryKey: [SOURCES_KEY, 'list', { includeArchived }],
    queryFn: ({ signal }) =>
      api.get('/financial-sources', { schema: z.array(sourceSchema), query: { includeArchived }, signal }),
  })

export const sourceQuery = (id: string) =>
  queryOptions({
    queryKey: [SOURCES_KEY, 'detail', id],
    queryFn: ({ signal }) => api.get(`/financial-sources/${encodeURIComponent(id)}`, { schema: sourceSchema, signal }),
  })

export const balanceOnQuery = (id: string, date: string) =>
  queryOptions({
    queryKey: [SOURCES_KEY, 'balance', id, date],
    queryFn: ({ signal }) =>
      api.get(`/financial-sources/${encodeURIComponent(id)}/balance`, {
        schema: balanceSchema,
        query: { date },
        signal,
      }),
  })

/** Totais de "uso geral" e de "benefícios", somados pela API. */
export const availabilityQuery = queryOptions({
  queryKey: [SOURCES_KEY, 'availability'],
  queryFn: async ({ signal }) =>
    (await api.get('/dashboard/overview', { schema: availabilitySchema, signal })).current.availability,
})

export const createSource = (body: { name: string; type: SourceType }) => api.post('/financial-sources', { body })

export const renameSource = (id: string, name: string) => api.patch(`/financial-sources/${id}`, { body: { name } })

export const archiveSource = (id: string) => api.post(`/financial-sources/${id}/archive`)

export const unarchiveSource = (id: string) => api.post(`/financial-sources/${id}/unarchive`)
