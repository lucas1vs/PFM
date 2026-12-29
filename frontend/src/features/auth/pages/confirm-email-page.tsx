import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Link, useNavigate } from 'react-router'

import { FormError } from '@/components/form/form-error'
import { TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'

import { confirmEmail, resendConfirmation } from '../auth-api'
import { useAuthState, type AuthState } from '../auth-navigation'
import { confirmEmailSchema, emailSchema } from '../auth-schemas'
import { ResendButton } from '../resend-button'

export function ConfirmEmailPage() {
  const navigate = useNavigate()
  const { from, email, notice } = useAuthState()
  const form = useForm({
    resolver: zodResolver(confirmEmailSchema),
    defaultValues: { email: email ?? '', code: '' },
  })

  const onSubmit = useFormAction(form, async (values) => {
    await confirmEmail(values)
    await navigate('/entrar', {
      state: { from, email: values.email, notice: 'E-mail confirmado. Agora é só entrar.' } satisfies AuthState,
    })
  })

  async function resend() {
    const { success, data } = emailSchema.safeParse({ email: form.getValues('email') })
    if (!success) {
      await form.trigger('email', { shouldFocus: true })
      return null
    }
    return resendConfirmation(data.email)
  }

  return (
    <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
      {notice && <Alert variant="info" title={notice} />}
      <FormError control={form.control} />
      <TextField control={form.control} name="email" label="E-mail" type="email" autoComplete="username" required />
      <TextField
        control={form.control}
        name="code"
        label="Código de 6 dígitos"
        hint="Vale por poucos minutos. Veja também a caixa de spam."
        inputMode="numeric"
        autoComplete="one-time-code"
        required
      />
      <Button type="submit" loading={form.formState.isSubmitting}>
        Confirmar e-mail
      </Button>
      <ResendButton send={resend} alreadySent={notice !== undefined} />
      <Link to="/entrar" className="text-center text-sm text-primary-hover hover:underline">
        Voltar para o login
      </Link>
    </form>
  )
}
