import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'

import { CODE, PASSWORD, problem, RESET_TOKEN } from '@/test/fake-api'
import { renderApp } from '@/test/render-app'
import { startFakeApi } from '@/test/server'

const heading = (name: string) => screen.findByRole('heading', { level: 1, name })
const button = (name: string) => screen.getByRole('button', { name })

function open(path: string) {
  const api = startFakeApi({ loggedIn: false })
  const router = renderApp(path)
  return { api, router, user: userEvent.setup() }
}

type User = ReturnType<typeof userEvent.setup>

async function signIn(user: User, { email = 'ana@example.com', password = PASSWORD } = {}) {
  await user.type(await screen.findByLabelText('E-mail'), email)
  await user.type(screen.getByLabelText('Senha'), password)
  await user.click(button('Entrar'))
}

async function confirmCode(user: User, code = CODE) {
  await user.type(await screen.findByLabelText('Código de 6 dígitos'), code)
  await user.click(button('Confirmar e entrar'))
}

describe('login', () => {
  it('rota privada leva ao login, e o login completo devolve à página pedida, com os filtros', async () => {
    const { user, router } = open('/movimentacoes?tipo=Transfer')
    expect(await heading('Entrar')).toBeVisible()

    await signIn(user)
    expect(await heading('Confirme que é você')).toBeVisible()
    expect(screen.getByText('Enviamos um código de acesso para o seu e-mail.')).toBeVisible()
    await confirmCode(user)

    expect(await heading('Movimentações')).toBeVisible()
    expect(router.state.location.search).toBe('?tipo=Transfer')
  })

  it('senha errada mostra a recusa da API e não abre sessão', async () => {
    const { api, user } = open('/entrar')

    await signIn(user, { password: 'errada' })

    expect(await screen.findByRole('alert')).toHaveTextContent('E-mail ou senha inválidos.')
    expect(api.state.session).toBeNull()
    expect(button('Entrar')).toBeEnabled()
  })

  it('a senha aceita sozinha não basta: sem o código, a sessão não existe', async () => {
    const { user, router } = open('/entrar')
    await signIn(user)
    await heading('Confirme que é você')

    await confirmCode(user, '000000')
    expect(await screen.findByRole('alert')).toHaveTextContent('Código inválido ou expirado.')

    await router.navigate('/fontes')
    expect(await heading('Entrar')).toBeVisible()
  })

  it('em dispositivo confiável, entra sem pedir o código', async () => {
    const { api, user } = open('/entrar')
    api.respondOnce('POST', '/auth/login', () => {
      api.state.session = api.ana
      return { status: 204 }
    })

    await signIn(user)

    expect(await screen.findByText('Olá, Ana')).toBeVisible()
  })

  it('envia a escolha de confiar no dispositivo', async () => {
    const { api, user } = open('/entrar')
    await signIn(user)
    await user.click(await screen.findByLabelText('Confiar neste dispositivo'))
    await confirmCode(user)
    await screen.findByText('Olá, Ana')

    expect(api.bodiesOf('POST', '/auth/login/verify')).toEqual([{ code: CODE, rememberDevice: true }])
  })

  it('campos vazios são apontados sem chamar a API, com o foco no primeiro', async () => {
    const { api, user } = open('/entrar')
    await heading('Entrar')

    await user.click(button('Entrar'))

    expect(await screen.findByText('E-mail é obrigatório.')).toBeVisible()
    expect(screen.getByLabelText('E-mail')).toHaveAccessibleDescription('E-mail é obrigatório.')
    expect(screen.getByLabelText('E-mail')).toHaveFocus()
    expect(api.bodiesOf('POST', '/auth/login')).toEqual([])
  })

  it('a senha só aparece a pedido', async () => {
    const { user } = open('/entrar')
    const password = await screen.findByLabelText('Senha')
    expect(password).toHaveAttribute('type', 'password')

    await user.click(button('Mostrar senha'))
    expect(password).toHaveAttribute('type', 'text')
    await user.click(button('Ocultar senha'))
    expect(password).toHaveAttribute('type', 'password')
  })

  it('no limite de tentativas, diz quanto esperar', async () => {
    const { api, user } = open('/entrar')
    api.respondOnce('POST', '/auth/login', {
      ...problem(429, 'Muitas tentativas.', 'Aguarde um pouco antes de tentar novamente.'),
      headers: { 'Retry-After': '42' },
    })

    await signIn(user)

    expect(await screen.findByRole('alert')).toHaveTextContent('Tente de novo em 42 segundos.')
  })

  it('e-mail não confirmado leva à confirmação, e ela de volta ao login', async () => {
    const { api, user } = open('/entrar')
    api.respondOnce(
      'POST',
      '/auth/login',
      problem(403, 'E-mail não confirmado.', 'Confirme seu e-mail para entrar. Enviamos um novo código.'),
    )

    await signIn(user)
    expect(await heading('Confirmar e-mail')).toBeVisible()
    expect(screen.getByText('Confirme seu e-mail para entrar. Enviamos um novo código.')).toBeVisible()
    await user.type(screen.getByLabelText('Código de 6 dígitos'), CODE)
    await user.click(button('Confirmar e-mail'))

    expect(await screen.findByText('E-mail confirmado. Agora é só entrar.')).toBeVisible()
    expect(screen.getByLabelText('E-mail')).toHaveValue('ana@example.com')
    expect(screen.getByLabelText('Senha')).toHaveValue('')
  })

  it('a tela do código não abre sem a senha ter sido aceita', async () => {
    open('/entrar/codigo')
    expect(await heading('Entrar')).toBeVisible()
  })

  it('outro código só pode ser pedido depois da espera', async () => {
    const { user } = open('/entrar')
    await signIn(user)

    expect(await screen.findByRole('button', { name: /Enviar outro código em \d+ s/ })).toBeDisabled()
  })

  it('nada da conta vai para a URL nem para o armazenamento do navegador', async () => {
    const { user, router } = open('/entrar')
    await signIn(user)
    await heading('Confirme que é você')

    expect(router.state.location.search).toBe('')
    expect(JSON.stringify(router.state.location.state)).not.toContain(PASSWORD)
    expect(localStorage).toHaveLength(0)
    expect(sessionStorage).toHaveLength(0)
  })
})

