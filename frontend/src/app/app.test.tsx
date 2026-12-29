import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'

import { renderApp } from '@/test/render-app'
import { setViewport } from '@/test/viewport'

const menu = () => screen.getByRole('navigation', { name: 'Principal' })

describe('navegação', () => {
  it('abre no início, com o título da página e o item do menu marcado', () => {
    renderApp('/')

    expect(screen.getByRole('heading', { level: 1, name: 'Início' })).toBeVisible()
    expect(document.title).toBe('Início · PFM')
    expect(within(menu()).getByRole('link', { name: 'Início' })).toHaveAttribute('aria-current', 'page')
  })

  it('troca de página pelo menu, atualizando título, item ativo e foco', async () => {
    const user = userEvent.setup()
    renderApp('/')

    await user.click(within(menu()).getByRole('link', { name: 'Design System' }))

    expect(await screen.findByRole('heading', { level: 1, name: 'Design System' })).toBeVisible()
    expect(document.title).toBe('Design System · PFM')
    expect(within(menu()).getByRole('link', { name: 'Design System' })).toHaveAttribute('aria-current', 'page')
    expect(within(menu()).getByRole('link', { name: 'Início' })).not.toHaveAttribute('aria-current')
    expect(screen.getByRole('main')).toHaveFocus()
  })

  it('módulos ainda sem página aparecem como "Em breve" e não são links', () => {
    renderApp('/')

    const item = within(menu()).getByText('Lançamentos').closest('li')
    expect(item).toHaveTextContent('Lançamentos Em breve')
    expect(within(item!).queryByRole('link')).toBeNull()
  })

  it('endereço desconhecido mostra a página de erro com volta ao início', async () => {
    const user = userEvent.setup()
    const router = renderApp('/nao-existe')

    expect(screen.getByText('Esta página não existe')).toBeVisible()
    await user.click(screen.getByRole('link', { name: 'Voltar ao início' }))

    expect(router.state.location.pathname).toBe('/')
  })

  it('com o Design System desligado, a página e o link não existem', () => {
    renderApp('/design-system', { designSystemEnabled: false })

    expect(screen.getByText('Esta página não existe')).toBeVisible()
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
    expect(screen.queryByRole('navigation', { name: 'Principal' })).toBeNull()

    await user.click(screen.getByRole('button', { name: 'Abrir menu' }))
    const drawer = screen.getByRole('dialog', { name: 'Menu' })
    await user.click(within(drawer).getByRole('link', { name: 'Design System' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(await screen.findByRole('heading', { level: 1, name: 'Design System' })).toBeVisible()
    await waitFor(() => expect(screen.getByRole('main')).toHaveFocus())
  })

  it('fecha com Esc e devolve o foco ao botão', async () => {
    setViewport('mobile')
    const user = userEvent.setup()
    renderApp('/')

    const trigger = screen.getByRole('button', { name: 'Abrir menu' })
    await user.click(trigger)
    await user.keyboard('{Escape}')

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(trigger).toHaveFocus())
  })

  it('dá lugar à barra fixa quando a tela aumenta', async () => {
    setViewport('mobile')
    const user = userEvent.setup()
    renderApp('/')
    await user.click(screen.getByRole('button', { name: 'Abrir menu' }))

    setViewport('desktop')

    expect(screen.queryByRole('dialog')).toBeNull()
    expect(menu()).toBeVisible()
  })
})
