import { useFormState, type Control, type FieldValues } from 'react-hook-form'

import { Alert } from '@/components/ui/alert'

interface FormErrorProps<TInput extends FieldValues, TOutput> {
  control: Control<TInput, unknown, TOutput>
}

/** Erro que não é de um campo específico (regra de negócio, conexão, limite de tentativas). */
export function FormError<TInput extends FieldValues, TOutput>({ control }: FormErrorProps<TInput, TOutput>) {
  const { errors } = useFormState({ control })
  return errors.root?.message ? <Alert variant="error" title={errors.root.message} /> : null
}
