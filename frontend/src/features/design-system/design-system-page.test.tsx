import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, expect, it } from 'vitest'

import { renderApp } from '@/test/render-app'
import { startFakeApi } from '@/test/server'

beforeEach(() => void startFakeApi())

it('mostra todas as seções pedidas para a referência visual', async () => {
  renderApp('/design-system')
  await screen.findByRole('heading', { level: 1, name: 'Design System' })

  const sections = within(await screen.findByRole('main')).getAllByRole('heading', { level: 2 })
  expect(sections.map((heading) => heading.textContent)).toEqual([
    'Cores',
    'Tipografia',
    'Botões',
    'Formulários',
    'Etiquetas e indicadores',
    'Cartões',
    'Modais',
    'Mensagens',
    'Carregamento e vazio',
    'Navegação',
  ])
})

it('formulário mostra os erros, foca o primeiro campo e aceita o envio corrigido', async () => {
  const user = userEvent.setup()
  renderApp('/design-system')

  await user.click(await screen.findByRole('button', { name: 'Enviar exemplo' }))
  const name = screen.getByRole('textbox', { name: 'Nome da conta' })
  expect(await screen.findByText('Informe o nome da conta.')).toBeVisible()
  expect(screen.getByText('Escolha o tipo da conta.')).toBeVisible()
  expect(name).toHaveFocus()

  await user.type(name, 'Carteira')
  await user.click(screen.getByRole('combobox', { name: 'Tipo' }))
  await user.click(await screen.findByRole('option', { name: 'Carteira' }))
  await user.click(screen.getByRole('button', { name: 'Enviar exemplo' }))

  expect(await screen.findByText('Exemplo enviado')).toBeInTheDocument()
  expect(screen.queryByText('Informe o nome da conta.')).toBeNull()
})

it('a ação da página aparece no cabeçalho e some ao sair', async () => {
  const user = userEvent.setup()
  renderApp('/design-system')
  const header = await screen.findByRole('banner')

  await user.click(await within(header).findByRole('button', { name: 'Ação da página' }))
  expect(screen.getByRole('dialog', { name: 'Estornar lançamento?' })).toBeVisible()
  await user.keyboard('{Escape}')

  await user.click(
    within(screen.getByRole('navigation', { name: 'Principal' })).getByRole('link', { name: 'Visão geral' }),
  )
  await waitFor(() => expect(within(header).queryByRole('button', { name: 'Ação da página' })).toBeNull())
})
