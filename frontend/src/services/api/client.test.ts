import { http, HttpResponse, type HttpResponseResolver } from 'msw'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { z } from 'zod'

import { server } from '@/test/server'

import { ApiError } from './api-error'
import { createApiClient } from './client'

/** Respostas copiadas do formato real da API (ProblemDetails). */
const csrfRejection = () =>
  HttpResponse.json(
    {
      title: 'Token CSRF ausente ou inválido.',
      detail: 'Obtenha um token em GET /api/v1/auth/csrf e envie-o no header X-CSRF-TOKEN.',
      status: 400,
    },
    { status: 400, headers: { 'Content-Type': 'application/problem+json' } },
  )

const problem = (status: number, body: Record<string, unknown> = {}, headers: Record<string, string> = {}) =>
  HttpResponse.json(
    { status, ...body },
    { status, headers: { 'Content-Type': 'application/problem+json', ...headers } },
  )

/** Tokens entregues por GET /auth/csrf, na ordem: token-1, token-2... */
let tokensIssued = 0

afterEach(() => {
  tokensIssued = 0
})

function setup(...handlers: Parameters<typeof server.use>) {
  server.use(
    ...handlers,
    http.get('*/api/v1/auth/csrf', () => HttpResponse.json({ token: `token-${++tokensIssued}` })),
  )
  return createApiClient({ baseUrl: '/api/v1' })
}

/** O MSW recria a requisição sem `credentials` e `redirect`: estes são conferidos no que foi passado ao `fetch`. */
function spyOnFetch() {
  return vi.spyOn(globalThis, 'fetch')
}

async function errorOf(promise: Promise<unknown>) {
  const error = await promise.then(
    () => expect.unreachable('a requisição deveria falhar'),
    (reason: unknown) => reason,
  )
  expect(error).toBeInstanceOf(ApiError)
  return error as ApiError
}

const sourceSchema = z.object({ id: z.string(), name: z.string() })

describe('leitura', () => {
  it('devolve a resposta validada, com cookies e sem token CSRF', async () => {
    const fetchSpy = spyOnFetch()
    const received = vi.fn<HttpResponseResolver>(() => HttpResponse.json({ id: '1', name: 'Carteira' }))
    const api = setup(http.get('*/api/v1/financial-sources/1', received))

    await expect(api.get('/financial-sources/1', { schema: sourceSchema })).resolves.toEqual({
      id: '1',
      name: 'Carteira',
    })

    const { request } = received.mock.calls[0]![0]
    expect(fetchSpy).toHaveBeenCalledExactlyOnceWith(
      '/api/v1/financial-sources/1',
      expect.objectContaining({ credentials: 'include', redirect: 'error' }),
    )
    expect(request.headers.has('X-CSRF-TOKEN')).toBe(false)
    expect(request.headers.has('Authorization')).toBe(false)
    expect(tokensIssued).toBe(0)
  })

  it('monta os parâmetros da URL sem os vazios', async () => {
    let search = ''
    const api = setup(
      http.get('*/api/v1/categories', ({ request }) => {
        search = new URL(request.url).search
        return HttpResponse.json([])
      }),
    )

    await api.get('/categories', {
      schema: z.array(z.unknown()),
      query: {
        kind: 'Expense',
        includeArchived: false,
        page: 0,
        search: 'pão & café',
        parentId: undefined,
        type: null,
      },
    })

    expect(search).toBe('?kind=Expense&includeArchived=false&page=0&search=p%C3%A3o+%26+caf%C3%A9')
  })

  it.each([
    ['campo faltando', () => HttpResponse.json({ id: '1' })],
    ['HTML no lugar de JSON', () => HttpResponse.html('<!doctype html><title>PFM</title>')],
    ['corpo vazio', () => new HttpResponse(null, { status: 204 })],
  ])('recusa resposta fora do formato: %s', async (_, resolver) => {
    const api = setup(http.get('*/api/v1/financial-sources/1', resolver))

    const error = await errorOf(api.get('/financial-sources/1', { schema: sourceSchema }))

    expect(error.kind).toBe('invalid-response')
  })
})

