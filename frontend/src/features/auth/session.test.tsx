import { act, fireEvent, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'

import { pick } from '@/test/actions'
import { problem } from '@/test/fake-api'
import { renderApp } from '@/test/render-app'
import { startFakeApi } from '@/test/server'

const heading = (name: string) => screen.findByRole('heading', { level: 1, name })
/** O navegador avisa assim que a aba voltou a ser usada. */
const returnToTab = () => fireEvent(window, new Event('visibilitychange'))

function openSources() {
  const api = startFakeApi()
  api.addSource({ name: 'Conta da Ana', type: 'BankAccount' })
  api.addSource({ name: 'Conta da Bia', type: 'BankAccount' }, api.bia)
  const router = renderApp('/fontes')
  return { api, router, user: userEvent.setup() }
}

describe('quem está logado', () => {
  it('é só quem a API confirma: nada da página privada aparece antes da resposta', async () => {
    startFakeApi()
    renderApp('/')

    expect(screen.getByText('Verificando a sessão')).toBeInTheDocument()
    expect(screen.queryByRole('navigation')).toBeNull()
    expect(await heading('Visão geral')).toBeVisible()
  })

  it('com a API fora do ar não se presume nada, e dá para tentar de novo', async () => {
    const api = startFakeApi()
    api.respondOnce('GET', '/auth/me', problem(400, 'Falha'))
    renderApp('/')

    expect(await screen.findByText('Não foi possível abrir o PFM')).toBeVisible()
    expect(screen.queryByLabelText('Senha')).toBeNull()
    await userEvent.click(screen.getByRole('button', { name: 'Tentar de novo' }))

    expect(await screen.findByText('Olá, Ana')).toBeVisible()
  })

  it('já logado, a tela de login leva ao início', async () => {
    startFakeApi()
    const router = renderApp('/entrar')

    expect(await screen.findByText('Olá, Ana')).toBeVisible()
    expect(router.state.location.pathname).toBe('/')
  })
})

describe('saída', () => {
  it('encerra na API, some com os dados e bloqueia as páginas', async () => {
    const { api, router, user } = openSources()
    expect(await screen.findByText('Conta da Ana')).toBeVisible()

    await pick(user, 'Conta de Ana', 'Sair')

    expect(await heading('Entrar')).toBeVisible()
    expect(api.state.session).toBeNull()
    expect(screen.queryByText('Sua sessão terminou')).toBeNull()

    const requestsBefore = api.requests.length
    await act(() => router.navigate('/fontes'))
    expect(await heading('Entrar')).toBeVisible()
    expect(screen.queryByText('Conta da Ana')).toBeNull()
    expect(api.requests).toHaveLength(requestsBefore)
  })

  it('se a API não encerrar a sessão, a pessoa continua dentro e é avisada', async () => {
    const { api, user } = openSources()
    await screen.findByText('Conta da Ana')
    api.respondOnce('POST', '/auth/logout', problem(500, 'Ocorreu um erro inesperado.'))

    await pick(user, 'Conta de Ana', 'Sair')

    expect(await screen.findByText('Não foi possível sair.')).toBeVisible()
    expect(screen.getByText('Conta da Ana')).toBeVisible()
  })

  it('se só as outras sessões ficarem abertas, sai desta e avisa', async () => {
    const { api, user } = openSources()
    await screen.findByText('Conta da Ana')
    api.respondOnce('POST', '/auth/logout', () => {
      api.state.session = null
      return problem(500, 'Não foi possível encerrar as outras sessões.')
    })

    await pick(user, 'Conta de Ana', 'Sair')

    expect(await heading('Entrar')).toBeVisible()
    expect(screen.queryByText('Conta da Ana')).toBeNull()
  })
})

describe('sessão expirada', () => {
  it('descoberta numa consulta: vai ao login, avisa e volta à mesma página depois', async () => {
    const { api, router } = openSources()
    await screen.findByText('Conta da Ana')
    api.state.session = null

    await userEvent.click(screen.getByLabelText('Mostrar arquivadas'))

    expect(await screen.findByText('Sua sessão terminou')).toBeVisible()
    expect(screen.queryByText('Conta da Ana')).toBeNull()
    expect(router.state.location.state).toEqual({ from: '/fontes' })
  })

  it('descoberta ao salvar: nada é gravado, e a tela é bloqueada', async () => {
    const { api, user } = openSources()
    await user.click(await screen.findByRole('button', { name: 'Nova fonte' }))
    await user.type(screen.getByLabelText('Nome'), 'Carteira')
    await user.click(screen.getByRole('combobox', { name: 'Tipo' }))
    await user.click(await screen.findByRole('option', { name: 'Outra fonte' }))
    api.state.session = null

    await user.click(screen.getByRole('button', { name: 'Criar fonte' }))

    expect(await screen.findByText('Sua sessão terminou')).toBeVisible()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(api.state.sources.map(({ name }) => name)).not.toContain('Carteira')
  })

  it('descoberta ao voltar para a aba', async () => {
    const { api } = openSources()
    await screen.findByText('Conta da Ana')
    api.state.session = null

    returnToTab()

    expect(await screen.findByText('Sua sessão terminou')).toBeVisible()
    expect(screen.queryByText('Conta da Ana')).toBeNull()
  })

  it('sem uso por mais tempo que a sessão dura, a tela é conferida e bloqueada sozinha', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    try {
      const { api } = openSources()
      await screen.findByText('Conta da Ana')
      api.state.session = null

      await act(() => vi.advanceTimersByTimeAsync(31 * 60_000))

      expect(await screen.findByText('Sua sessão terminou')).toBeVisible()
      expect(screen.queryByText('Conta da Ana')).toBeNull()
    } finally {
      vi.useRealTimers()
    }
  })
})

