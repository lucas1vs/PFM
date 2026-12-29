import { expect, type Page } from '@playwright/test'

import { CODE, PASSWORD, RESET_TOKEN } from '../src/test/fake-api'

import { expectSoundPage, heading, test } from './fixtures'

async function submitPassword(page: Page, password = PASSWORD) {
  await page.getByLabel('E-mail').fill('ana@example.com')
  await page.getByLabel('Senha', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Entrar' }).click()
}

async function login(page: Page) {
  await submitPassword(page)
  await page.getByLabel('Código de 6 dígitos').fill(CODE)
  await page.getByRole('button', { name: 'Confirmar e entrar' }).click()
}

async function logout(page: Page) {
  await page.getByRole('button', { name: 'Conta de Ana' }).click()
  await page.getByRole('menuitem', { name: 'Sair' }).click()
  await expect(heading(page, 'Entrar')).toBeVisible()
}

test('rota privada sem sessão leva ao login; código certo abre a página pedida', async ({ page }) => {
  await page.goto('/categorias')
  await expect(page).toHaveURL('/entrar')

  await submitPassword(page)
  await expect(heading(page, 'Confirme que é você')).toBeVisible()
  await expectSoundPage(page)
  await page.getByLabel('Código de 6 dígitos').fill('000000')
  await page.getByRole('button', { name: 'Confirmar e entrar' }).click()
  await expect(page.getByRole('alert')).toContainText('Código inválido ou expirado.')

  await page.getByLabel('Código de 6 dígitos').fill(CODE)
  await page.getByRole('button', { name: 'Confirmar e entrar' }).click()
  await expect(heading(page, 'Categorias')).toBeVisible()
  await expect(page).toHaveURL('/categorias')
})

test('login inválido mostra o erro e continua fora', async ({ page }) => {
  await page.goto('/entrar')
  await submitPassword(page, 'errada')

  await expect(page.getByRole('alert')).toContainText('E-mail ou senha inválidos.')
  await expectSoundPage(page)
  await page.goto('/')
  await expect(page).toHaveURL('/entrar')
})

test('sair apaga os dados da tela e da memória, e bloqueia as páginas', async ({ page, api }) => {
  api.addSource({ name: 'Conta da Ana', type: 'BankAccount' })
  api.addSource({ name: 'Conta da Bia', type: 'BankAccount' }, api.bia)
  await page.goto('/fontes')
  await login(page)
  await expect(page.getByText('Conta da Ana')).toBeVisible()

  await logout(page)
  await page.goBack()
  await expect(heading(page, 'Entrar')).toBeVisible()
  await expect(page.getByText('Conta da Ana')).toHaveCount(0)

  // Outra pessoa entra sem recarregar a página: nem por um instante aparece algo da anterior.
  api.state.session = api.bia
  await page.evaluate(() => {
    const seen = window as Window & { sawAna?: boolean }
    new MutationObserver(() => {
      if (document.body.innerText.includes('Conta da Ana')) seen.sawAna = true
    }).observe(document.body, { childList: true, subtree: true, characterData: true })
    window.dispatchEvent(new Event('visibilitychange'))
  })
  await expect(page.getByRole('button', { name: 'Conta de Bia' })).toBeVisible()
  await expect(page.getByText('Conta da Bia')).toBeVisible()
  expect(await page.evaluate(() => (window as Window & { sawAna?: boolean }).sawAna)).toBeUndefined()
})

test('sessão expirada bloqueia a tela na primeira ação', async ({ page, api }) => {
  api.addSource({ name: 'Conta da Ana', type: 'BankAccount' })
  api.state.session = api.ana
  await page.goto('/fontes')
  await expect(page.getByText('Conta da Ana')).toBeVisible()

  api.state.session = null
  await page.getByLabel('Mostrar arquivadas').click()

  await expect(page.getByText('Sua sessão terminou')).toBeVisible()
  await expect(page.getByText('Conta da Ana')).toHaveCount(0)
})

test('nada fica gravado no navegador, e nenhum JavaScript enxerga cookie', async ({ page }) => {
  await page.goto('/')
  await login(page)
  await expect(page.getByText('Olá, Ana')).toBeVisible()

  const stored = await page.evaluate(async () => ({
    local: localStorage.length,
    cookie: document.cookie,
    databases: (await indexedDB.databases()).length,
  }))
  expect(stored).toEqual({ local: 0, cookie: '', databases: 0 })
  // O roteador guarda no sessionStorage a posição da rolagem de cada página, e nada além disso.
  expect(await page.evaluate(() => JSON.stringify(sessionStorage))).not.toMatch(/ana|csrf|senha/i)
})

test('cadastro e recuperação de senha, do começo ao login', async ({ page }) => {
  await page.goto('/entrar')
  await page.getByRole('link', { name: 'Criar conta' }).click()
  await expect(heading(page, 'Criar conta')).toBeVisible()
  await page.getByRole('button', { name: 'Criar conta' }).click()
  await expect(page.getByText('Nome é obrigatório.')).toBeVisible()
  await expectSoundPage(page)
  await page.getByLabel('Nome').fill('Ana')
  await page.getByLabel('E-mail').fill('ana@example.com')
  await page.getByLabel('Senha', { exact: true }).fill(PASSWORD)
  await page.getByRole('button', { name: 'Criar conta' }).click()

  await expect(heading(page, 'Confirmar e-mail')).toBeVisible()
  await expectSoundPage(page)
  await page.getByLabel('Código de 6 dígitos').fill(CODE)
  await page.getByRole('button', { name: 'Confirmar e-mail' }).click()
  await expect(page.getByText('E-mail confirmado. Agora é só entrar.')).toBeVisible()

  await page.getByRole('link', { name: 'Esqueci minha senha' }).click()
  await expect(heading(page, 'Recuperar senha')).toBeVisible()
  await expectSoundPage(page)
  await page.getByLabel('E-mail').fill('ana@example.com')
  await page.getByRole('button', { name: 'Enviar instruções' }).click()
  await expect(heading(page, 'Redefinir senha')).toBeVisible()
  await expectSoundPage(page)
  await page.getByLabel('Token recebido por e-mail').fill(RESET_TOKEN)
  await page.getByLabel('Senha nova').fill(PASSWORD)
  await page.getByRole('button', { name: 'Redefinir senha' }).click()
  await expect(page.getByText('Senha redefinida. Entre com a senha nova.')).toBeVisible()
})

test('login inteiro pelo teclado', async ({ page }) => {
  await page.goto('/entrar')
  await page.getByLabel('E-mail').focus()
  await page.keyboard.type('ana@example.com')
  await page.keyboard.press('Tab')
  await page.keyboard.type(PASSWORD)
  await page.keyboard.press('Enter')
  await expect(heading(page, 'Confirme que é você')).toBeVisible()
  await page.getByLabel('Código de 6 dígitos').focus()
  await page.keyboard.type(CODE)
  await page.keyboard.press('Enter')
  await expect(page.getByText('Olá, Ana')).toBeVisible()
})
