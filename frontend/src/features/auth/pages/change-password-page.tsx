import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { toast } from 'sonner'

import { FormError } from '@/components/form/form-error'
import { PasswordField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { Button } from '@/components/ui/button'
import { Card, CardDescription } from '@/components/ui/card'

import { changePassword } from '../auth-api'
import { changePasswordSchema, PASSWORD_HINT } from '../auth-schemas'
import { useCurrentUser } from '../session'

export function ChangePasswordPage() {
  const user = useCurrentUser()
  const form = useForm({
    resolver: zodResolver(changePasswordSchema),
    defaultValues: { currentPassword: '', newPassword: '' },
  })

  const onSubmit = useFormAction(form, async (values) => {
    await changePassword(values)
    form.reset()
    toast.success('Senha alterada', { description: 'Você continua conectado só neste navegador.' })
  })

  return (
    <Card className="max-w-lg">
      <CardDescription>
        As sessões em outros dispositivos são encerradas, e todos os dispositivos confiáveis voltam a pedir o código,
        inclusive este.
      </CardDescription>
      <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
        <FormError control={form.control} />
        {/* Diz ao gerenciador de senhas de qual conta é a senha. */}
        <input type="text" autoComplete="username" value={user?.email ?? ''} readOnly hidden />
        <PasswordField
          control={form.control}
          name="currentPassword"
          label="Senha atual"
          autoComplete="current-password"
        />
        <PasswordField
          control={form.control}
          name="newPassword"
          label="Senha nova"
          hint={PASSWORD_HINT}
          autoComplete="new-password"
        />
        <Button type="submit" className="self-start" loading={form.formState.isSubmitting}>
          Alterar senha
        </Button>
      </form>
    </Card>
  )
}
