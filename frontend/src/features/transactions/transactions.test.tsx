import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { choose, dialog, pick, textOf } from '@/test/actions'
import { problem, type FakeApi } from '@/test/fake-api'
import { renderApp } from '@/test/render-app'
import { startFakeApi } from '@/test/server'
import { setViewport } from '@/test/viewport'

let api: FakeApi
let account: ReturnType<FakeApi['addSource']>
let wallet: ReturnType<FakeApi['addSource']>

beforeEach(() => {
  vi.useFakeTimers({ now: new Date('2026-12-29T15:00:00Z'), toFake: ['Date'] })
  api = startFakeApi()
  account = api.addSource({ name: 'Nubank', type: 'BankAccount' })
  wallet = api.addSource({ name: 'Carteira', type: 'Cash' })
})
afterEach(() => vi.useRealTimers())

const row = async (description: string) => (await screen.findByRole('link', { name: description })).closest('tr')!
const main = () => textOf(screen.getByRole('main'))
const button = (name: string) => screen.queryByRole('button', { name })
const field = (name: string) => screen.getByLabelText(name)

const addExpense = (changes: Partial<Parameters<FakeApi['addTransaction']>[0]> = {}) =>
  api.addTransaction({
    type: 'Expense',
    amount: 80,
    sourceId: account.id,
    categoryId: api.globalCategories.food.id,
    description: 'Almoço',
    ...changes,
  })