describe('cadastro', () => {
  it('leva à confirmação do e-mail com o texto neutro da API', async () => {
    const { api, user } = open('/cadastro')
    await user.type(await screen.findByLabelText('Nome'), 'Caio')
    await user.type(screen.getByLabelText('E-mail'), 'caio@example.com')
    await user.type(screen.getByLabelText('Senha'), PASSWORD)
    await user.click(button('Criar conta'))

    expect(await heading('Confirmar e-mail')).toBeVisible()
    expect(screen.getByText(/^Se os dados forem válidos/)).toBeVisible()
    expect(screen.getByLabelText('E-mail')).toHaveValue('caio@example.com')
    expect(api.bodiesOf('POST', '/auth/register')).toEqual([
      { name: 'Caio', email: 'caio@example.com', password: PASSWORD },
    ])
  })

  it('mostra no campo o erro que só a API conhece, como senha vazada', async () => {
    const { api, user } = open('/cadastro')
    const leaked = 'Esta senha apareceu em vazamentos. Escolha outra.'
    api.respondOnce(
      'POST',
      '/auth/register',
      problem(400, 'Dados inválidos.', undefined, { errors: { password: [leaked] } }),
    )
    await user.type(await screen.findByLabelText('Nome'), 'Caio')
    await user.type(screen.getByLabelText('E-mail'), 'caio@example.com')
    await user.type(screen.getByLabelText('Senha'), PASSWORD)
    await user.click(button('Criar conta'))

    await waitFor(() => expect(screen.getByLabelText('Senha')).toHaveAccessibleDescription(new RegExp(leaked)))
  })
})

describe('recuperação de senha', () => {
  it('não revela se o e-mail tem conta e redefine com o token recebido', async () => {
    const { api, user } = open('/recuperar-senha')
    await user.type(await screen.findByLabelText('E-mail'), 'ninguem@example.com')
    await user.click(button('Enviar instruções'))

    expect(await heading('Redefinir senha')).toBeVisible()
    expect(screen.getByText(/^Se houver uma conta com este e-mail/)).toBeVisible()

    await user.type(screen.getByLabelText('Token recebido por e-mail'), 'errado')
    await user.type(screen.getByLabelText('Senha nova'), PASSWORD)
    await user.click(button('Redefinir senha'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Token inválido ou expirado.')

    await user.clear(screen.getByLabelText('Token recebido por e-mail'))
    await user.type(screen.getByLabelText('Token recebido por e-mail'), RESET_TOKEN)
    await user.click(button('Redefinir senha'))

    expect(await screen.findByText('Senha redefinida. Entre com a senha nova.')).toBeVisible()
    expect(api.state.session).toBeNull()
  })
})

describe('troca de senha', () => {
  it('mostra a senha atual errada no campo dela e limpa tudo depois do sucesso', async () => {
    startFakeApi()
    const user = userEvent.setup()
    renderApp('/conta/senha')

    await user.type(await screen.findByLabelText('Senha atual'), 'errada')
    await user.type(screen.getByLabelText('Senha nova'), 'Outra.Senha-Boa7')
    await user.click(button('Alterar senha'))
    await waitFor(() =>
      expect(screen.getByLabelText('Senha atual')).toHaveAccessibleDescription(/Senha atual incorreta/),
    )

    await user.clear(screen.getByLabelText('Senha atual'))
    await user.type(screen.getByLabelText('Senha atual'), PASSWORD)
    await user.click(button('Alterar senha'))

    expect(await screen.findByText('Senha alterada')).toBeVisible()
    expect(screen.getByLabelText('Senha atual')).toHaveValue('')
    expect(screen.getByLabelText('Senha nova')).toHaveValue('')
  })
})
