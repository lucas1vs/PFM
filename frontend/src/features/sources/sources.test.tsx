import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { choose, dialog, pick, textOf } from '@/test/actions'
import type { FakeApi } from '@/test/fake-api'
import { problem } from '@/test/fake-api'
import { renderApp } from '@/test/render-app'
import { startFakeApi } from '@/test/server'

let api: FakeApi

beforeEach(() => {
  vi.useFakeTimers({ now: new Date('2026-12-29T15:00:00Z'), toFake: ['Date'] })
  api = startFakeApi()
})
afterEach(() => vi.useRealTimers())

const group = (name: string) => screen.findByRole('region', { name })
const row = async (name: string) => (await screen.findByRole('link', { name })).closest('li')!

/** Conta com 100,10 + 0,20, e um VR com 500. */
function seed() {
  const account = api.addSource({ name: 'Nubank', type: 'BankAccount' })
  const voucher = api.addSource({ name: 'Alelo', type: 'MealVoucher' })
  api.addTransaction({ type: 'Income', amount: 100.1, sourceId: account.id, date: '2026-11-10' })
  api.addTransaction({ type: 'Income', amount: 0.2, sourceId: account.id })
  api.addTransaction({ type: 'Income', amount: 500, sourceId: voucher.id })
  return { account, voucher }
}

describe('lista', () => {
  it('separa os benefícios do dinheiro de uso geral, e nenhum total junta os dois', async () => {
    seed()
    renderApp('/fontes')

    const general = await group('Dinheiro de uso geral')
    const benefits = await group('Benefícios de uso restrito')
    await waitFor(() => expect(textOf(general)).toContain('Total: R$ 100,30'))

    expect(within(general).getByText('Nubank')).toBeVisible()
    expect(within(general).queryByText('Alelo')).toBeNull()
    expect(within(benefits).getByText('Alelo')).toBeVisible()
    expect(textOf(benefits)).toContain('Total: R$ 500,00')
    expect(textOf(benefits)).toContain('Não são dinheiro livre')
    expect(textOf(document.body)).not.toContain('600,30')
  })

  it.each([
    ['MealVoucher', 'Vale-refeição (VR)'],
    ['FoodVoucher', 'Vale-alimentação (VA)'],
    ['TransportVoucher', 'Vale-transporte (VT)'],
  ])('%s fica nos benefícios', async (type, label) => {
    api.addSource({ name: 'Cartão da empresa', type })
    renderApp('/fontes')

    const benefits = await group('Benefícios de uso restrito')
    expect(within(benefits).getByText(label)).toBeVisible()
    expect(screen.queryByRole('region', { name: 'Dinheiro de uso geral' })).toBeNull()
  })

  it('mostra os saldos e os totais da API como vieram, sem recalcular', async () => {
    const { account } = seed()
    api.respondOnce('GET', '/financial-sources', {
      status: 200,
      body: [
        {
          id: account.id,
          name: 'Nubank',
          type: 'BankAccount',
          isArchived: false,
          createdAt: account.createdAt,
          balance: -1234.56,
        },
      ],
    })
    api.respondOnce('GET', '/dashboard/overview', {
      status: 200,
      body: {
        current: { availability: { freeMoney: { total: 7, sources: [] }, benefits: { total: 0, sources: [] } } },
      },
    })
    renderApp('/fontes')

    expect(textOf(await row('Nubank'))).toContain('-R$ 1.234,56')
    const general = await group('Dinheiro de uso geral')
    await waitFor(() => expect(textOf(general)).toContain('Total: R$ 7,00'))
  })

  it('vazia, convida a criar a primeira', async () => {
    renderApp('/fontes')

    await userEvent.click(await screen.findByRole('button', { name: 'Criar a primeira fonte' }))

    expect(screen.getByRole('dialog', { name: 'Nova fonte financeira' })).toBeVisible()
  })

  it('com erro, explica e deixa tentar de novo', async () => {
    seed()
    api.respondOnce('GET', '/financial-sources', problem(400, 'Falhou', 'Algo deu errado.'))
    renderApp('/fontes')

    expect(await screen.findByText('Não foi possível carregar as fontes')).toBeVisible()
    expect(screen.queryByText('Nenhuma fonte financeira')).toBeNull()
    await userEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))

    expect(await row('Nubank')).toBeVisible()
  })

  it('arquivadas só aparecem a pedido', async () => {
    api.addSource({ name: 'Ativa', type: 'Cash' })
    api.addSource({ name: 'Antiga', type: 'Cash', archivedAt: '2026-01-01T00:00:00+00:00' })
    renderApp('/fontes')
    await row('Ativa')
    expect(screen.queryByText('Antiga')).toBeNull()

    await userEvent.click(screen.getByLabelText('Mostrar arquivadas'))

    expect(textOf(await row('Antiga'))).toContain('Arquivada')
  })
})

