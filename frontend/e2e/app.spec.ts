import { expect } from '@playwright/test'

import { expectSoundPage, goTo, heading, isDesktop, openMenu, test } from './fixtures'

test.beforeEach(({ api }) => {
  api.state.session = api.ana
})

test('navega pelo menu e com o botão voltar do navegador', async ({ page }) => {
  await page.goto('/')
  await expect(heading(page, 'Visão geral')).toBeVisible()

  const menu = await openMenu(page)
  await menu.getByRole('link', { name: 'Design System' }).click()
  await expect(heading(page, 'Design System')).toBeVisible()
  await expect(page).toHaveURL('/design-system')
  await expect(page.getByRole('dialog')).toHaveCount(0)

  await page.goBack()
  await expect(heading(page, 'Visão geral')).toBeVisible()
})

test('endereço aberto direto e endereço desconhecido funcionam', async ({ page }) => {
  await page.goto('/design-system')
  await expect(heading(page, 'Design System')).toBeVisible()

  await page.goto('/nao-existe')
  await expect(page.getByText('Esta página não existe')).toBeVisible()
})

test('tema escuro, Inter e medidas do layout estão aplicados', async ({ page }) => {
  await page.goto('/')
  await expect(heading(page, 'Visão geral')).toBeVisible()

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
    await expect(page.getByText('Carregando a página')).toHaveCount(0)

    await expectSoundPage(page)
  })
}

test('menu, modal e lista abertos também são acessíveis', async ({ page }) => {
  await page.goto('/design-system')

  if (!isDesktop(page)) {
    await openMenu(page)
    await expect(page.getByRole('dialog', { name: 'Menu' })).toBeVisible()
    await expectSoundPage(page)
    await page.keyboard.press('Escape')
    await expect(page.getByRole('button', { name: 'Abrir menu' })).toBeFocused()
  }

  await page.getByRole('button', { name: 'Abrir modal' }).click()
  await expect(page.getByRole('dialog', { name: 'Estornar lançamento?' })).toBeInViewport({ ratio: 1 })
  await expectSoundPage(page)
  await page.keyboard.press('Escape')
  await expect(page.getByRole('button', { name: 'Abrir modal' })).toBeFocused()

  await page.getByRole('combobox', { name: 'Tipo' }).click()
  await page.getByRole('option', { name: 'Carteira' }).click()
  await expect(page.getByRole('combobox', { name: 'Tipo' })).toHaveText('Carteira')
})

test('teclado: o primeiro Tab leva ao atalho para o conteúdo', async ({ page }) => {
  await page.goto('/')
  await expect(heading(page, 'Visão geral')).toBeVisible()

  await page.keyboard.press('Tab')
  const skipLink = page.getByRole('link', { name: 'Pular para o conteúdo' })
  await expect(skipLink).toBeFocused()
  await expect(skipLink).toBeInViewport()
  await page.keyboard.press('Enter')
  await expect(page.getByRole('main')).toBeFocused()
})

test.describe('o código de cada página só é baixado quando ela é aberta', () => {
  const pageScript = /\/assets\/categories-page-.*\.js$/

  test('até chegar, aparece o carregamento, com o menu no lugar', async ({ page }) => {
    let release = () => {}
    const released = new Promise<void>((resolve) => (release = resolve))
    await page.route(pageScript, async (route) => {
      await released
      await route.continue()
    })
    await page.goto('/')
    await (await openMenu(page)).getByRole('link', { name: 'Categorias' }).click()

    await expect(page.getByText('Carregando a página')).toBeVisible()
    await expect(page.getByRole('banner')).toBeVisible()
    release()
    await expect(heading(page, 'Categorias')).toBeVisible()
    await expect(page.getByRole('button', { name: 'Nova categoria' })).toBeVisible()
  })

  test.describe('se não chegar', () => {
    // O navegador registra no console o arquivo que não baixou: aqui isso é o esperado.
    test.use({ consoleErrors: undefined })

    test('dá para recarregar', async ({ page }) => {
      await page.route(pageScript, (route) => route.abort())
      await page.goto('/')
      await (await openMenu(page)).getByRole('link', { name: 'Categorias' }).click()
      await expect(page.getByText('Não foi possível abrir esta página')).toBeVisible()

      await page.unroute(pageScript)
      await page.getByRole('button', { name: 'Recarregar' }).click()
      await expect(page.getByRole('button', { name: 'Nova categoria' })).toBeVisible()
      await goTo(page, 'Fontes financeiras')
    })
  })
})
