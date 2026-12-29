import { queryOptions, type QueryClient } from '@tanstack/react-query'
import { z } from 'zod'

import { allSourcesKey } from '@/features/sources/sources-api'
import { api, ApiError, mayHaveBeenSaved } from '@/services/api'

const typeSchema = z.enum(['Income', 'Expense', 'Transfer', 'Adjustment', 'CardPayment'])
const statusSchema = z.enum(['Pending', 'Confirmed', 'Canceled'])

const transactionSchema = z.object({
  id: z.guid(),
  type: typeSchema,
  status: statusSchema,
  amount: z.number(),
  date: z.iso.date(),
  description: z.string().nullable(),
  sourceId: z.guid(),
  destinationSourceId: z.guid().nullable(),
  categoryId: z.guid().nullable(),
  /** Id do lançamento que este estorna. */
  reversalOfId: z.guid().nullable(),
  /** Quando este lançamento foi estornado. */
  reversedAt: z.iso.datetime({ offset: true }).nullable(),
})

const pageSchema = z.object({
  items: z.array(transactionSchema),
  page: z.number(),
  pageSize: z.number(),
  totalCount: z.number(),
})

export type TransactionType = z.infer<typeof typeSchema>
export type TransactionStatus = z.infer<typeof statusSchema>
export type Transaction = z.infer<typeof transactionSchema>

export const transactionTypes = typeSchema.options
export const transactionStatuses = statusSchema.options

export const PAGE_SIZE = 20
/** Maior período que a API aceita numa consulta. */
export const MAX_PERIOD_DAYS = 366

export interface TransactionFilters {
  from: string
  to: string
  type?: TransactionType
  status?: TransactionStatus
  sourceId?: string
  categoryId?: string
  page: number
}

const TRANSACTIONS_KEY = 'transactions'

export const transactionsQuery = (filters: TransactionFilters) =>
  queryOptions({
    queryKey: [TRANSACTIONS_KEY, 'list', filters],
    queryFn: ({ signal }) =>
      api.get('/transactions', { schema: pageSchema, query: { ...filters, pageSize: PAGE_SIZE }, signal }),
  })

export const transactionQuery = (id: string) =>
  queryOptions({
    queryKey: [TRANSACTIONS_KEY, 'detail', id],
    queryFn: ({ signal }) => api.get(`/transactions/${encodeURIComponent(id)}`, { schema: transactionSchema, signal }),
  })

/** Toda operação pode mudar listas, detalhes e saldos. Nada é recalculado aqui: tudo é pedido de novo à API. */
async function refreshTransactions(client: QueryClient) {
  await Promise.all([
    client.invalidateQueries({ queryKey: [TRANSACTIONS_KEY] }),
    client.invalidateQueries({ queryKey: allSourcesKey }),
  ])
}

export interface NewTransaction {
  type: 'Income' | 'Expense' | 'Transfer'
  amount: number
  date: string
  description?: string
  sourceId: string
  destinationSourceId?: string
  categoryId?: string
  pending: boolean
}

/** Só os campos presentes mudam; descrição vazia apaga a que havia. */
export type TransactionChanges = Partial<
  Pick<NewTransaction, 'amount' | 'date' | 'description' | 'sourceId' | 'destinationSourceId' | 'categoryId'>
>

export const createTransaction = (body: NewTransaction) =>
  api.post('/transactions', { body, schema: transactionSchema })

export const updateTransaction = (id: string, body: TransactionChanges) => api.patch(`/transactions/${id}`, { body })

export const confirmTransaction = (id: string) => api.post(`/transactions/${id}/confirm`)

export const cancelTransaction = (id: string) => api.post(`/transactions/${id}/cancel`)

/** Devolve o estorno: um lançamento novo, ligado ao original. */
export const reverseTransaction = (id: string, body: { date: string; description?: string }) =>
  api.post(`/transactions/${id}/reverse`, { body, schema: transactionSchema })

/**
 * Executa uma escrita e atualiza listas e saldos. Se a resposta não chegou, a API pode ter gravado: em vez de sugerir
 * uma nova tentativa, que duplicaria o lançamento, manda conferir antes.
 */
export async function saveAndRefresh<TResult>(client: QueryClient, operation: () => Promise<TResult>) {
  try {
    const result = await operation()
    await refreshTransactions(client)
    return result
  } catch (error) {
    if (error instanceof ApiError && error.notExecuted) throw error
    // Também numa recusa (409, 422): o que está na tela pode estar desatualizado.
    void refreshTransactions(client)
    if (!mayHaveBeenSaved(error)) throw error
    throw new ApiError({ kind: 'network', message: UNKNOWN_OUTCOME_MESSAGE, cause: error })
  }
}

const UNKNOWN_OUTCOME_MESSAGE =
  'A resposta não chegou, e a operação pode ter sido registrada. Confira a lista de movimentações antes de tentar de novo.'