describe('escrita', () => {
  it.each(['post', 'put', 'patch', 'delete'] as const)(
    '%s envia o corpo em JSON, os cookies e o token CSRF',
    async (method) => {
      const fetchSpy = spyOnFetch()
      const received = vi.fn()
      const api = setup(
        http[method]('*/api/v1/budgets/2026-12', async ({ request }) => {
          received({
            token: request.headers.get('X-CSRF-TOKEN'),
            contentType: request.headers.get('Content-Type'),
            body: await request.json(),
          })
          return new HttpResponse(null, { status: 204 })
        }),
      )

      await expect(api[method]('/budgets/2026-12', { body: { amount: 10.5 } })).resolves.toBeUndefined()

      expect(received).toHaveBeenCalledExactlyOnceWith({
        token: 'token-1',
        contentType: 'application/json',
        body: { amount: 10.5 },
      })
      // A busca do token e a escrita: as duas precisam dos cookies.
      expect(fetchSpy.mock.calls.map(([, init]) => init?.credentials)).toEqual(['include', 'include'])
    },
  )

  it('aceita rota que responde com ou sem corpo, como o login (202 ou 204)', async () => {
    const schema = z.object({ requiresCode: z.boolean() }).optional()
    const api = setup(
      http.post('*/api/v1/auth/login', () => HttpResponse.json({ requiresCode: true }, { status: 202 }), {
        once: true,
      }),
      http.post('*/api/v1/auth/login', () => new HttpResponse(null, { status: 204 })),
    )

    await expect(api.post('/auth/login', { schema })).resolves.toEqual({ requiresCode: true })
    await expect(api.post('/auth/login', { schema })).resolves.toBeUndefined()
  })
})

