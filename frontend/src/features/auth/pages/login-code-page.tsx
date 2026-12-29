import { zodResolver } from '@hookform/resolvers/zod'
import { useQueryClient } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { Link, Navigate } from 'react-router'

import { CheckboxField } from '@/components/form/checkbox-field'
import { FormError } from '@/components/form/form-error'
import { TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'

import { resendLoginCode, verifyLogin } from '../auth-api'
import { useAuthState } from '../auth-navigation'
import { loginCodeSchema } from '../auth-schemas'
import { ResendButton } from '../resend-button'
import { startSession } from '../session'

/** Segunda etapa do login. A sessão só existe depois que a API aceita o código. */
export function LoginCodePage() {
  const client = useQueryClient()
  const { from, notice, pendingLogin } = useAuthState()
  const form = useForm({
    resolver: zodResolver(loginCodeSchema),
    defaultValues: { code: '', rememberDevice: false },
  })

  const onSubmit = useFormAction(form, async (values) => {
    await verifyLogin(values)
    await startSession(client)
  })

  if (!pendingLogin) return <Navigate to="/entrar" replace state={{ from }} />

  return (
    <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
      {notice && <Alert variant="info" title={notice} />}
      <FormError control={form.control} />
      <TextField
        control={form.control}
        name="code"
        label="Código de 6 dígitos"
        hint="Vale por poucos minutos. Veja também a caixa de spam."
        inputMode="numeric"
        autoComplete="one-time-code"
        required
      />
      <CheckboxField
        control={form.control}
        name="rememberDevice"
        label="Confiar neste dispositivo"
        hint="Não pede o código por 30 dias. Não marque em computador compartilhado."
      />
      <Button type="submit" loading={form.formState.isSubmitting}>
        Confirmar e entrar
      </Button>
      <ResendButton send={resendLoginCode} alreadySent />
      <Link to="/entrar" state={{ from }} className="text-center text-sm text-primary-hover hover:underline">
        Voltar e usar outro e-mail
      </Link>
    </form>
  )
}
