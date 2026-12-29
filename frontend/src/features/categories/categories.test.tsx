import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, expect, it } from 'vitest'

import { dialog, pick } from '@/test/actions'
import type { FakeApi } from '@/test/fake-api'
import { renderApp } from '@/test/render-app'
import { startFakeApi } from '@/test/server'

let api: FakeApi

beforeEach(() => {
  api = startFakeApi()
})

const line = async (name: string) => (await screen.findByText(name)).closest('li')!

it('separa despesas de receitas', async () => {
  renderApp('/categorias')
  expect(await screen.findByText('Alimentação')).toBeVisible()
  expect(screen.queryByText('Salário')).toBeNull()

  await userEvent.click(screen.getByRole('tab', { name: 'Receitas' }))

  expect(await screen.findByText('Salário')).toBeVisible()
  expect(screen.queryByText('Alimentação')).toBeNull()
})

it('as padrão são identificadas e só aceitam subcategoria, como na API', async () => {
  const user = userEvent.setup()
  renderApp('/categorias')
  expect(await line('Alimentação')).toHaveTextContent('Padrão do PFM')

  await user.click(screen.getByRole('button', { name: 'Ações de Alimentação' }))
  const items = (await screen.findAllByRole('menuitem')).map((item) => item.textContent)
  expect(items).toEqual(['Ver movimentações', 'Criar subcategoria'])

  await user.click(screen.getByRole('menuitem', { name: 'Criar subcategoria' }))
  await user.type(screen.getByLabelText('Nome'), 'Mercado')
  await user.click(screen.getByRole('button', { name: 'Criar categoria' }))

  const subcategories = await screen.findByRole('list', { name: 'Subcategorias de Alimentação' })
  expect(within(subcategories).getByText('Mercado')).toBeVisible()
  expect(api.bodiesOf('POST', '/categories')).toEqual([{ name: 'Mercado', parentId: api.globalCategories.food.id }])
})

it('cria no tipo da aba aberta', async () => {
  const user = userEvent.setup()
  renderApp('/categorias')
  await user.click(await screen.findByRole('tab', { name: 'Receitas' }))
  await user.click(screen.getByRole('button', { name: 'Nova categoria' }))
  expect(screen.getByRole('dialog', { name: 'Nova categoria de receita' })).toBeVisible()
  await user.type(screen.getByLabelText('Nome'), 'Freela')
  await user.click(screen.getByRole('button', { name: 'Criar categoria' }))

  expect(await screen.findByText('Freela')).toBeVisible()
  expect(api.bodiesOf('POST', '/categories')).toEqual([{ name: 'Freela', kind: 'Income' }])
})

it('nome repetido mostra a recusa da API no formulário', async () => {
  const user = userEvent.setup()
  renderApp('/categorias')
  await user.click(await screen.findByRole('button', { name: 'Nova categoria' }))
  await user.type(screen.getByLabelText('Nome'), 'moradia')
  await user.click(screen.getByRole('button', { name: 'Criar categoria' }))

  expect(await dialog().findByRole('alert')).toHaveTextContent('Já existe uma categoria ativa com esse nome.')
})

it('renomeia, arquiva com confirmação e reativa uma própria', async () => {
  api.addCategory({ name: 'Pets', kind: 'Expense' })
  const user = userEvent.setup()
  renderApp('/categorias')

  await pick(user, 'Ações de Pets', 'Renomear')
  await user.type(screen.getByLabelText('Nome'), ' e plantas')
  await user.click(screen.getByRole('button', { name: 'Salvar' }))
  await screen.findByText('Pets e plantas')

  await pick(user, 'Ações de Pets e plantas', 'Arquivar')
  await user.click(dialog().getByRole('button', { name: 'Arquivar' }))
  await waitFor(() => expect(screen.queryByRole('button', { name: 'Ações de Pets e plantas' })).toBeNull())

  await user.click(screen.getByLabelText('Mostrar arquivadas'))
  expect(await line('Pets e plantas')).toHaveTextContent('Arquivada')
  await pick(user, 'Ações de Pets e plantas', 'Reativar')
  await waitFor(async () => expect(await line('Pets e plantas')).not.toHaveTextContent('Arquivada'))
})
