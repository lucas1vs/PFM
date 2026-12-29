import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Link, useNavigate } from 'react-router'

import { FormError } from '@/components/form/form-error'
import { TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { Button } from '@/components/ui/button'

import { forgotPassword } from '../auth-api'
import { useAuthState, type AuthState } from '../auth-navigation'
import { emailSchema } from '../auth-schemas'

export function ForgotPasswordPage() {
  const navigate = useNavigate()
  const { email } = useAuthState()
  const form = useForm({ resolver: zodResolver(emailSchema), defaultValues: { email: email ?? '' } })

  const onSubmit = useFormAction(form, async (values) => {
    // Mesma resposta com ou sem conta: a tela seguinte abre do mesmo jeito nos dois casos.
    const { message } = await forgotPassword(values.email)
    await navigate('/redefinir-senha', { state: { email: values.email, notice: message } satisfies AuthState })
  })

  return (
    <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
      <FormError control={form.control} />
      <TextField control={form.control} name="email" label="E-mail" type="email" autoComplete="username" required />
      <Button type="submit" loading={form.formState.isSubmitting}>
        Enviar instruções
      </Button>
      <div className="flex flex-col items-center gap-3 text-sm">
        <Link to="/redefinir-senha" className="text-primary-hover hover:underline">
          Já tenho o token do e-mail
        </Link>
        <Link to="/entrar" className="text-primary-hover hover:underline">
          Voltar para o login
        </Link>
      </div>
    </form>
  )
}