describe('outra conta no mesmo navegador', () => {
  it('ao voltar para a aba, os dados da anterior somem e entram os da nova', async () => {
    const { api } = openSources()
    await screen.findByText('Conta da Ana')
    api.state.session = api.bia

    returnToTab()

    expect(await screen.findByText('Conta da Bia')).toBeVisible()
    expect(screen.queryByText('Conta da Ana')).toBeNull()
    expect(screen.getByRole('button', { name: 'Conta de Bia' })).toBeVisible()
  })

  it('entrou em outra aba: o aviso troca a tela sem esperar o usuário voltar', async () => {
    const { api } = openSources()
    await screen.findByText('Conta da Ana')
    api.state.session = api.bia

    const otherTab = new BroadcastChannel('pfm-session')
    otherTab.postMessage('changed')

    expect(await screen.findByText('Conta da Bia')).toBeVisible()
    expect(screen.queryByText('Conta da Ana')).toBeNull()
    otherTab.close()
  })

  it('o formulário aberto pela anterior não grava na conta da nova', async () => {
    const { api, user } = openSources()
    // A primeira escrita guarda em memória o token CSRF da Ana.
    await pick(user, 'Ações de Conta da Ana', 'Renomear')
    await user.type(screen.getByLabelText('Nome'), ' 2')
    await user.click(screen.getByRole('button', { name: 'Salvar' }))
    await screen.findByText('Conta da Ana 2')

    await user.click(screen.getByRole('button', { name: 'Nova fonte' }))
    await user.type(screen.getByLabelText('Nome'), 'Carteira da Ana')
    await user.click(screen.getByRole('combobox', { name: 'Tipo' }))
    await user.click(await screen.findByRole('option', { name: 'Outra fonte' }))
    api.state.session = api.bia
    await user.click(screen.getByRole('button', { name: 'Criar fonte' }))

    expect(await screen.findByText('Conta da Bia')).toBeVisible()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(api.bodiesOf('POST', '/financial-sources')).toEqual([])
    expect(screen.queryByText(/da Ana/)).toBeNull()
  })
})
