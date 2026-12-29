import { http, HttpResponse } from 'msw'
import { setupServer } from 'msw/node'

import { createFakeApi, type FakeApi } from './fake-api'

const PREFIX = '/api/v1'

export const server = setupServer()

/** Liga a API de mentira ao servidor do MSW, com a Ana já logada (ou ninguém, com `loggedIn: false`). */
export function startFakeApi({ loggedIn = true } = {}): FakeApi {
  const api = createFakeApi()
  if (loggedIn) api.state.session = api.ana
  server.use(
    http.all(`*${PREFIX}/*`, async ({ request }) => {
      const url = new URL(request.url)
      const text = await request.text()
      const { status, body, headers } = api.handle({
        method: request.method,
        path: url.pathname.slice(PREFIX.length),
        query: url.searchParams,
        body: text === '' ? undefined : JSON.parse(text),
        csrfToken: request.headers.get('X-CSRF-TOKEN'),
      })
      // Status 0 é a conexão que cai sem resposta.
      if (status === 0) return HttpResponse.error()
      return body === undefined
        ? new HttpResponse(null, { status, headers })
        : HttpResponse.json(body as Record<string, unknown>, { status, headers })
    }),
  )
  return api
}