describe('lista', () => {
  it('receita entra, despesa sai, e transferência não é nenhuma das duas', async () => {
    api.addTransaction({
      type: 'Income',
      amount: 5000,
      sourceId: account.id,
      categoryId: api.globalCategories.salary.id,
      description: 'Salário do mês',
    })
    addExpense()
    api.addTransaction({
      type: 'Transfer',
      amount: 300,
      sourceId: account.id,
      destinationSourceId: wallet.id,
      description: 'Saque',
    })
    renderApp('/movimentacoes')

    expect(textOf(await row('Salário do mês'))).toContain('Receita confirmada: + R$ 5.000,00')
    expect(textOf(await row('Almoço'))).toContain('Despesa confirmada: − R$ 80,00')
    await waitFor(async () => expect(textOf(await row('Almoço'))).toContain('Alimentação'))

    const transfer = textOf(await row('Saque'))
    expect(transfer).toContain('Nubank → Carteira')
    expect(transfer).toMatch(/Transferência confirmada:\s+R\$ 300,00/)
    expect(transfer).not.toMatch(/[+−]/)
  })

  it('distingue pendente, cancelada, estornada e estorno', async () => {
    addExpense({ description: 'Pendente', status: 'Pending' })
    addExpense({ description: 'Desistência', status: 'Canceled' })
    const original = addExpense({ description: 'Errada', reversedAt: '2026-12-29T15:00:00+00:00' })
    addExpense({ description: 'Correção', reversalOfId: original.id })
    renderApp('/movimentacoes')

    expect(textOf(await row('Pendente'))).toContain('Despesa pendente:')
    expect(textOf(await row('Desistência'))).toContain('Cancelada')
    expect(textOf(await row('Errada'))).toContain('Estornada')
    expect(textOf(await row('Correção'))).toContain('Estorno de despesa confirmada: + R$ 80,00')
  })

  it('os filtros vão para a API e para a URL, e limpar volta ao mês atual', async () => {
    addExpense()
    addExpense({ description: 'Aluguel', status: 'Pending', categoryId: api.globalCategories.housing.id })
    const user = userEvent.setup()
    const router = renderApp('/movimentacoes')
    await row('Almoço')

    await choose(user, 'Situação', 'Pendente')
    await choose(user, 'Fonte', 'Nubank')
    await user.click(screen.getByRole('button', { name: 'Filtrar' }))

    await waitFor(() => expect(screen.queryByRole('link', { name: 'Almoço' })).toBeNull())
    expect(await row('Aluguel')).toBeVisible()
    expect(router.state.location.search).toBe(`?de=2026-12-01&ate=2026-12-31&situacao=Pending&fonte=${account.id}`)
    const { query } = api.requests.filter(({ path }) => path === '/transactions').at(-1)!
    expect(Object.fromEntries(query)).toEqual({
      from: '2026-12-01',
      to: '2026-12-31',
      status: 'Pending',
      sourceId: account.id,
      page: '1',
      pageSize: '20',
    })

    await user.click(screen.getByRole('button', { name: 'Limpar filtros' }))
    expect(await row('Almoço')).toBeVisible()
    expect(router.state.location.search).toBe('')
  })

  it('período inválido é apontado sem consultar a API', async () => {
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await screen.findByText('Nenhuma movimentação encontrada')
    const before = api.requests.length

    await user.clear(field('Até'))
    await user.type(field('Até'), '01112026')
    await user.click(screen.getByRole('button', { name: 'Filtrar' }))
    expect(await screen.findByText('O fim do período não pode ser anterior ao início.')).toBeVisible()

    await user.clear(field('De'))
    await user.type(field('De'), '31022026')
    await user.click(screen.getByRole('button', { name: 'Filtrar' }))
    expect(await screen.findByText('Informe uma data válida, no formato dd/mm/aaaa.')).toBeVisible()
    expect(field('De')).toBeInvalid()

    expect(api.requests).toHaveLength(before)
  })

  it('o período aparece em dd/mm/aaaa, e vai para a URL e para a API em aaaa-mm-dd', async () => {
    const user = userEvent.setup()
    const router = renderApp('/movimentacoes')
    await screen.findByText('Nenhuma movimentação encontrada')
    expect(field('De')).toHaveValue('01/12/2026')
    expect(field('Até')).toHaveValue('31/12/2026')

    await user.clear(field('De'))
    await user.type(field('De'), '31122025')
    await user.click(screen.getByRole('button', { name: 'Filtrar' }))

    await waitFor(() => expect(router.state.location.search).toBe('?de=2025-12-31&ate=2026-12-31'))
    await waitFor(() => expect(api.requests.at(-1)?.query.get('from')).toBe('2025-12-31'))
  })

  it('pagina pela API', async () => {
    for (let number = 1; number <= 21; number++) addExpense({ description: `Despesa ${number}` })
    const user = userEvent.setup()
    renderApp('/movimentacoes')

    expect(await screen.findByText('21 movimentações · página 1 de 2')).toBeVisible()
    expect(screen.queryByRole('link', { name: 'Despesa 1' })).toBeNull()
    await user.click(screen.getByRole('button', { name: 'Próxima' }))

    expect(await row('Despesa 1')).toBeVisible()
    expect(screen.getByRole('button', { name: 'Próxima' })).toBeDisabled()
  })

  it('no celular vira uma lista, com as mesmas informações', async () => {
    setViewport('mobile')
    addExpense()
    renderApp('/movimentacoes')

    const list = await screen.findByRole('list', { name: 'Movimentações' })
    expect(screen.queryByRole('table')).toBeNull()
    await waitFor(() => expect(textOf(list)).toContain('Despesa · Alimentação'))
    expect(textOf(list)).toContain('Nubank')
    expect(textOf(list)).toContain('29/12/2026')
    expect(textOf(list)).toContain('− R$ 80,00')
  })

  it('se a atualização falhar, avisa que os valores na tela podem estar velhos', async () => {
    addExpense()
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await row('Almoço')
    await pick(user, 'Nova movimentação', 'Transferência')
    await user.type(field('Valor (R$)'), '10')
    await choose(user, 'De', 'Nubank')
    await choose(user, 'Para', 'Carteira')
    api.respondOnce('GET', '/transactions', problem(400, 'Falhou'))
    await user.click(screen.getByRole('button', { name: 'Transferir' }))

    expect(await screen.findByText('Os valores na tela podem estar desatualizados')).toBeVisible()
    expect(await row('Almoço')).toBeVisible()
  })
})

