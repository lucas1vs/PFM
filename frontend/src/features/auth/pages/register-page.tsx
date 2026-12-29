import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Link, useNavigate } from 'react-router'

import { FormError } from '@/components/form/form-error'
import { PasswordField, TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { Button } from '@/components/ui/button'

import { register } from '../auth-api'
import type { AuthState } from '../auth-navigation'
import { PASSWORD_HINT, registerSchema } from '../auth-schemas'

export function RegisterPage() {
  const navigate = useNavigate()
  const form = useForm({
    resolver: zodResolver(registerSchema),
    defaultValues: { name: '', email: '', password: '' },
  })

  const onSubmit = useFormAction(form, async (values) => {
    // A resposta é a mesma para um e-mail já cadastrado, de propósito: a tela mostra o texto da API e segue igual.
    const { message } = await register(values)
    await navigate('/confirmar-email', { state: { email: values.email, notice: message } satisfies AuthState })
  })

  return (
    <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
      <FormError control={form.control} />
      <TextField control={form.control} name="name" label="Nome" autoComplete="name" required />
      <TextField control={form.control} name="email" label="E-mail" type="email" autoComplete="username" required />
      <PasswordField
        control={form.control}
        name="password"
        label="Senha"
        hint={PASSWORD_HINT}
        autoComplete="new-password"
      />
      <Button type="submit" loading={form.formState.isSubmitting}>
        Criar conta
      </Button>
      <p className="text-center text-sm text-foreground-secondary">
        Já tem conta?{' '}
        <Link to="/entrar" className="text-primary-hover underline">
          Entrar
        </Link>
      </p>
    </form>
  )
}
