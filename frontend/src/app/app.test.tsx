import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'

import { renderApp } from '@/test/render-app'
import { startFakeApi } from '@/test/server'
import { setViewport } from '@/test/viewport'

beforeEach(() => void startFakeApi())

const menu = () => screen.getByRole('navigation', { name: 'Principal' })

describe('navegação', () => {
  it('abre no início, com o título da página e o item do menu marcado', async () => {
    renderApp('/')

    expect(await screen.findByRole('heading', { level: 1, name: 'Visão geral' })).toBeVisible()
    expect(document.title).toBe('Visão geral · PFM')
    expect(within(menu()).getByRole('link', { name: 'Visão geral' })).toHaveAttribute('aria-current', 'page')
  })

  it('troca de página pelo menu, atualizando título, item ativo e foco', async () => {
    const user = userEvent.setup()
    renderApp('/')

    await screen.findByText('Olá, Ana')
    await user.click(within(menu()).getByRole('link', { name: 'Categorias' }))

    expect(await screen.findByRole('heading', { level: 1, name: 'Categorias' })).toBeVisible()
    expect(document.title).toBe('Categorias · PFM')
    expect(within(menu()).getByRole('link', { name: 'Categorias' })).toHaveAttribute('aria-current', 'page')
    expect(within(menu()).getByRole('link', { name: 'Visão geral' })).not.toHaveAttribute('aria-current')
    expect(screen.getByRole('main')).toHaveFocus()
  })

  it('módulos ainda sem página aparecem como "Em breve" e não são links', async () => {
    renderApp('/')
    await screen.findByText('Olá, Ana')

    const item = within(menu()).getByText('Cartões').closest('li')
    expect(item).toHaveTextContent('Cartões Em breve')
    expect(within(item!).queryByRole('link')).toBeNull()
  })

  it('endereço desconhecido mostra a página de erro com volta ao início', async () => {
    const user = userEvent.setup()
    const router = renderApp('/nao-existe')

    expect(await screen.findByText('Esta página não existe')).toBeVisible()
    await user.click(screen.getByRole('link', { name: 'Voltar ao início' }))

    expect(router.state.location.pathname).toBe('/')
  })

  it('com o Design System desligado, a página e o link não existem', async () => {
    renderApp('/design-system', { designSystemEnabled: false })

    expect(await screen.findByText('Esta página não existe')).toBeVisible()
    expect(within(menu()).queryByRole('link', { name: 'Design System' })).toBeNull()
  })

  it('erro ao abrir uma página mantém o menu e não mostra detalhes técnicos', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {})
    vi.doMock('@/features/design-system/design-system-page', () => ({
      DesignSystemPage: () => {
        throw new Error('detalhe interno')
      },
    }))
    renderApp('/design-system')

    expect(await screen.findByText('Não foi possível abrir esta página')).toBeVisible()
    expect(screen.queryByText(/detalhe interno/)).toBeNull()
    expect(menu()).toBeVisible()
    vi.doUnmock('@/features/design-system/design-system-page')
  })
})

describe('menu no celular', () => {
  it('abre pelo botão e fecha ao escolher uma página, com o foco no conteúdo novo', async () => {
    setViewport('mobile')
    const user = userEvent.setup()
    renderApp('/')
    await screen.findByText('Olá, Ana')
    expect(screen.queryByRole('navigation', { name: 'Principal' })).toBeNull()

    await user.click(screen.getByRole('button', { name: 'Abrir menu' }))
    const drawer = screen.getByRole('dialog', { name: 'Menu' })
    await user.click(within(drawer).getByRole('link', { name: 'Categorias' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(await screen.findByRole('heading', { level: 1, name: 'Categorias' })).toBeVisible()
    await waitFor(() => expect(screen.getByRole('main')).toHaveFocus())
  })

  it('fecha com Esc e devolve o foco ao botão', async () => {
    setViewport('mobile')
    const user = userEvent.setup()
    renderApp('/')

    const trigger = await screen.findByRole('button', { name: 'Abrir menu' })
    await user.click(trigger)
    await user.keyboard('{Escape}')

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(trigger).toHaveFocus())
  })

  it('dá lugar à barra fixa quando a tela aumenta', async () => {
    setViewport('mobile')
    const user = userEvent.setup()
    renderApp('/')
    await user.click(await screen.findByRole('button', { name: 'Abrir menu' }))

    setViewport('desktop')

    expect(screen.queryByRole('dialog')).toBeNull()
    expect(menu()).toBeVisible()
  })
})