describe('token CSRF', () => {
  const ok = () => new HttpResponse(null, { status: 204 })

  it('é buscado uma vez e reaproveitado, inclusive por escritas simultâneas', async () => {
    const api = setup(http.post('*/api/v1/transactions', ok))

    await Promise.all([api.post('/transactions'), api.post('/transactions')])
    await api.post('/transactions')

    expect(tokensIssued).toBe(1)
  })

  it.each([
    ['sucesso', ok],
    ['erro 500, em que a sessão atual já terminou', () => problem(500)],
  ])('é trocado depois de uma operação que muda a sessão: %s', async (_, logout) => {
    const sent: (string | null)[] = []
    const api = setup(
      http.post('*/api/v1/auth/logout', logout),
      http.post('*/api/v1/auth/login', ({ request }) => {
        sent.push(request.headers.get('X-CSRF-TOKEN'))
        return ok()
      }),
    )

    await api.post('/auth/logout', { changesSession: true }).catch(() => undefined)
    await api.post('/auth/login')

    expect(sent).toEqual(['token-2'])
  })

  it.each(['post', 'put', 'patch', 'delete'] as const)(
    '%s recusado por CSRF não é repetido: vira um erro próprio, e só outra chamada usa um token novo',
    async (method) => {
      const attempts: (string | null)[] = []
      const api = setup(
        http[method]('*/api/v1/transactions', ({ request }) => {
          const token = request.headers.get('X-CSRF-TOKEN')
          attempts.push(token)
          return token === 'token-1' ? csrfRejection() : ok()
        }),
      )

      const error = await errorOf(api[method]('/transactions'))

      expect(error).toMatchObject({ kind: 'csrf-rejected', status: 400, notExecuted: true })
      expect(attempts).toEqual(['token-1'])
      // Nem um token novo é buscado sem que o usuário peça outra vez.
      expect(tokensIssued).toBe(1)

      await api[method]('/transactions')
      expect(attempts).toEqual(['token-1', 'token-2'])
    },
  )

  it('recusado em várias escritas ao mesmo tempo: cada uma sai uma vez só', async () => {
    const attempt = vi.fn(csrfRejection)
    const api = setup(http.post('*/api/v1/transactions', attempt))

    await Promise.all([1, 2, 3].map(() => errorOf(api.post('/transactions'))))

    expect(attempt).toHaveBeenCalledTimes(3)
    expect(tokensIssued).toBe(1)
  })

  it('não repete a escrita em outros erros, nem num 400 de validação', async () => {
    const attempt = vi.fn(() => problem(400, { title: 'Dados inválidos.', errors: { Amount: ['Informe o valor.'] } }))
    const api = setup(http.post('*/api/v1/transactions', attempt))

    await errorOf(api.post('/transactions'))

    expect(attempt).toHaveBeenCalledTimes(1)
  })

  it('que falhou ao ser buscado é pedido de novo na próxima escrita', async () => {
    const attempt = vi.fn(ok)
    const api = setup(
      http.get('*/api/v1/auth/csrf', () => problem(500), { once: true }),
      http.post('*/api/v1/transactions', attempt),
    )

    const error = await errorOf(api.post('/transactions'))
    expect(error.status).toBe(500)
    expect(attempt).not.toHaveBeenCalled()

    await expect(api.post('/transactions')).resolves.toBeUndefined()
  })

  describe('com um usuário na tela', () => {
    const me = (id: string) => http.get('*/api/v1/auth/me', () => HttpResponse.json({ id }))

    it('só é usado depois de a API confirmar que a sessão é dele, uma vez por token', async () => {
      const order: string[] = []
      const api = setup(
        http.get('*/api/v1/auth/me', () => {
          order.push('de quem é a sessão')
          return HttpResponse.json({ id: 'ana' })
        }),
        http.post('*/api/v1/transactions', () => {
          order.push('escrita')
          return ok()
        }),
      )
      api.bindUser('ana')

      await api.post('/transactions')
      await api.post('/transactions')

      expect(order).toEqual(['de quem é a sessão', 'escrita', 'escrita'])
    })

    it('se outra conta entrou antes da escrita, ela nem é enviada', async () => {
      const attempt = vi.fn(ok)
      const api = setup(http.post('*/api/v1/transactions', attempt), me('bia'))
      api.bindUser('ana')

      const error = await errorOf(api.post('/transactions', { body: { amount: 10 } }))

      expect(error).toMatchObject({ kind: 'session-changed', notExecuted: true })
      expect(attempt).not.toHaveBeenCalled()
    })

    it('se outra conta entrar entre a conferência e a escrita, a API recusa o token, e nada é reenviado', async () => {
      // O cookie muda logo depois de `/auth/me` responder. A API confere o token contra o dono do cookie.
      let cookieOwner = 'ana'
      const saved: string[] = []
      const attempt = vi.fn()
      const api = setup(
        http.get('*/api/v1/auth/csrf', () => HttpResponse.json({ token: `token-de-${cookieOwner}` })),
        http.get('*/api/v1/auth/me', () => {
          const response = HttpResponse.json({ id: cookieOwner })
          cookieOwner = 'bia'
          return response
        }),
        http.post('*/api/v1/transactions', ({ request }) => {
          attempt()
          if (request.headers.get('X-CSRF-TOKEN') !== `token-de-${cookieOwner}`) return csrfRejection()
          saved.push(cookieOwner)
          return ok()
        }),
      )
      api.bindUser('ana')

      const first = await errorOf(api.post('/transactions'))
      // Mesmo que ela insista antes de a tela ser atualizada.
      const second = await errorOf(api.post('/transactions'))

      expect([first.kind, second.kind]).toEqual(['csrf-rejected', 'session-changed'])
      expect(attempt).toHaveBeenCalledTimes(1)
      expect(saved).toEqual([])
    })

    it('com a sessão encerrada, o erro é o 401, e a escrita não é enviada', async () => {
      const attempt = vi.fn(ok)
      const api = setup(
        http.post('*/api/v1/transactions', attempt),
        http.get('*/api/v1/auth/me', () => problem(401)),
      )
      api.bindUser('ana')

      const error = await errorOf(api.post('/transactions'))

      expect(error.status).toBe(401)
      expect(attempt).not.toHaveBeenCalled()
    })

    it('com falha de rede ao conferir a sessão, a escrita não é enviada, e isso fica claro no erro', async () => {
      const attempt = vi.fn(ok)
      const api = setup(
        http.post('*/api/v1/transactions', attempt),
        http.get('*/api/v1/auth/me', () => HttpResponse.error()),
      )
      api.bindUser('ana')

      const error = await errorOf(api.post('/transactions'))

      expect(error).toMatchObject({ kind: 'network', notExecuted: true })
      expect(attempt).not.toHaveBeenCalled()
    })

    it('é descartado quando a tela passa a ser de outra pessoa', async () => {
      const api = setup(http.post('*/api/v1/transactions', ok), me('bia'))
      await api.post('/transactions')

      api.bindUser('bia')
      await api.post('/transactions')

      expect(tokensIssued).toBe(2)
    })
  })

  it('nunca é gravado no navegador', async () => {
    const api = setup(http.post('*/api/v1/transactions', ok))

    await api.post('/transactions')

    expect(localStorage).toHaveLength(0)
    expect(sessionStorage).toHaveLength(0)
    expect(document.cookie).toBe('')
  })
})

