import { expect, type Page } from '@playwright/test'

import { choose, testWithCleanConsole as test } from '../e2e/fixtures'

import { LOGIN_CODE, login, logout, newAccount, PASSWORD, readCode, readEmail, register } from './account'

const menu = (page: Page) => page.getByRole('navigation', { name: 'Principal' })
const money = (value: string) => new RegExp(`R\\$\\s${value.replace(/[.]/g, '\\.')}`)
const sourceRow = (page: Page, name: string) => page.getByRole('main').getByRole('listitem').filter({ hasText: name })
const row = (page: Page, text: string) => page.getByRole('row').filter({ hasText: text })

async function createSource(page: Page, name: string, type: string) {
  await page.getByRole('button', { name: 'Nova fonte' }).click()
  await page.getByLabel('Nome').fill(name)
  await choose(page, 'Tipo', type)
  await page.getByRole('button', { name: 'Criar fonte' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
}

async function startEntry(page: Page, type: string) {
  await page.getByRole('button', { name: 'Nova movimentação' }).click()
  await page.getByRole('menuitem', { name: type }).click()
}

test('da conta nova ao logout: sessão, fontes, categorias e movimentações', async ({ page }) => {
  const account = newAccount('Ana')

  // Rota privada sem sessão leva ao login, e o login devolve à rota pedida.
  await register(page, account)
  await page.goto('/fontes')
  await expect(page).toHaveURL('/entrar')

  // Credenciais e código errados não abrem sessão.
  await page.getByLabel('E-mail').fill(account.email)
  await page.getByLabel('Senha', { exact: true }).fill('Senha.Errada-1')
  await page.getByRole('button', { name: 'Entrar' }).click()
  await expect(page.getByRole('alert')).toContainText('E-mail ou senha inválidos.')

  await page.getByLabel('Senha', { exact: true }).fill(PASSWORD)
  await page.getByRole('button', { name: 'Entrar' }).click()
  const code = await readCode(page, account, LOGIN_CODE)
  await page.getByLabel('Código de 6 dígitos').fill(code === '000000' ? '111111' : '000000')
  await page.getByRole('button', { name: 'Confirmar e entrar' }).click()
  await expect(page.getByRole('alert')).toContainText('Código inválido ou expirado.')
  expect((await page.request.get('/api/v1/auth/me')).status()).toBe(401)

  await page.getByLabel('Código de 6 dígitos').fill(code)
  await page.getByRole('button', { name: 'Confirmar e entrar' }).click()
  await expect(page).toHaveURL('/fontes')

  // Fontes: dinheiro livre e benefício em grupos separados.
  await createSource(page, 'Conta corrente', 'Conta bancária')
  await createSource(page, 'Carteira', 'Carteira (dinheiro físico)')
  await createSource(page, 'Vale do trabalho', 'Vale-refeição (VR)')
  await expect(page.getByRole('region', { name: 'Dinheiro de uso geral' })).toContainText('Conta corrente')
  await expect(page.getByRole('region', { name: 'Benefícios de uso restrito' })).toContainText('Vale do trabalho')

  await page.getByRole('button', { name: 'Nova fonte' }).click()
  await page.getByLabel('Nome').fill('conta CORRENTE')
  await choose(page, 'Tipo', 'Outra fonte')
  await page.getByRole('button', { name: 'Criar fonte' }).click()
  await expect(page.getByRole('alert')).toContainText('Já existe uma fonte financeira')
  await page.getByRole('button', { name: 'Cancelar' }).click()

  // Categoria e subcategoria de uma categoria padrão.
  await menu(page).getByRole('link', { name: 'Categorias' }).click()
  await page.getByRole('button', { name: 'Nova categoria' }).click()
  await page.getByLabel('Nome').fill('Pets')
  await page.getByRole('button', { name: 'Criar categoria' }).click()
  await expect(page.getByRole('main').getByRole('listitem').filter({ hasText: 'Pets' })).toBeVisible()
  await page.getByRole('button', { name: 'Ações de Alimentação' }).click()
  await page.getByRole('menuitem', { name: 'Criar subcategoria' }).click()
  await page.getByLabel('Nome').fill('Mercado')
  await page.getByRole('button', { name: 'Criar categoria' }).click()
  await expect(page.getByRole('list', { name: 'Subcategorias de Alimentação' })).toContainText('Mercado')

  // Receita, despesa confirmada, despesa pendente e transferência.
  await menu(page).getByRole('link', { name: 'Movimentações' }).click()
  await startEntry(page, 'Receita')
  await page.getByLabel('Valor (R$)').fill('5.200,10')
  await choose(page, 'Fonte que recebe', 'Conta corrente')
  await choose(page, 'Categoria', 'Salário')
  await page.getByLabel('Descrição').fill('Salário de dezembro')
  await page.getByRole('button', { name: 'Registrar receita' }).click()
  await expect(row(page, 'Salário de dezembro')).toContainText(money('5.200,10'))

  await startEntry(page, 'Despesa')
  await page.getByLabel('Valor (R$)').fill('200,05')
  await choose(page, 'Fonte usada', 'Conta corrente')
  await choose(page, 'Categoria', 'Alimentação › Mercado')
  await page.getByLabel('Descrição').fill('Compra da semana')
  await page.getByRole('button', { name: 'Registrar despesa' }).click()
  await expect(row(page, 'Compra da semana')).toContainText('Alimentação › Mercado')

  await startEntry(page, 'Despesa')
  await page.getByLabel('Valor (R$)').fill('1.000')
  await choose(page, 'Fonte usada', 'Conta corrente')
  await choose(page, 'Categoria', 'Moradia')
  await page.getByLabel('Descrição').fill('Aluguel')
  await page.getByLabel('Registrar como pendente').click()
  await page.getByRole('button', { name: 'Registrar despesa' }).click()
  await expect(row(page, 'Aluguel')).toContainText('Pendente')

  await startEntry(page, 'Transferência')
  await page.getByLabel('Valor (R$)').fill('300')
  await choose(page, 'De', 'Conta corrente')
  await choose(page, 'Para', 'Carteira')
  await page.getByLabel('Descrição').fill('Saque')
  await page.getByRole('button', { name: 'Transferir' }).click()
  await expect(row(page, 'Saque')).toContainText('Conta corrente → Carteira')

  // Saldo da API: 5.200,10 − 200,05 − 300,00. A pendente fica de fora.
  await menu(page).getByRole('link', { name: 'Fontes financeiras' }).click()
  await expect(sourceRow(page, 'Conta corrente')).toContainText(money('4.700,05'))
  await expect(sourceRow(page, 'Carteira')).toContainText(money('300,00'))
  await expect(page.getByRole('region', { name: 'Dinheiro de uso geral' })).toContainText(money('5.000,05'))

  // Editar e confirmar a pendente: só agora ela sai do saldo.
  await page.goBack()
  await row(page, 'Aluguel').getByRole('link').click()
  await page.getByRole('button', { name: 'Editar' }).click()
  await page.getByLabel('Valor (R$)').fill('1.100,00')
  await page.getByRole('button', { name: 'Salvar' }).click()
  await expect(page.getByRole('main')).toContainText(money('1.100,00'))
  await page.getByRole('button', { name: 'Confirmar' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Confirmar' }).click()
  await expect(page.getByRole('main')).toContainText('Confirmada')
  await expect(page.getByRole('button', { name: 'Confirmar' })).toHaveCount(0)

  // Estornar: o original vira "Estornada", e o estorno aparece como outra movimentação.
  await page.getByRole('button', { name: 'Estornar' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Estornar' }).click()
  await expect(page.getByRole('main')).toContainText('Estornada')
  await expect(page.getByRole('button', { name: 'Estornar' })).toHaveCount(0)
  await page.getByRole('link', { name: 'Todas as movimentações' }).click()
  await expect(row(page, 'Estorno de despesa')).toContainText(money('1.100,00'))
  await menu(page).getByRole('link', { name: 'Fontes financeiras' }).click()
  await expect(sourceRow(page, 'Conta corrente')).toContainText(money('4.700,05'))

  // Filtro feito pela API.
  await menu(page).getByRole('link', { name: 'Movimentações' }).click()
  await choose(page, 'Tipo', 'Transferência')
  await page.getByRole('button', { name: 'Filtrar' }).click()
  await expect(page.getByText('1 movimentação ·')).toBeVisible()
  await expect(row(page, 'Saque')).toBeVisible()

  // Depois do logout nada fica acessível, nem pelo botão voltar.
  await logout(page, account)
  await page.goBack()
  await expect(page.getByRole('heading', { name: 'Entrar' })).toBeVisible()
  await expect(page.getByText('Saque')).toHaveCount(0)
  await page.goto('/movimentacoes')
  await expect(page).toHaveURL('/entrar')
  expect((await page.request.get('/api/v1/transactions')).status()).toBe(401)
})

test('outra conta no mesmo navegador não vê nem grava nada da anterior, em nenhuma aba', async ({ page, context }) => {
  const ana = newAccount('Ana')
  const bia = newAccount('Bia')
  await register(page, bia)
  await register(page, ana)
  await login(page, ana)
  await menu(page).getByRole('link', { name: 'Fontes financeiras' }).click()
  await createSource(page, 'Conta da Ana', 'Conta bancária')

  // A segunda aba compartilha o cookie. Sair e entrar por ela muda a sessão da primeira.
  const otherTab = await context.newPage()
  await otherTab.goto('/')
  await expect(otherTab.getByText('Olá, Ana')).toBeVisible()
  await logout(otherTab, ana)
  await expect(page.getByRole('heading', { name: 'Entrar' })).toBeVisible()
  await expect(page.getByText('Conta da Ana')).toHaveCount(0)

  await login(otherTab, bia)
  await expect(page.getByRole('button', { name: 'Conta de Bia' })).toBeVisible()
  await menu(page).getByRole('link', { name: 'Fontes financeiras' }).click()
  await expect(page.getByText('Nenhuma fonte financeira')).toBeVisible()
  await expect(page.getByText('Conta da Ana')).toHaveCount(0)
})

/** Conta as tentativas de criar fonte que saíram do navegador, aceitas ou não. */
function countSourceWrites(page: Page) {
  const statuses: number[] = []
  page.on('response', (response) => {
    const isWrite = response.request().method() === 'POST' && response.url().endsWith('/api/v1/financial-sources')
    if (isWrite) statuses.push(response.status())
  })
  return statuses
}

test('troca de conta que a aba não percebeu: a API recusa a escrita, e nada é repetido', async ({ page, context }) => {
  const ana = newAccount('Ana')
  const bia = newAccount('Bia')
  await register(page, bia)
  await register(page, ana)
  await login(page, ana)
  await menu(page).getByRole('link', { name: 'Fontes financeiras' }).click()
  await createSource(page, 'Conta da Ana', 'Conta bancária')

  // O formulário fica pronto, com o token da Ana em memória, e a outra aba troca a conta sem avisar.
  await page.getByRole('button', { name: 'Nova fonte' }).click()
  await page.getByLabel('Nome').fill('Reserva da Ana')
  await choose(page, 'Tipo', 'Outra fonte')
  const otherTab = await context.newPage()
  await otherTab.addInitScript(() => {
    BroadcastChannel.prototype.postMessage = () => {}
  })
  await otherTab.goto('/')
  await logout(otherTab, ana)
  await login(otherTab, bia)
  await expect(page.getByLabel('Nome')).toHaveValue('Reserva da Ana')

  const writes = countSourceWrites(page)
  await page.getByRole('button', { name: 'Criar fonte' }).click()

  await expect(page.getByRole('button', { name: 'Conta de Bia' })).toBeVisible()
  await expect(page.getByText('Nenhuma fonte financeira')).toBeVisible()
  await expect(page.getByText('Conta da Ana')).toHaveCount(0)
  expect(writes).toEqual([400])
  const saved = await page.request.get('/api/v1/financial-sources?includeArchived=true')
  expect(await saved.json()).toEqual([])
})

test('token CSRF inválido com a sessão válida: não repete, não desloga, e um novo clique grava', async ({ page }) => {
  const account = newAccount('Davi')
  await register(page, account)
  await login(page, account)
  await menu(page).getByRole('link', { name: 'Fontes financeiras' }).click()
  await page.getByRole('button', { name: 'Nova fonte' }).click()
  await page.getByLabel('Nome').fill('Carteira')
  await choose(page, 'Tipo', 'Outra fonte')

  // Estraga o token só da primeira tentativa; quem recusa é a API de verdade.
  await page.route(
    '**/api/v1/financial-sources',
    (route) => route.continue({ headers: { ...route.request().headers(), 'x-csrf-token': 'invalido' } }),
    { times: 1 },
  )
  const writes = countSourceWrites(page)
  await page.getByRole('button', { name: 'Criar fonte' }).click()
  await expect(page.getByRole('alert')).toContainText('a operação não foi feita')
  await page.waitForLoadState('networkidle')
  expect(writes).toEqual([400])
  await expect(page.getByLabel('Nome')).toHaveValue('Carteira')

  await page.getByRole('button', { name: 'Criar fonte' }).click()
  await expect(sourceRow(page, 'Carteira')).toBeVisible()
  expect(writes).toEqual([400, 201])
})

test('recuperar e trocar a senha', async ({ page }) => {
  const account = newAccount('Caio')
  await register(page, account)

  await page.getByRole('link', { name: 'Esqueci minha senha' }).click()
  await expect(page.getByRole('heading', { name: 'Recuperar senha' })).toBeVisible()
  await page.getByLabel('E-mail').fill(account.email)
  await page.getByRole('button', { name: 'Enviar instruções' }).click()
  await expect(page.getByText('Se houver uma conta com este e-mail')).toBeVisible()

  const email = await readEmail(page, account, 'Recuperação de senha')
  const token = email.split(/\s+/).find((word) => word.length > 100) ?? ''
  const password = 'Outra.Senha-Boa7'

  await page.getByLabel('Token recebido por e-mail').fill('token-errado')
  await page.getByLabel('Senha nova').fill(password)
  await page.getByRole('button', { name: 'Redefinir senha' }).click()
  await expect(page.getByRole('alert')).toContainText('Token inválido ou expirado.')

  await page.getByLabel('Token recebido por e-mail').fill(token)
  await page.getByRole('button', { name: 'Redefinir senha' }).click()
  await expect(page.getByText('Senha redefinida. Entre com a senha nova.')).toBeVisible()
  await login(page, account, { password })

  await page.getByRole('button', { name: 'Conta de Caio' }).click()
  await page.getByRole('menuitem', { name: 'Alterar senha' }).click()
  await page.getByLabel('Senha atual').fill('Errada.123')
  await page.getByLabel('Senha nova').fill(PASSWORD)
  await page.getByRole('button', { name: 'Alterar senha' }).click()
  await expect(page.getByText('Senha atual incorreta.')).toBeVisible()

  await page.getByLabel('Senha atual').fill(password)
  await page.getByRole('button', { name: 'Alterar senha' }).click()
  await expect(page.getByText('Senha alterada', { exact: true })).toBeVisible()

  // A sessão continua, e a próxima escrita usa um token CSRF novo.
  await menu(page).getByRole('link', { name: 'Fontes financeiras' }).click()
  await page.getByRole('button', { name: 'Nova fonte' }).click()
  await page.getByLabel('Nome').fill('Conta')
  await choose(page, 'Tipo', 'Conta bancária')
  await page.getByRole('button', { name: 'Criar fonte' }).click()
  await expect(sourceRow(page, 'Conta')).toBeVisible()
})
