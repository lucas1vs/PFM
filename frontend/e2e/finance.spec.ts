import { expect, type Page } from '@playwright/test'

import type { FakeApi } from '../src/test/fake-api'

import { choose, expectSoundPage, goTo, isDesktop, openNewTransaction, test, transactionRow } from './fixtures'

const LONG_NAME = 'Conta conjunta para as despesas da casa e das viagens em família de todo o ano de 2026'

test.beforeEach(({ api }) => {
  api.state.session = api.ana
})

/** Um pouco de cada coisa, com os textos e valores mais largos que a tela precisa aguentar. */
function seed(api: FakeApi) {
  const account = api.addSource({ name: 'Nubank', type: 'BankAccount' })
  const joint = api.addSource({ name: LONG_NAME, type: 'BankAccount' })
  const voucher = api.addSource({ name: 'Alelo', type: 'MealVoucher' })
  api.addSource({ name: 'Conta antiga', type: 'Other', archivedAt: '2026-01-01T00:00:00+00:00' })
  const groceries = api.addCategory({ name: 'Mercado', kind: 'Expense', parentId: api.globalCategories.food.id })
  api.addCategory({ name: 'SemEspaçosParaQuebrarALinhaEmNenhumLugarDesteNome', kind: 'Expense' })
  const base = { sourceId: account.id, categoryId: groceries.id }
  api.addTransaction({
    ...base,
    type: 'Income',
    amount: 999_999_999_999.99,
    description: 'Prêmio',
    categoryId: api.globalCategories.salary.id,
  })
  api.addTransaction({ ...base, type: 'Expense', amount: 80, sourceId: voucher.id, description: 'Almoço' })
  const pending = api.addTransaction({
    ...base,
    type: 'Expense',
    amount: 1800,
    description: 'Aluguel',
    status: 'Pending',
  })
  api.addTransaction({ ...base, type: 'Expense', amount: 50, description: 'Desistência', status: 'Canceled' })
  api.addTransaction({
    type: 'Transfer',
    amount: 300,
    sourceId: account.id,
    destinationSourceId: joint.id,
    description: 'Parte do mês para a conta conjunta, combinada no começo do ano',
  })
  return { account, pending }
}

const main = (page: Page) => page.getByRole('main')

test('criar fonte e ver na lista, com os benefícios separados', async ({ page }) => {
  await page.goto('/')
  await goTo(page, 'Fontes financeiras')
  for (const [name, type] of [
    ['Nubank', 'Conta bancária'],
    ['Alelo', 'Vale-refeição (VR)'],
  ] as const) {
    await page.getByRole('button', { name: 'Nova fonte' }).click()
    await page.getByLabel('Nome').fill(name)
    await choose(page, 'Tipo', type)
    await page.getByRole('button', { name: 'Criar fonte' }).click()
    await expect(main(page).getByRole('link', { name })).toBeVisible()
  }

  await expect(page.getByRole('region', { name: 'Dinheiro de uso geral' })).toContainText('Nubank')
  const benefits = page.getByRole('region', { name: 'Benefícios de uso restrito' })
  await expect(benefits).toContainText('Alelo')
  await expect(benefits).not.toContainText('Nubank')
})

test('criar categoria', async ({ page }) => {
  await page.goto('/')
  await goTo(page, 'Categorias')
  await page.getByRole('button', { name: 'Nova categoria' }).click()
  await page.getByLabel('Nome').fill('Pets')
  await page.getByRole('button', { name: 'Criar categoria' }).click()

  await expect(main(page).getByText('Pets', { exact: true })).toBeVisible()
})

