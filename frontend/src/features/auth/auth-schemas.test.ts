import { expect, it } from 'vitest'
import type { z } from 'zod'

import { changePasswordSchema, loginCodeSchema, loginSchema, registerSchema } from './auth-schemas'

function problemsOf(schema: z.ZodType, value: unknown) {
  const { error } = schema.safeParse(value)
  return error?.issues.map(({ path, message }) => [path.join('.'), message]) ?? []
}

const account = { name: 'Ana', email: 'ana@example.com', password: 'Uma.Senha-Forte9' }

it('aceita um cadastro válido, sem espaços em volta do e-mail', () => {
  expect(registerSchema.parse({ ...account, email: ' ana@example.com ' })).toEqual(account)
})

// As mesmas regras e mensagens do AuthValidators da API.
it.each([
  [{ name: ' ' }, 'name', 'Nome é obrigatório.'],
  [{ name: 'A' }, 'name', 'Nome deve ter entre 2 e 100 caracteres.'],
  [{ email: '' }, 'email', 'E-mail é obrigatório.'],
  [{ email: 'ana' }, 'email', 'E-mail inválido.'],
  [{ password: '' }, 'password', 'Senha é obrigatória.'],
  [{ password: 'Ab1!' }, 'password', 'Senha deve ter entre 8 e 128 caracteres.'],
  [{ password: 'senha.fraca1' }, 'password', 'Senha deve ter ao menos uma letra maiúscula.'],
  [{ password: 'SENHA.FRACA1' }, 'password', 'Senha deve ter ao menos uma letra minúscula.'],
  [{ password: 'Senha.Fraca' }, 'password', 'Senha deve ter ao menos um número.'],
  [{ password: 'SenhaFraca1' }, 'password', 'Senha deve ter ao menos um caractere especial.'],
])('cadastro com %o', (change, field, message) => {
  expect(problemsOf(registerSchema, { ...account, ...change })[0]).toEqual([field, message])
})

it('o login não antecipa regra de senha: uma senha antiga e curta segue para a API', () => {
  expect(problemsOf(loginSchema, { email: 'ana@example.com', password: 'abc' })).toEqual([])
})

it('o código colado com espaços é aceito, e só com 6 dígitos', () => {
  expect(loginCodeSchema.parse({ code: ' 123 456 ', rememberDevice: false }).code).toBe('123456')
  expect(problemsOf(loginCodeSchema, { code: '12345a', rememberDevice: false })).toHaveLength(1)
})

it('a senha nova precisa ser diferente da atual', () => {
  const password = account.password
  expect(problemsOf(changePasswordSchema, { currentPassword: password, newPassword: password })).toEqual([
    ['newPassword', 'A senha nova precisa ser diferente da atual.'],
  ])
})
