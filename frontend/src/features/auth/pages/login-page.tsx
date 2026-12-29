import { zodResolver } from '@hookform/resolvers/zod'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { Link, useNavigate } from 'react-router'

import { FormError } from '@/components/form/form-error'
import { PasswordField, TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { ApiError } from '@/services/api'

import { login } from '../auth-api'
import { useAuthState, type AuthState } from '../auth-navigation'
import { loginSchema } from '../auth-schemas'
import { sessionQuery, startSession } from '../session'

export function LoginPage() {
  const client = useQueryClient()
  const navigate = useNavigate()
  const { from, email, notice } = useAuthState()
  const { data: session } = useQuery(sessionQuery)
  const form = useForm({ resolver: zodResolver(loginSchema), defaultValues: { email: email ?? '', password: '' } })

  const onSubmit = useFormAction(form, async (values) => {
    try {
      const code = await login(values)
      if (code) {
        await navigate('/entrar/codigo', {
          state: { from, notice: code.message, pendingLogin: true } satisfies AuthState,
        })
      } else {
        // Dispositivo confiável: já entrou. Quem leva para a página certa é o <GuestOnly>.
        await startSession(client)
      }
    } catch (error) {
      // 403 só acontece com a senha certa: falta confirmar o e-mail, e a API acabou de enviar um código.
      if (!(error instanceof ApiError) || error.status !== 403) throw error
      await navigate('/confirmar-email', {
        state: { from, email: values.email, notice: error.message } satisfies AuthState,
      })
    }
  })

  return (
    <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
      {notice ? (
        <Alert variant="success" title={notice} />
      ) : (
        session?.endedBy === 'expiration' && (
          <Alert variant="info" title="Sua sessão terminou">
            Entre novamente para continuar.
          </Alert>
        )
      )}
      <FormError control={form.control} />
      <TextField control={form.control} name="email" label="E-mail" type="email" autoComplete="username" required />
      <PasswordField control={form.control} name="password" label="Senha" autoComplete="current-password" />
      <Link to="/recuperar-senha" className="self-start text-sm text-primary-hover hover:underline">
        Esqueci minha senha
      </Link>
      <Button type="submit" loading={form.formState.isSubmitting}>
        Entrar
      </Button>
      <p className="text-center text-sm text-foreground-secondary">
        Ainda não tem conta?{' '}
        <Link to="/cadastro" className="text-primary-hover underline">
          Criar conta
        </Link>
      </p>
    </form>
  )
}
