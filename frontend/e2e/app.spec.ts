import AxeBuilder from '@axe-core/playwright'
import { expect, test as base, type Page } from '@playwright/test'

/** Todo teste falha também com erro no console, o que inclui recurso bloqueado pela CSP. */
const test = base.extend<{ consoleErrors: undefined }>({
  consoleErrors: [
    async ({ page }, use) => {
      const errors: string[] = []
      page.on('console', (message) => {
        if (message.type() === 'error') errors.push(message.text())
      })
      page.on('pageerror', (error) => errors.push(error.message))
      await use(undefined)
      expect(errors).toEqual([])
    },
    { auto: true },
  ],
})

const heading = (page: Page, name: string) => page.getByRole('heading', { level: 1, name })
const isDesktop = (page: Page) => (page.viewportSize()?.width ?? 0) >= 1024

async function openMenu(page: Page) {
  if (!isDesktop(page)) await page.getByRole('button', { name: 'Abrir menu' }).click()
  return page.getByRole('navigation', { name: 'Principal' })
}

test('navega pelo menu e com o botão voltar do navegador', async ({ page }) => {
  await page.goto('/')
  await expect(heading(page, 'Início')).toBeVisible()

  const menu = await openMenu(page)
  await menu.getByRole('link', { name: 'Design System' }).click()
  await expect(heading(page, 'Design System')).toBeVisible()
  await expect(page).toHaveURL('/design-system')
  await expect(page.getByRole('dialog')).toHaveCount(0)

  await page.goBack()
  await expect(heading(page, 'Início')).toBeVisible()
})

test('endereço aberto direto e endereço desconhecido funcionam', async ({ page }) => {
  await page.goto('/design-system')
  await expect(heading(page, 'Design System')).toBeVisible()

  await page.goto('/nao-existe')
  await expect(page.getByText('Esta página não existe')).toBeVisible()
})

test('tema escuro, Inter e medidas do layout estão aplicados', async ({ page }) => {
  await page.goto('/')
  await expect(heading(page, 'Início')).toBeVisible()

  await expect(page.locator('body')).toHaveCSS('background-color', 'rgb(11, 18, 32)')
  await expect(page.locator('body')).toHaveCSS('color', 'rgb(241, 245, 249)')
  await expect(page.locator('body')).toHaveCSS('font-size', '16px')
  // Confere que o arquivo da fonte carregou, e não só que o nome está no CSS.
  await expect
    .poll(() =>
      page.evaluate(() =>
        [...document.fonts].some((font) => font.family.includes('Inter') && font.status === 'loaded'),
      ),
    )
    .toBe(true)
  await expect(page.getByRole('banner')).toHaveCSS('height', '64px')

  const sidebar = page.getByRole('complementary')
  if (isDesktop(page)) await expect(sidebar).toHaveCSS('width', '248px')
  else await expect(sidebar).toHaveCount(0)

  const menu = await openMenu(page)
  expect(
    await menu.evaluate(
      (nav) => [...nav.querySelectorAll('li > *')].filter((item) => item.scrollWidth > item.clientWidth).length,
    ),
  ).toBe(0)
})

test('controles seguem as cores e medidas do Design System', async ({ page }) => {
  await page.goto('/design-system')

  const primary = page.getByRole('button', { name: 'Salvar lançamento' })
  await expect(primary).toHaveCSS('background-color', 'rgb(37, 99, 235)')
  await expect(primary).toHaveCSS('height', '44px')
  await expect(primary).toHaveCSS('border-radius', '8px')
  await expect(page.getByRole('textbox', { name: 'Nome da conta' })).toHaveCSS('height', '44px')
  await expect(page.getByRole('combobox', { name: 'Tipo' })).toHaveCSS('height', '44px')
})

for (const path of ['/', '/design-system', '/nao-existe']) {
  test(`${path} não tem rolagem horizontal nem problema de acessibilidade`, async ({ page }) => {
    await page.goto(path)
    await expect(page.getByRole('main')).not.toBeEmpty()
    await expect(page.getByRole('status', { name: 'Carregando a página' })).toHaveCount(0)

    const overflow = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    )
    expect(overflow).toBe(0)

    const { violations } = await new AxeBuilder({ page }).analyze()
    expect(violations.map(({ id, nodes }) => ({ id, targets: nodes.map((node) => node.target) }))).toEqual([])
  })
}

test('menu, modal e lista abertos também são acessíveis', async ({ page }) => {
  await page.goto('/design-system')
  const analyze = async () =>
    (await new AxeBuilder({ page }).analyze()).violations.map(({ id, nodes }) => [id, nodes.length])

  if (!isDesktop(page)) {
    await openMenu(page)
    await expect(page.getByRole('dialog', { name: 'Menu' })).toBeVisible()
    await page.waitForTimeout(300)
    expect(await analyze()).toEqual([])
    await page.keyboard.press('Escape')
    await expect(page.getByRole('button', { name: 'Abrir menu' })).toBeFocused()
  }

  await page.getByRole('button', { name: 'Abrir modal' }).click()
  await expect(page.getByRole('dialog', { name: 'Estornar lançamento?' })).toBeInViewport({ ratio: 1 })
  await page.waitForTimeout(300)
  expect(await analyze()).toEqual([])
  await page.keyboard.press('Escape')
  await expect(page.getByRole('button', { name: 'Abrir modal' })).toBeFocused()

  await page.getByRole('combobox', { name: 'Tipo' }).click()
  await page.getByRole('option', { name: 'Carteira' }).click()
  await expect(page.getByRole('combobox', { name: 'Tipo' })).toHaveText('Carteira')
})

test('teclado: o primeiro Tab leva ao atalho para o conteúdo', async ({ page }) => {
  await page.goto('/')
  await expect(heading(page, 'Início')).toBeVisible()

  await page.keyboard.press('Tab')
  const skipLink = page.getByRole('link', { name: 'Pular para o conteúdo' })
  await expect(skipLink).toBeFocused()
  await expect(skipLink).toBeInViewport()
  await page.keyboard.press('Enter')
  await expect(page.getByRole('main')).toBeFocused()
})
