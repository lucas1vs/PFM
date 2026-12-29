import { z } from 'zod'

/** As mesmas regras e mensagens do `AuthValidators` da API, para o erro aparecer antes do envio. A API confere de novo. */
const email = z
  .string()
  .trim()
  .min(1, 'E-mail é obrigatório.')
  .max(256, 'E-mail deve ter no máximo 256 caracteres.')
  .regex(/^[^@\s]+@[^@\s]+$/, 'E-mail inválido.')

const newPassword = z.string().superRefine((password, context) => {
  const problem = passwordProblem(password)
  if (problem) context.addIssue({ code: 'custom', message: problem })
})

/** O usuário pode colar " 123 456 ". */
const code = z
  .string()
  .transform((value) => value.replace(/\s/g, ''))
  .pipe(z.string().regex(/^\d{6}$/, 'Informe o código de 6 dígitos enviado por e-mail.'))

export const PASSWORD_HINT = 'De 8 a 128 caracteres, com letra maiúscula, minúscula, número e caractere especial.'

/** O primeiro requisito não atendido, na ordem da API. */
function passwordProblem(password: string) {
  if (password === '') return 'Senha é obrigatória.'
  if (password.length < 8 || password.length > 128) return 'Senha deve ter entre 8 e 128 caracteres.'
  if (!/\p{Lu}/u.test(password)) return 'Senha deve ter ao menos uma letra maiúscula.'
  if (!/\p{Ll}/u.test(password)) return 'Senha deve ter ao menos uma letra minúscula.'
  if (!/\p{Nd}/u.test(password)) return 'Senha deve ter ao menos um número.'
  if (!/[^\p{L}\p{Nd}]/u.test(password)) return 'Senha deve ter ao menos um caractere especial.'
  return null
}

/** No login não se antecipa nenhuma regra de senha: só o preenchimento. */
export const loginSchema = z.object({
  email: z.string().trim().min(1, 'E-mail é obrigatório.').max(256, 'E-mail inválido.'),
  password: z.string().min(1, 'Senha é obrigatória.').max(128, 'Senha inválida.'),
})

export const loginCodeSchema = z.object({ code, rememberDevice: z.boolean() })

export const registerSchema = z.object({
  name: z
    .string()
    .trim()
    .min(1, 'Nome é obrigatório.')
    .min(2, 'Nome deve ter entre 2 e 100 caracteres.')
    .max(100, 'Nome deve ter entre 2 e 100 caracteres.'),
  email,
  password: newPassword,
})

export const confirmEmailSchema = z.object({ email, code })

export const emailSchema = z.object({ email })

export const resetPasswordSchema = z.object({
  email,
  token: z.string().trim().min(1, 'Informe o token enviado por e-mail.').max(1000, 'Token inválido.'),
  newPassword,
})

export const changePasswordSchema = z
  .object({
    currentPassword: z.string().min(1, 'Senha atual é obrigatória.').max(128, 'Senha inválida.'),
    newPassword,
  })
  .refine((values) => values.newPassword !== values.currentPassword, {
    path: ['newPassword'],
    error: 'A senha nova precisa ser diferente da atual.',
  })