test('receita, despesa e transferência mudam os saldos como a API manda', async ({ page, api }) => {
  api.addSource({ name: 'Nubank', type: 'BankAccount' })
  api.addSource({ name: 'Carteira', type: 'Cash' })
  await page.goto('/movimentacoes')

  await openNewTransaction(page, 'Receita')
  await page.getByLabel('Valor (R$)').fill('1.000,10')
  await choose(page, 'Fonte que recebe', 'Nubank')
  await choose(page, 'Categoria', 'Salário')
  await page.getByLabel('Descrição').fill('Freela')
  await page.getByRole('button', { name: 'Registrar receita' }).click()
  await expect(transactionRow(page, 'Freela')).toContainText(/\+ R\$\s1\.000,10/)

  await openNewTransaction(page, 'Despesa')
  await page.getByLabel('Valor (R$)').fill('0,20')
  await choose(page, 'Fonte usada', 'Nubank')
  await choose(page, 'Categoria', 'Alimentação')
  await page.getByLabel('Descrição').fill('Bala')
  await page.getByRole('button', { name: 'Registrar despesa' }).click()
  await expect(transactionRow(page, 'Bala')).toContainText(/− R\$\s0,20/)

  await openNewTransaction(page, 'Transferência')
  await page.getByLabel('Valor (R$)').fill('300')
  await choose(page, 'De', 'Nubank')
  await choose(page, 'Para', 'Carteira')
  await page.getByRole('button', { name: 'Transferir' }).click()
  await expect(transactionRow(page, 'Nubank → Carteira')).not.toContainText(/[+−]/)

  await goTo(page, 'Fontes financeiras')
  await expect(main(page).getByRole('listitem').filter({ hasText: 'Nubank' })).toContainText(/R\$\s699,90/)
  await expect(main(page).getByRole('listitem').filter({ hasText: 'Carteira' })).toContainText(/R\$\s300,00/)
})

