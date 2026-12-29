import AxeBuilder from '@axe-core/playwright'
import { expect, test as base, type Page } from '@playwright/test'

import { createFakeApi, type FakeApi } from '../src/test/fake-api'

/** O Chromium registra toda resposta 4xx e 5xx no console, mesmo quando a tela a trata (ex.: senha errada). */
const isHttpStatusNotice = (text: string) => text.startsWith('Failed to load resource: the server responded with')

/** Todo teste falha também com erro no console, o que inclui recurso bloqueado pela CSP. */
export const testWithCleanConsole = base.extend<{ consoleErrors: undefined }>({
  consoleErrors: [
    async ({ context }, use) => {
      const errors: string[] = []
      context.on('console', (message) => {
        if (message.type() === 'error' && !isHttpStatusNotice(message.text())) errors.push(message.text())
      })
      context.on('weberror', (error) => errors.push(error.error().message))
      await use(undefined)
      expect(errors).toEqual([])
    },
    { auto: true },
  ],
})

/**
 * E2E SIMULADO: o navegador e o build são os de verdade, mas a API é a de mentira, respondendo no lugar da rede. Prova
 * as telas e a navegação, não a integração. Os testes contra a API real ficam em `e2e-real`.
 */
export const test = testWithCleanConsole.extend<{ api: FakeApi }>({
  api: [
    async ({ context }, use) => {
      const api = createFakeApi()
      await context.clock.setFixedTime(new Date('2026-12-29T15:00:00Z'))
      await context.route('**/api/v1/**', async (route) => {
        const request = route.request()
        const url = new URL(request.url())
        const { status, body, headers } = api.handle({
          method: request.method(),
          path: url.pathname.replace('/api/v1', ''),
          query: url.searchParams,
          body: request.postDataJSON() as unknown,
          csrfToken: await request.headerValue('X-CSRF-TOKEN'),
        })
        await route.fulfill({
          status,
          headers: { 'Content-Type': 'application/json', ...headers },
          body: body === undefined ? undefined : JSON.stringify(body),
        })
      })
      await use(api)
    },
    { auto: true },
  ],
})

export const heading = (page: Page, name: string) => page.getByRole('heading', { level: 1, name })
export const isDesktop = (page: Page) => (page.viewportSize()?.width ?? 0) >= 1024

export async function openMenu(page: Page) {
  if (!isDesktop(page)) await page.getByRole('button', { name: 'Abrir menu' }).click()
  return page.getByRole('navigation', { name: 'Principal' })
}

export async function goTo(page: Page, item: string) {
  await (await openMenu(page)).getByRole('link', { name: item }).click()
  await expect(heading(page, item)).toBeVisible()
}

export async function choose(page: Page, field: string, option: string) {
  await page.getByRole('combobox', { name: field }).click()
  await page.getByRole('option', { name: option, exact: true }).click()
}

export async function openNewTransaction(page: Page, type: string) {
  await page.getByRole('button', { name: 'Nova movimentação' }).click()
  await page.getByRole('menuitem', { name: type }).click()
}

/** Uma movimentação na lista: linha da tabela ou, no celular, item da lista. */
export const transactionRow = (page: Page, text: string) =>
  page.getByRole('main').locator('tbody tr, li').filter({ hasText: text })

/** Espera as animações de entrada: no meio delas, o axe mediria um contraste que não existe. */
const settle = (page: Page) =>
  page.evaluate(async () => {
    // As de carregamento não terminam nunca.
    const finite = document.getAnimations().filter(({ effect }) => effect?.getComputedTiming().iterations !== Infinity)
    await Promise.allSettled(finite.map((animation) => animation.finished))
  })

/** Nem rolagem horizontal, nem problema de acessibilidade que o axe encontre (na página ou só em `part`). */
export async function expectSoundPage(page: Page, part = 'html') {
  await settle(page)
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0)

  const { violations } = await new AxeBuilder({ page }).include(part).analyze()
  expect(violations.map(({ id, nodes }) => ({ id, targets: nodes.map((node) => node.target) }))).toEqual([])
}
