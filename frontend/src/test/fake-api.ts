/**
 * API de mentira, em memória, com os formatos, os status e as mensagens da API real (conferidos em 29/12/2026, ver
 * docs/contratos-api.md). Serve aos testes de integração (MSW) e ao E2E simulado (Playwright). Ela só tem as regras que
 * as telas precisam para reagir: quem prova que o frontend e a API de verdade combinam é o `e2e-real`.
 */

export interface FakeRequest {
  method: string
  /** Sem o prefixo `/api/v1`. */
  path: string
  query: URLSearchParams
  body?: unknown
  csrfToken: string | null
}

export interface FakeResponse {
  status: number
  body?: unknown
  headers?: Record<string, string>
}

interface User {
  id: string
  name: string
  email: string
}

interface Source {
  id: string
  userId: string
  name: string
  type: string
  archivedAt: string | null
  createdAt: string
}

interface Category {
  id: string
  /** `null` nas categorias padrão. */
  userId: string | null
  name: string
  kind: 'Income' | 'Expense'
  parentId: string | null
  archivedAt: string | null
  createdAt: string
}

interface Transaction {
  id: string
  userId: string
  type: 'Income' | 'Expense' | 'Transfer' | 'Adjustment' | 'CardPayment'
  status: 'Pending' | 'Confirmed' | 'Canceled'
  amount: number
  date: string
  description: string | null
  sourceId: string
  destinationSourceId: string | null
  categoryId: string | null
  confirmedAt: string | null
  canceledAt: string | null
  reversalOfId: string | null
  reversedAt: string | null
  createdAt: string
  cardInvoiceId: string | null
}

type NewTransaction = Omit<Transaction, 'description'> & { description?: string; pending: boolean }
type Body = Record<string, unknown>

export const CODE = '123456'
export const PASSWORD = 'Uma.Senha-Forte9'
export const RESET_TOKEN = 'token-de-recuperacao'
const NOW = '2026-12-29T15:00:00.1234567+00:00'
const BENEFITS = ['MealVoucher', 'FoodVoucher', 'TransportVoucher']
const NEUTRAL_MESSAGE = 'Se os dados forem válidos, enviamos um código para o e-mail informado.'

class Refusal extends Error {
  readonly response: FakeResponse
  constructor(response: FakeResponse) {
    super()
    this.response = response
  }
}

export function problem(status: number, title: string, detail?: string, extra: Body = {}): FakeResponse {
  return {
    status,
    body: { type: 'about:blank', title, status, detail, traceId: '00-teste-00', ...extra },
    headers: { 'Content-Type': 'application/problem+json' },
  }
}

const notFound = () => new Refusal(problem(404, 'Registro não encontrado.'))
const conflict = (detail: string) => new Refusal(problem(409, 'Já existe um registro com esse nome.', detail))
const businessRule = (detail: string) =>
  new Refusal(problem(422, 'Operação não permitida pela regra de negócio.', detail))

export type FakeApi = ReturnType<typeof createFakeApi>