test('editar uma pendente, confirmar e ver o saldo mudar', async ({ page, api }) => {
  const { pending, account } = seed(api)
  await page.goto('/movimentacoes')
  await transactionRow(page, 'Aluguel').getByRole('link').click()
  await page.getByRole('button', { name: 'Editar' }).click()
  await page.getByLabel('Valor (R$)').fill('1.900,00')
  await page.getByRole('button', { name: 'Salvar' }).click()
  await expect(main(page)).toContainText(/R\$\s1\.900,00/)
  expect(api.balanceOf(account.id)).toBe(999_999_999_699.99)

  await page.getByRole('button', { name: 'Confirmar' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Confirmar' }).click()

  await expect(main(page)).toContainText('Já entrou no saldo.')
  await expect(page.getByRole('button', { name: 'Confirmar' })).toHaveCount(0)
  expect(pending.status).toBe('Confirmed')
  expect(api.balanceOf(account.id)).toBe(999_999_997_799.99)
})

test('os filtros sobrevivem a recarregar e a voltar', async ({ page, api }) => {
  seed(api)
  await page.goto('/movimentacoes')
  await expect(transactionRow(page, 'Almoço')).toBeVisible()
  const filters = page.getByRole('button', { name: 'Filtros' })
  if (await filters.isVisible()) await filters.click()
  await choose(page, 'Situação', 'Pendente')
  await page.getByRole('button', { name: 'Filtrar' }).click()
  await expect(transactionRow(page, 'Almoço')).toHaveCount(0)

  await page.reload()
  await expect(transactionRow(page, 'Aluguel')).toBeVisible()
  await expect(transactionRow(page, 'Almoço')).toHaveCount(0)
  await page.goBack()
  await expect(transactionRow(page, 'Almoço')).toBeVisible()
})

test.describe('sem rolagem horizontal nem problema de acessibilidade', () => {
  for (const path of ['/fontes', '/categorias', '/movimentacoes', '/conta/senha']) {
    test(`${path}, com dados`, async ({ page, api }) => {
      seed(api)
      await page.goto(path)
      await expect(main(page)).toContainText(/Alelo|Mercado|Almoço|Senha atual/)
      await page.waitForLoadState('networkidle')
      await expectSoundPage(page)

      const archived = page.getByLabel('Mostrar arquivadas')
      if (await archived.isVisible()) {
        await archived.click()
        await page.waitForLoadState('networkidle')
        await expectSoundPage(page)
      }
    })
  }

  test('páginas vazias', async ({ page }) => {
    for (const path of ['/fontes', '/movimentacoes']) {
      await page.goto(path)
      await expect(main(page)).toContainText(/Nenhuma/)
      await expectSoundPage(page)
    }
  })

  test('detalhes, menus e formulários abertos', async ({ page, api }) => {
    const { account, pending } = seed(api)
    await page.goto(`/fontes/${account.id}`)
    await expect(main(page)).toContainText('Saldo atual')
    await expectSoundPage(page)

    await page.goto(`/movimentacoes/${pending.id}`)
    await expect(page.getByRole('button', { name: 'Editar' })).toBeVisible()
    await expectSoundPage(page)
    await page.getByRole('button', { name: 'Conta de Ana' }).click()
    await expect(page.getByRole('menu')).toBeVisible()
    await expectSoundPage(page, '[role=menu]')
    await page.keyboard.press('Escape')

    await page.goto('/movimentacoes')
    for (const [type, submit] of [
      ['Despesa', 'Registrar despesa'],
      ['Transferência', 'Transferir'],
    ] as const) {
      await openNewTransaction(page, type)
      await page.getByRole('button', { name: submit }).click()
      await expect(page.getByText('Valor é obrigatório.')).toBeVisible()
      await expect(page.getByRole('dialog')).toBeInViewport({ ratio: 1 })
      await expectSoundPage(page)
      await page.keyboard.press('Escape')
      await expect(page.getByRole('dialog')).toHaveCount(0)
    }
  })
})

test.describe('datas em dd/mm/aaaa, com o navegador em inglês', () => {
  // Em Tóquio já é dia 30: o dia de uma data sem hora não pode depender do fuso do computador.
  test.use({ locale: 'en-US', timezoneId: 'Asia/Tokyo' })

  test('no filtro, no formulário, na lista e no calendário; a API recebe aaaa-mm-dd', async ({ page, api }) => {
    seed(api)
    await page.goto('/movimentacoes')
    await expect(transactionRow(page, 'Almoço')).toContainText('29/12/2026')
    if (!isDesktop(page)) await page.getByRole('button', { name: 'Filtros' }).click()
    await expect(page.getByLabel('De', { exact: true })).toHaveValue('01/12/2026')
    await expect(page.getByLabel('Até', { exact: true })).toHaveValue('31/12/2026')

    await openNewTransaction(page, 'Despesa')
    const dialog = page.getByRole('dialog')
    const date = dialog.getByLabel('Data')
    await expect(date).toHaveValue('29/12/2026')
    await dialog.getByRole('button', { name: 'Abrir calendário' }).click()
    await page.keyboard.press('Escape')
    await expect(dialog).toBeVisible()

    await date.fill('')
    await date.pressSequentially('31122025')
    await expect(date).toHaveValue('31/12/2025')
    await dialog.getByLabel('Valor (R$)').fill('10')
    await choose(page, 'Fonte usada', 'Nubank')
    await choose(page, 'Categoria', 'Moradia')
    await dialog.getByRole('button', { name: 'Registrar despesa' }).click()
    await expect(dialog).toHaveCount(0)
    expect(api.bodiesOf('POST', '/transactions')).toMatchObject([{ date: '2025-12-31' }])
  })
})

test('escrita recusada por CSRF não é repetida: avisa, e só grava num novo clique', async ({ page, api }) => {
  await page.goto('/fontes')
  await page.getByRole('button', { name: 'Nova fonte' }).click()
  await page.getByLabel('Nome').fill('Carteira')
  await choose(page, 'Tipo', 'Outra fonte')
  api.respondOnce('POST', '/financial-sources', { status: 400, body: { title: 'Token CSRF ausente ou inválido.' } })
  const attempts = () => api.requests.filter(({ method, path }) => method === 'POST' && path === '/financial-sources')

  await page.getByRole('button', { name: 'Criar fonte' }).click()
  await expect(page.getByRole('alert')).toContainText('a operação não foi feita')
  await page.waitForLoadState('networkidle')
  expect(attempts()).toHaveLength(1)
  await expect(page.getByLabel('Nome')).toHaveValue('Carteira')
  await expectSoundPage(page)

  await page.getByRole('button', { name: 'Criar fonte' }).click()
  await expect(main(page).getByRole('link', { name: 'Carteira' })).toBeVisible()
  expect(attempts()).toHaveLength(2)
})