describe('registro', () => {
  it('receita: envia o valor exato e só categorias de receita são oferecidas', async () => {
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await pick(user, 'Nova movimentação', 'Receita')
    await user.type(field('Valor (R$)'), '1.234,56')
    await choose(user, 'Fonte que recebe', 'Nubank')
    await user.click(screen.getByRole('combobox', { name: 'Categoria' }))
    expect(screen.getAllByRole('option').map((option) => option.textContent)).toEqual(['Salário'])
    await user.click(screen.getByRole('option', { name: 'Salário' }))
    await user.type(field('Descrição (opcional)'), 'Pagamento')
    await user.click(screen.getByRole('button', { name: 'Registrar receita' }))

    expect(textOf(await row('Pagamento'))).toContain('+ R$ 1.234,56')
    expect(api.bodiesOf('POST', '/transactions')).toEqual([
      {
        type: 'Income',
        amount: 1234.56,
        date: '2026-12-29',
        description: 'Pagamento',
        sourceId: account.id,
        categoryId: api.globalCategories.salary.id,
        pending: false,
      },
    ])
    expect(api.balanceOf(account.id)).toBe(1234.56)
  })

  it('despesa pendente: aparece como pendente e não muda o saldo', async () => {
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await pick(user, 'Nova movimentação', 'Despesa')
    await user.type(field('Valor (R$)'), '900')
    await choose(user, 'Fonte usada', 'Nubank')
    await choose(user, 'Categoria', 'Moradia')
    await user.type(field('Descrição (opcional)'), 'Aluguel')
    await user.click(field('Registrar como pendente'))
    await user.click(screen.getByRole('button', { name: 'Registrar despesa' }))

    expect(textOf(await row('Aluguel'))).toContain('Pendente')
    expect(await screen.findByText('Registrada como pendente. O saldo não mudou.')).toBeVisible()
    expect(api.balanceOf(account.id)).toBe(0)
  })

  it('transferência: sem categoria, e a origem não é oferecida como destino', async () => {
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await pick(user, 'Nova movimentação', 'Transferência')
    expect(screen.queryByRole('combobox', { name: 'Categoria', hidden: false })).toBeNull()
    await user.type(field('Valor (R$)'), '300')
    await choose(user, 'De', 'Nubank')
    await user.click(screen.getByRole('combobox', { name: 'Para' }))
    expect(screen.getAllByRole('option').map((option) => option.textContent)).toEqual(['Carteira'])
    await user.click(screen.getByRole('option', { name: 'Carteira' }))
    await user.click(screen.getByRole('button', { name: 'Transferir' }))

    await screen.findByText('Nubank → Carteira')
    expect(api.bodiesOf('POST', '/transactions')).toEqual([
      expect.objectContaining({ type: 'Transfer', sourceId: account.id, destinationSourceId: wallet.id }),
    ])
    expect(api.bodiesOf('POST', '/transactions')[0]).not.toHaveProperty('categoryId')
    expect([api.balanceOf(account.id), api.balanceOf(wallet.id)]).toEqual([-300, 300])
  })

  it('clique duplo no envio registra uma vez só', async () => {
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await pick(user, 'Nova movimentação', 'Transferência')
    await user.type(field('Valor (R$)'), '300')
    await choose(user, 'De', 'Nubank')
    await choose(user, 'Para', 'Carteira')
    await user.dblClick(screen.getByRole('button', { name: 'Transferir' }))

    await screen.findByText('Nubank → Carteira')
    expect(api.bodiesOf('POST', '/transactions')).toHaveLength(1)
  })

  it('se a resposta se perder, manda conferir em vez de sugerir repetir', async () => {
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await pick(user, 'Nova movimentação', 'Transferência')
    await user.type(field('Valor (R$)'), '300')
    await choose(user, 'De', 'Nubank')
    await choose(user, 'Para', 'Carteira')
    api.respondOnce('POST', '/transactions', { status: 0 })
    await user.click(screen.getByRole('button', { name: 'Transferir' }))

    expect(await dialog().findByRole('alert')).toHaveTextContent(/pode ter sido registrada. Confira a lista/)
    expect(api.requests.filter(({ method, path }) => method === 'POST' && path === '/transactions')).toHaveLength(1)
  })

  it('fonte arquivada e categoria arquivada não são oferecidas', async () => {
    api.addSource({ name: 'Antiga', type: 'Cash', archivedAt: '2026-01-01T00:00:00+00:00' })
    api.addCategory({ name: 'Extinta', kind: 'Expense', archivedAt: '2026-01-01T00:00:00+00:00' })
    const user = userEvent.setup()
    renderApp('/movimentacoes')
    await pick(user, 'Nova movimentação', 'Despesa')

    await user.click(screen.getByRole('combobox', { name: 'Fonte usada' }))
    expect(screen.queryByRole('option', { name: /Antiga/ })).toBeNull()
    await user.click(screen.getByRole('option', { name: 'Nubank' }))
    await user.click(screen.getByRole('combobox', { name: 'Categoria' }))
    expect(screen.queryByRole('option', { name: /Extinta/ })).toBeNull()
  })
})