describe('cadastro', () => {
  it('cria com o nome sem espaços nas pontas e atualiza a lista', async () => {
    const user = userEvent.setup()
    renderApp('/fontes')
    await user.click(await screen.findByRole('button', { name: 'Nova fonte' }))
    await user.type(screen.getByLabelText('Nome'), '  Sodexo ')
    await choose(user, 'Tipo', 'Vale-alimentação (VA)')
    await user.click(screen.getByRole('button', { name: 'Criar fonte' }))

    expect(within(await group('Benefícios de uso restrito')).getByText('Sodexo')).toBeVisible()
    expect(api.bodiesOf('POST', '/financial-sources')).toEqual([{ name: 'Sodexo', type: 'FoodVoucher' }])
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  })

  it('exige nome e tipo antes de chamar a API', async () => {
    const user = userEvent.setup()
    renderApp('/fontes')
    await user.click(await screen.findByRole('button', { name: 'Nova fonte' }))
    await user.click(screen.getByRole('button', { name: 'Criar fonte' }))

    expect(await screen.findByText('Nome é obrigatório.')).toBeVisible()
    expect(screen.getByText('Tipo é obrigatório.')).toBeVisible()
    expect(api.bodiesOf('POST', '/financial-sources')).toEqual([])
  })

  it('nome repetido: mostra a recusa da API e mantém o que foi digitado', async () => {
    seed()
    const user = userEvent.setup()
    renderApp('/fontes')
    await user.click(await screen.findByRole('button', { name: 'Nova fonte' }))
    await user.type(screen.getByLabelText('Nome'), 'nubank')
    await choose(user, 'Tipo', 'Outra fonte')
    await user.click(screen.getByRole('button', { name: 'Criar fonte' }))

    expect(await dialog().findByRole('alert')).toHaveTextContent('Já existe uma fonte financeira')
    expect(screen.getByLabelText('Nome')).toHaveValue('nubank')
  })

  it('renomear e arquivar passam pela API, e arquivar pede confirmação', async () => {
    const { account } = seed()
    const user = userEvent.setup()
    renderApp('/fontes')
    await pick(user, 'Ações de Nubank', 'Renomear')
    await user.clear(screen.getByLabelText('Nome'))
    await user.type(screen.getByLabelText('Nome'), 'Conta principal')
    await user.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(await row('Conta principal')).toBeVisible()

    await pick(user, 'Ações de Conta principal', 'Arquivar')
    expect(api.bodiesOf('POST', `/financial-sources/${account.id}/archive`)).toEqual([])
    await user.click(dialog().getByRole('button', { name: 'Arquivar' }))

    await waitFor(() => expect(screen.queryByRole('link', { name: 'Conta principal' })).toBeNull())
    expect(api.state.sources[0]?.archivedAt).not.toBeNull()
  })
})

describe('detalhes', () => {
  it('mostra tipo, uso, saldo e o saldo em outra data, todos da API', async () => {
    const { account } = seed()
    const user = userEvent.setup()
    renderApp(`/fontes/${account.id}`)

    expect(await screen.findByRole('heading', { level: 2, name: 'Nubank' })).toBeVisible()
    expect(textOf(screen.getByRole('main'))).toContain('R$ 100,30')

    const date = screen.getByLabelText('Data')
    await user.type(date, '30112026')
    expect(date).toHaveValue('30/11/2026')
    await waitFor(() => expect(textOf(screen.getByRole('main'))).toContain('Em 30/11/2026: R$ 100,10'))
    expect(api.requests.at(-1)?.query.get('date')).toBe('2026-11-30')

    const before = api.requests.length
    await user.clear(date)
    await user.type(date, '31112026')
    expect(await screen.findByText('Informe uma data válida, no formato dd/mm/aaaa.')).toBeVisible()
    await user.clear(date)
    await user.type(date, '30122026')
    expect(await screen.findByText('A data não pode ser futura.')).toBeVisible()
    expect(api.requests).toHaveLength(before)
  })

  it('de outro usuário não é encontrada', async () => {
    const other = api.addSource({ name: 'Conta da Bia', type: 'Cash' }, api.bia)
    renderApp(`/fontes/${other.id}`)

    expect(await screen.findByText('Não foi possível abrir a fonte')).toBeVisible()
    expect(screen.queryByText('Conta da Bia')).toBeNull()
  })
})
