import { describe, expect, it } from 'vitest'

import { createCsrfTokenStore } from './csrf-token'

describe('createCsrfTokenStore', () => {
  it('não reaproveita um token cuja busca começou antes de a sessão mudar', async () => {
    const pending: ((token: string) => void)[] = []
    const store = createCsrfTokenStore(() => new Promise((resolve) => pending.push(resolve)))

    const beforeLogin = store.get()
    store.invalidate()
    const afterLogin = store.get()
    pending[1]!('depois')
    pending[0]!('antes')

    await expect(beforeLogin).resolves.toBe('antes')
    await expect(afterLogin).resolves.toBe('depois')
    await expect(store.get()).resolves.toBe('depois')
  })

  it('não descarta um token novo por causa da recusa do antigo', async () => {
    let issued = 0
    const store = createCsrfTokenStore(() => Promise.resolve(`token-${++issued}`))

    const old = await store.get()
    await store.invalidateIfCurrent(old)
    await store.get()
    await store.invalidateIfCurrent(old)

    await expect(store.get()).resolves.toBe('token-2')
  })
})