describe('erros', () => {
  const failWith = (response: () => Response) => {
    const api = setup(http.get('*/api/v1/categories', response))
    return errorOf(api.get('/categories', { schema: z.unknown() }))
  }

  it('traz os erros por campo com os nomes usados nos formulários', async () => {
    const error = await failWith(() =>
      problem(400, {
        title: 'One or more validation errors occurred.',
        errors: {
          CurrentPassword: ['Senha atual incorreta.'],
          'Items[0].Amount': ['Valor inválido.'],
          type: ['Valor inválido.'],
        },
      }),
    )

    expect(error).toMatchObject({ kind: 'http', status: 400, message: 'Confira os dados informados.' })
    expect(error.fieldErrors).toEqual({
      currentPassword: ['Senha atual incorreta.'],
      'items[0].amount': ['Valor inválido.'],
      type: ['Valor inválido.'],
    })
  })

  it('usa a mensagem da regra de negócio enviada pela API', async () => {
    const error = await failWith(() =>
      problem(422, { title: 'Operação não permitida pela regra de negócio.', detail: 'A conta já está arquivada.' }),
    )

    expect(error.message).toBe('A conta já está arquivada.')
  })

  it.each([
    [401, 'Unauthorized', 'Sua sessão terminou. Entre novamente.'],
    [403, 'Forbidden', 'Você não tem permissão para fazer isso.'],
    [404, 'Not Found', 'Registro não encontrado.'],
    [409, 'Já existe um registro com esse nome.', 'Já existe um registro com esse nome.'],
  ])('%i sem detalhe mostra uma mensagem em português', async (status, title, message) => {
    const error = await failWith(() => problem(status, { title }))

    expect(error).toMatchObject({ status, message })
  })

  it('informa quanto esperar num 429', async () => {
    const error = await failWith(() =>
      problem(429, { detail: 'Aguarde um pouco antes de tentar novamente.' }, { 'Retry-After': '42' }),
    )

    expect(error).toMatchObject({ status: 429, retryAfterSeconds: 42 })
  })

  it('guarda o traceId de um erro interno, com mensagem genérica', async () => {
    const error = await failWith(() => problem(500, { title: 'Internal Server Error', traceId: '00-abc-01' }))

    expect(error).toMatchObject({
      status: 500,
      traceId: '00-abc-01',
      message: 'Ocorreu um erro inesperado. Tente novamente em instantes.',
    })
  })

  it('entende erro que não veio da API, como a página de um proxy', async () => {
    const error = await failWith(() => HttpResponse.html('<h1>502 Bad Gateway</h1>', { status: 502 }))

    expect(error).toMatchObject({
      kind: 'http',
      status: 502,
      message: 'Ocorreu um erro inesperado. Tente novamente em instantes.',
    })
  })

  it('separa falta de conexão de erro da API', async () => {
    const error = await failWith(() => HttpResponse.error())

    expect(error).toMatchObject({ kind: 'network', status: undefined })
  })

  it('desiste quando a API demora demais', async () => {
    server.use(http.get('*/api/v1/categories', () => new Promise<never>(() => {})))
    const api = createApiClient({ baseUrl: '/api/v1', timeoutMs: 20 })

    const error = await errorOf(api.get('/categories', { schema: z.unknown() }))

    expect(error.kind).toBe('timeout')
  })

  it('cancelamento por quem chamou não vira erro da API', async () => {
    const api = setup(http.get('*/api/v1/categories', () => new Promise<never>(() => {})))
    const controller = new AbortController()

    const request = api.get('/categories', { schema: z.unknown(), signal: controller.signal })
    controller.abort()

    await expect(request).rejects.toMatchObject({ name: 'AbortError' })
  })
})
