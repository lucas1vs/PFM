import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Link, useNavigate } from 'react-router'

import { FormError } from '@/components/form/form-error'
import { PasswordField, TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'

import { resetPassword } from '../auth-api'
import { useAuthState, type AuthState } from '../auth-navigation'
import { PASSWORD_HINT, resetPasswordSchema } from '../auth-schemas'

export function ResetPasswordPage() {
  const navigate = useNavigate()
  const { email, notice } = useAuthState()
  const form = useForm({
    resolver: zodResolver(resetPasswordSchema),
    defaultValues: { email: email ?? '', token: '', newPassword: '' },
  })

  const onSubmit = useFormAction(form, async (values) => {
    await resetPassword(values)
    // A API não faz login aqui, e encerra todas as sessões que a conta tinha.
    await navigate('/entrar', {
      state: { email: values.email, notice: 'Senha redefinida. Entre com a senha nova.' } satisfies AuthState,
    })
  })

  return (
    <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
      {notice && <Alert variant="info" title={notice} />}
      <FormError control={form.control} />
      <TextField control={form.control} name="email" label="E-mail" type="email" autoComplete="username" required />
      <TextField
        control={form.control}
        name="token"
        label="Token recebido por e-mail"
        hint="Copie o token inteiro. Vale por 30 minutos e só pode ser usado uma vez."
        autoComplete="off"
        required
      />
      <PasswordField
        control={form.control}
        name="newPassword"
        label="Senha nova"
        hint={PASSWORD_HINT}
        autoComplete="new-password"
      />
      <Button type="submit" loading={form.formState.isSubmitting}>
        Redefinir senha
      </Button>
      <div className="flex flex-col items-center gap-3 text-sm">
        <Link to="/recuperar-senha" className="text-primary-hover hover:underline">
          Pedir outro token
        </Link>
        <Link to="/entrar" className="text-primary-hover hover:underline">
          Voltar para o login
        </Link>
      </div>
    </form>
  )
}