export function createFakeApi({ today = '2026-12-29' } = {}) {
  let lastId = 0
  const newId = () => `00000000-0000-4000-8000-${String(++lastId).padStart(12, '0')}`

  const ana: User = { id: newId(), name: 'Ana', email: 'ana@example.com' }
  const bia: User = { id: newId(), name: 'Bia', email: 'bia@example.com' }

  const state = {
    users: [ana, bia],
    /** O que o cookie HttpOnly representa: quem está logado neste navegador. */
    session: null as User | null,
    pendingLogin: null as User | null,
    sources: [] as Source[],
    categories: [] as Category[],
    transactions: [] as Transaction[],
  }
  const requests: FakeRequest[] = []
  const acceptedWrites: FakeRequest[] = []
  const overrides: { method: string; path: string; respond: () => FakeResponse }[] = []

  const globalCategories = {
    food: addCategory({ userId: null, name: 'Alimentação', kind: 'Expense' }),
    housing: addCategory({ userId: null, name: 'Moradia', kind: 'Expense' }),
    salary: addCategory({ userId: null, name: 'Salário', kind: 'Income' }),
  }

  function addSource(source: Pick<Source, 'name' | 'type'> & Partial<Source>, user = ana): Source {
    const created = { id: newId(), userId: user.id, archivedAt: null, createdAt: NOW, ...source }
    state.sources.push(created)
    return created
  }

  function addCategory(category: Pick<Category, 'name' | 'kind'> & Partial<Category>): Category {
    const created = { id: newId(), userId: ana.id, parentId: null, archivedAt: null, createdAt: NOW, ...category }
    state.categories.push(created)
    return created
  }

  function addTransaction(
    transaction: Pick<Transaction, 'type' | 'amount' | 'sourceId'> & Partial<Transaction>,
    user = ana,
  ): Transaction {
    const created: Transaction = {
      id: newId(),
      userId: user.id,
      status: 'Confirmed',
      date: today,
      description: null,
      destinationSourceId: null,
      categoryId: null,
      confirmedAt: null,
      canceledAt: null,
      reversalOfId: null,
      reversedAt: null,
      createdAt: NOW,
      cardInvoiceId: null,
      ...transaction,
    }
    state.transactions.push(created)
    return created
  }

  // ---------- Regras ----------

  /** Em centavos, para a conta ser exata. */
  function effectInCents(transaction: Transaction, sourceId: string) {
    if (transaction.status !== 'Confirmed') return 0
    const cents = Math.round(transaction.amount * 100) * (transaction.reversalOfId ? -1 : 1)
    if (transaction.destinationSourceId === sourceId) return cents
    if (transaction.sourceId !== sourceId) return 0
    return transaction.type === 'Income' || transaction.type === 'Adjustment' ? cents : -cents
  }

  const balanceOf = (sourceId: string, date = today) =>
    state.transactions
      .filter((transaction) => transaction.date <= date)
      .reduce((cents, transaction) => cents + effectInCents(transaction, sourceId), 0) / 100

  const sourceResponse = (source: Source) => ({
    ...source,
    userId: undefined,
    isArchived: source.archivedAt !== null,
    balance: balanceOf(source.id),
  })

  const categoryResponse = ({ userId, ...category }: Category): Body => ({
    ...category,
    isGlobal: userId === null,
    isArchived: category.archivedAt !== null,
    subcategories: [],
  })

  const transactionResponse = (transaction: Transaction) => ({ ...transaction, userId: undefined })

  function user() {
    if (!state.session) throw new Refusal(problem(401, 'Unauthorized'))
    return state.session
  }

  const ownSources = () => state.sources.filter(({ userId }) => userId === user().id)
  const visibleCategories = () => state.categories.filter(({ userId }) => userId === null || userId === user().id)

  function find<TItem extends { id: string }>(items: TItem[], id: unknown) {
    const item = items.find((candidate) => candidate.id === id)
    if (!item) throw notFound()
    return item
  }

  const findTransaction = (id: unknown) =>
    find(
      state.transactions.filter(({ userId }) => userId === user().id),
      id,
    )

  function usableSource(id: unknown) {
    const source = find(ownSources(), id)
    if (source.archivedAt) {
      throw businessRule(`A fonte financeira "${source.name}" está arquivada e não recebe lançamentos novos.`)
    }
    return source.id
  }

  function ensureNameIsFree(
    items: { id: string; name: string; archivedAt: string | null }[],
    name: unknown,
    what: string,
  ) {
    const taken = items.some((item) => !item.archivedAt && item.name.toLowerCase() === String(name).toLowerCase())
    if (taken) throw conflict(`Já existe uma ${what} ativa com esse nome.`)
  }

  function sessionCookie(next: User | null) {
    state.session = next
    state.pendingLogin = null
    return { status: 204 }
  }

  const csrfToken = () => `csrf-de-${state.session?.id ?? 'ninguem'}`

  // ---------- Rotas ----------

  type Handler = (request: { params: string[]; body: Body; query: URLSearchParams }) => FakeResponse

  const routes: [method: string, path: RegExp, handler: Handler][] = [
    ['GET', /^\/auth\/csrf$/, () => ({ status: 200, body: { token: csrfToken() } })],
    ['GET', /^\/auth\/me$/, () => ({ status: 200, body: user() })],
    ['POST', /^\/auth\/register$/, () => ({ status: 202, body: { message: NEUTRAL_MESSAGE } })],
    ['POST', /^\/auth\/confirm-email$/, ({ body }) => codeResult(body.code, () => ({ status: 204 }), 400)],
    ['POST', /^\/auth\/confirm-email\/resend$/, () => ({ status: 202, body: { message: NEUTRAL_MESSAGE } })],
    [
      'POST',
      /^\/auth\/login$/,
      ({ body }) => {
        const found = state.users.find(({ email }) => email === body.email)
        if (!found || body.password !== PASSWORD) return problem(401, 'Unauthorized', 'E-mail ou senha inválidos.')
        state.pendingLogin = found
        return {
          status: 202,
          body: { requiresCode: true, message: 'Enviamos um código de acesso para o seu e-mail.' },
        }
      },
    ],
    [
      'POST',
      /^\/auth\/login\/verify$/,
      ({ body }) => codeResult(body.code, () => sessionCookie(state.pendingLogin), 401),
    ],
    [
      'POST',
      /^\/auth\/login\/resend$/,
      () => ({ status: 202, body: { message: 'Enviamos um código de acesso para o seu e-mail.' } }),
    ],
    [
      'POST',
      /^\/auth\/password\/forgot$/,
      () => ({
        status: 202,
        body: { message: 'Se houver uma conta com este e-mail, enviamos as instruções para redefinir a senha.' },
      }),
    ],
    [
      'POST',
      /^\/auth\/password\/reset$/,
      ({ body }) =>
        body.token === RESET_TOKEN ? { status: 204 } : problem(400, 'Bad Request', 'Token inválido ou expirado.'),
    ],
    [
      'POST',
      /^\/auth\/password\/change$/,
      ({ body }) =>
        body.currentPassword === PASSWORD
          ? { status: 204 }
          : problem(400, 'Dados inválidos.', undefined, { errors: { currentPassword: ['Senha atual incorreta.'] } }),
    ],
    ['POST', /^\/auth\/logout$/, () => (user(), sessionCookie(null))],

    [
      'GET',
      /^\/financial-sources$/,
      ({ query }) => ({
        status: 200,
        body: ownSources()
          .filter(({ archivedAt }) => query.get('includeArchived') === 'true' || !archivedAt)
          .map(sourceResponse),
      }),
    ],
    [
      'POST',
      /^\/financial-sources$/,
      ({ body }) => {
        ensureNameIsFree(ownSources(), body.name, 'fonte financeira ou caixinha')
        const created = addSource({ name: String(body.name), type: String(body.type) }, user())
        return { status: 201, body: sourceResponse(created) }
      },
    ],
    [
      'GET',
      /^\/financial-sources\/([^/]+)$/,
      ({ params }) => ({ status: 200, body: sourceResponse(find(ownSources(), params[0])) }),
    ],
    [
      'PATCH',
      /^\/financial-sources\/([^/]+)$/,
      ({ params, body }) => {
        const source = find(ownSources(), params[0])
        const others = ownSources().filter((other) => other !== source)
        ensureNameIsFree(others, body.name, 'fonte financeira ou caixinha')
        return { status: 200, body: sourceResponse(Object.assign(source, { name: body.name })) }
      },
    ],
    [
      'GET',
      /^\/financial-sources\/([^/]+)\/balance$/,
      ({ params, query }) => {
        const { id } = find(ownSources(), params[0])
        const date = query.get('date') ?? today
        return { status: 200, body: { sourceId: id, date, balance: balanceOf(id, date) } }
      },
    ],
    ['POST', /^\/financial-sources\/([^/]+)\/(archive|unarchive)$/, ({ params }) => archive(ownSources(), params)],
    [
      'GET',
      /^\/dashboard\/overview$/,
      () => {
        const group = (isBenefit: boolean) => {
          const sources = ownSources()
            .filter(({ type }) => BENEFITS.includes(type) === isBenefit)
            .map(sourceResponse)
            .filter(({ isArchived, balance }) => !isArchived || balance !== 0)
          const cents = sources.reduce((sum, { balance }) => sum + Math.round(balance * 100), 0)
          return { total: cents / 100, sources }
        }
        return { status: 200, body: { current: { availability: { freeMoney: group(false), benefits: group(true) } } } }
      },
    ],

    [
      'GET',
      /^\/categories$/,
      ({ query }) => {
        const shown = visibleCategories().filter(
          ({ archivedAt }) => query.get('includeArchived') === 'true' || !archivedAt,
        )
        const tree = shown
          .filter(({ parentId }) => parentId === null)
          .map((category) => ({
            ...categoryResponse(category),
            subcategories: shown.filter(({ parentId }) => parentId === category.id).map(categoryResponse),
          }))
        return { status: 200, body: tree }
      },
    ],
    [
      'POST',
      /^\/categories$/,
      ({ body }) => {
        const parent = body.parentId === undefined ? null : find(visibleCategories(), body.parentId)
        const kind = parent?.kind ?? (body.kind as Category['kind'])
        const siblings = visibleCategories().filter(
          (other) => other.parentId === (parent?.id ?? null) && other.kind === kind,
        )
        ensureNameIsFree(siblings, body.name, 'categoria')
        const created = addCategory({
          userId: user().id,
          name: String(body.name),
          kind,
          parentId: parent?.id ?? null,
        })
        return { status: 201, body: categoryResponse(created) }
      },
    ],
    [
      'PATCH',
      /^\/categories\/([^/]+)$/,
      ({ params, body }) => {
        const category = find(ownCategories(), params[0])
        return { status: 200, body: categoryResponse(Object.assign(category, { name: body.name })) }
      },
    ],
    ['POST', /^\/categories\/([^/]+)\/(archive|unarchive)$/, ({ params }) => archive(ownCategories(), params)],

    [
      'GET',
      /^\/transactions$/,
      ({ query }) => {
        const [from, to] = [query.get('from'), query.get('to')]
        if (!from || !to)
          return problem(400, 'Dados inválidos.', undefined, { errors: { from: ['Período é obrigatório.'] } })
        const [type, status] = [query.get('type'), query.get('status')]
        const [sourceId, categoryId] = [query.get('sourceId'), query.get('categoryId')]
        const categoryIds = state.categories
          .filter(({ id, parentId }) => id === categoryId || parentId === categoryId)
          .map(({ id }) => id)
        const found = state.transactions
          .filter((item) => item.userId === user().id && item.date >= from && item.date <= to)
          .filter((item) => !type || item.type === type)
          .filter((item) => !status || item.status === status)
          .filter((item) => !sourceId || item.sourceId === sourceId || item.destinationSourceId === sourceId)
          .filter((item) => !categoryId || (item.categoryId !== null && categoryIds.includes(item.categoryId)))
          .sort((a, b) => b.date.localeCompare(a.date) || b.id.localeCompare(a.id))
        const [page, pageSize] = [Number(query.get('page') ?? 1), Number(query.get('pageSize') ?? 50)]
        const items = found.slice((page - 1) * pageSize, page * pageSize).map(transactionResponse)
        return { status: 200, body: { items, page, pageSize, totalCount: found.length } }
      },
    ],
    [
      'POST',
      /^\/transactions$/,
      ({ body }) => {
        const { description = null, ...entry } = body as unknown as NewTransaction
        const { type, amount, date, sourceId, destinationSourceId, categoryId, pending } = entry
        const created = addTransaction(
          {
            type,
            amount,
            date,
            description,
            sourceId: usableSource(sourceId),
            destinationSourceId: type === 'Transfer' ? usableSource(destinationSourceId) : null,
            categoryId: type === 'Transfer' ? null : find(visibleCategories(), categoryId).id,
            status: pending ? 'Pending' : 'Confirmed',
            confirmedAt: pending ? null : NOW,
          },
          user(),
        )
        return { status: 201, body: transactionResponse(created) }
      },
    ],
    [
      'GET',
      /^\/transactions\/([^/]+)$/,
      ({ params }) => ({ status: 200, body: transactionResponse(findTransaction(params[0])) }),
    ],
    [
      'PATCH',
      /^\/transactions\/([^/]+)$/,
      ({ params, body }) => {
        const transaction = findTransaction(params[0])
        if (transaction.status === 'Canceled') throw businessRule('Lançamento cancelado não pode ser alterado.')
        const changesValues = ['amount', 'date', 'sourceId', 'destinationSourceId'].some((field) => field in body)
        if (transaction.status === 'Confirmed' && changesValues) {
          throw businessRule(
            'Só um lançamento previsto pode ter valor, data ou fonte alterados. Corrija um confirmado com estorno.',
          )
        }
        const changes = 'description' in body ? { ...body, description: body.description || null } : body
        return { status: 200, body: transactionResponse(Object.assign(transaction, changes)) }
      },
    ],
    [
      'POST',
      /^\/transactions\/([^/]+)\/confirm$/,
      ({ params }) => {
        const transaction = findTransaction(params[0])
        if (transaction.status !== 'Pending') throw businessRule('Só um lançamento previsto pode ser confirmado.')
        return {
          status: 200,
          body: transactionResponse(Object.assign(transaction, { status: 'Confirmed', confirmedAt: NOW })),
        }
      },
    ],
    [
      'POST',
      /^\/transactions\/([^/]+)\/cancel$/,
      ({ params }) => {
        const transaction = findTransaction(params[0])
        if (transaction.status !== 'Pending') throw businessRule('Só um lançamento previsto pode ser cancelado.')
        return {
          status: 200,
          body: transactionResponse(Object.assign(transaction, { status: 'Canceled', canceledAt: NOW })),
        }
      },
    ],
    [
      'POST',
      /^\/transactions\/([^/]+)\/reverse$/,
      ({ params, body }) => {
        const original = findTransaction(params[0])
        if (original.reversalOfId) throw businessRule('Um estorno não pode ser estornado.')
        if (original.reversedAt) throw businessRule('O lançamento já foi estornado.')
        original.reversedAt = NOW
        const reversal = addTransaction(
          {
            ...original,
            id: newId(),
            date: typeof body.date === 'string' ? body.date : today,
            description: typeof body.description === 'string' ? body.description : original.description,
            reversalOfId: original.id,
            reversedAt: null,
          },
          user(),
        )
        return { status: 201, body: transactionResponse(reversal) }
      },
    ],
  ]

  function codeResult(code: unknown, accept: () => FakeResponse, refusedStatus: number) {
    return code === CODE ? accept() : problem(refusedStatus, 'Código recusado', 'Código inválido ou expirado.')
  }

  function ownCategories() {
    return visibleCategories().filter(({ userId }) => userId !== null)
  }

  function archive(items: { id: string; archivedAt: string | null }[], [id, operation]: string[]) {
    find(items, id).archivedAt = operation === 'archive' ? NOW : null
    return { status: 204 }
  }

  function handle(request: FakeRequest): FakeResponse {
    requests.push(request)
    const index = overrides.findIndex(({ method, path }) => method === request.method && path === request.path)
    if (index >= 0) return overrides.splice(index, 1)[0]!.respond()

    if (request.method !== 'GET' && request.csrfToken !== csrfToken()) {
      return problem(
        400,
        'Token CSRF ausente ou inválido.',
        'Obtenha um token em GET /api/v1/auth/csrf e envie-o no header X-CSRF-TOKEN.',
      )
    }
    if (request.method !== 'GET') acceptedWrites.push(request)

    for (const [method, path, handler] of routes) {
      const match = path.exec(request.path)
      if (method !== request.method || !match) continue
      try {
        return handler({ params: match.slice(1), body: (request.body ?? {}) as Body, query: request.query })
      } catch (refusal) {
        if (refusal instanceof Refusal) return refusal.response
        throw refusal
      }
    }
    throw new Error(`Rota que a API não tem: ${request.method} ${request.path}`)
  }

  return {
    handle,
    state,
    ana,
    bia,
    globalCategories,
    addSource,
    addCategory,
    addTransaction,
    balanceOf,
    /** Tudo o que o frontend pediu, na ordem. */
    requests,
    /** O corpo de cada escrita que passou pela validação do CSRF. */
    bodiesOf: (method: string, path: string) =>
      acceptedWrites.filter((request) => request.method === method && request.path === path).map(({ body }) => body),
    /** Troca a resposta da próxima chamada a uma rota. Pode ser usada mais de uma vez. */
    respondOnce: (method: string, path: string, respond: FakeResponse | (() => FakeResponse)) => {
      overrides.push({ method, path, respond: typeof respond === 'function' ? respond : () => respond })
    },
  }
}