describe('detalhes e situação', () => {
  it('confirmar pede confirmação, muda o saldo uma vez e some como opção', async () => {
    const { id } = addExpense({ status: 'Pending' })
    const user = userEvent.setup()
    renderApp(`/movimentacoes/${id}`)
    await user.click(await screen.findByRole('button', { name: 'Confirmar' }))
    expect(api.balanceOf(account.id)).toBe(0)
    await user.dblClick(dialog().getByRole('button', { name: 'Confirmar' }))

    expect(await screen.findByText('Confirmada')).toBeVisible()
    expect(api.balanceOf(account.id)).toBe(-80)
    expect(api.bodiesOf('POST', `/transactions/${id}/confirm`)).toHaveLength(1)
    expect(button('Confirmar')).toBeNull()
    expect(button('Cancelar movimentação')).toBeNull()
  })

  it('já confirmada em outra aba: mostra a recusa da API e atualiza a tela', async () => {
    const pending = addExpense({ status: 'Pending' })
    const user = userEvent.setup()
    renderApp(`/movimentacoes/${pending.id}`)
    await user.click(await screen.findByRole('button', { name: 'Confirmar' }))
    pending.status = 'Confirmed'
    await user.click(dialog().getByRole('button', { name: 'Confirmar' }))

    expect(await screen.findByText('Já entrou no saldo.')).toBeInTheDocument()
    expect(api.balanceOf(account.id)).toBe(-80)
  })

  it('pendente com data futura não pode ser confirmada ainda', async () => {
    const { id } = addExpense({ status: 'Pending', date: '2027-01-05' })
    renderApp(`/movimentacoes/${id}`)

    expect(await screen.findByRole('button', { name: 'Confirmar' })).toBeDisabled()
    expect(main()).toContain('Pode ser confirmada a partir de 05/01/2027.')
  })

  it('cancelada não oferece mais nenhuma ação', async () => {
    const { id } = addExpense({ status: 'Pending' })
    const user = userEvent.setup()
    renderApp(`/movimentacoes/${id}`)
    await user.click(await screen.findByRole('button', { name: 'Cancelar movimentação' }))
    await user.click(dialog().getByRole('button', { name: 'Cancelar movimentação' }))

    expect(await screen.findByText('Cancelada')).toBeVisible()
    expect(['Confirmar', 'Editar', 'Estornar', 'Cancelar movimentação'].map(button)).toEqual([null, null, null, null])
    expect(api.balanceOf(account.id)).toBe(0)
  })

  it('estornar cria outro lançamento, devolve o saldo e não pode ser repetido', async () => {
    const { id } = addExpense()
    const user = userEvent.setup()
    renderApp(`/movimentacoes/${id}`)
    await user.click(await screen.findByRole('button', { name: 'Estornar' }))
    await user.click(dialog().getByRole('button', { name: 'Estornar' }))

    expect(await screen.findByText('Estornada')).toBeVisible()
    expect(button('Estornar')).toBeNull()
    expect(api.state.transactions).toHaveLength(2)
    expect(api.balanceOf(account.id)).toBe(0)
  })

  it('pendente: muda valor e data, e envia só o que mudou', async () => {
    const { id } = addExpense({ status: 'Pending' })
    const user = userEvent.setup()
    renderApp(`/movimentacoes/${id}`)
    await user.click(await screen.findByRole('button', { name: 'Editar' }))
    expect(field('Valor (R$)')).toHaveValue('80,00')
    await user.clear(field('Valor (R$)'))
    await user.type(field('Valor (R$)'), '95,90')
    await user.click(screen.getByRole('button', { name: 'Salvar' }))

    await waitFor(() => expect(main()).toContain('R$ 95,90'))
    expect(api.bodiesOf('PATCH', `/transactions/${id}`)).toEqual([{ amount: 95.9 }])
  })

  it('confirmada: só a descrição e a categoria podem mudar', async () => {
    const { id } = addExpense()
    const user = userEvent.setup()
    renderApp(`/movimentacoes/${id}`)
    await user.click(await screen.findByRole('button', { name: 'Editar' }))
    const form = within(screen.getByRole('dialog'))
    expect(form.queryByLabelText('Valor (R$)')).toBeNull()
    expect(form.queryByLabelText('Data')).toBeNull()

    await choose(user, 'Categoria', 'Moradia')
    await user.click(screen.getByRole('button', { name: 'Salvar' }))

    await waitFor(() => expect(main()).toContain('Moradia'))
    expect(api.bodiesOf('PATCH', `/transactions/${id}`)).toEqual([{ categoryId: api.globalCategories.housing.id }])
  })

  it('pagamento de fatura e caixinha são só leitura aqui', async () => {
    const payment = api.addTransaction({
      type: 'CardPayment',
      amount: 500,
      sourceId: account.id,
      description: 'Fatura',
    })
    renderApp(`/movimentacoes/${payment.id}`)

    expect(await screen.findByText(/será alterada na tela dele/)).toBeVisible()
    expect(button('Estornar')).toBeNull()
  })

  it('volta para a lista com os mesmos filtros', async () => {
    addExpense()
    const user = userEvent.setup()
    const router = renderApp('/movimentacoes?de=2026-12-01&ate=2026-12-31&tipo=Expense')
    await user.click(await screen.findByRole('link', { name: 'Almoço' }))
    await user.click(await screen.findByRole('link', { name: 'Todas as movimentações' }))

    expect(router.state.location.search).toBe('?de=2026-12-01&ate=2026-12-31&tipo=Expense')
  })
})
