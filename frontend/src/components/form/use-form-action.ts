import { useMutation } from '@tanstack/react-query'
import type { FieldPath, FieldValues, UseFormReturn } from 'react-hook-form'

import { ApiError, errorMessage } from '@/services/api'

/**
 * Liga o envio do formulário a uma operação da API. O `isSubmitting` do formulário fica ligado até ela terminar, e os
 * erros voltam para os campos (ou para o topo, com `<FormError>`).
 */
export function useFormAction<TInput extends FieldValues, TOutput>(
  form: UseFormReturn<TInput, unknown, TOutput>,
  action: (values: TOutput) => Promise<unknown>,
) {
  const { mutateAsync } = useMutation({ mutationFn: action })

  return form.handleSubmit(async (values) => {
    try {
      await mutateAsync(values)
    } catch (error) {
      applyFormError(error, form)
    }
  })
}

/** Erro de um campo do formulário vai para o campo; todo o resto, para o topo. Nenhuma mensagem se perde. */
function applyFormError<TInput extends FieldValues, TOutput>(
  error: unknown,
  form: UseFormReturn<TInput, unknown, TOutput>,
) {
  const fieldErrors = error instanceof ApiError ? Object.entries(error.fieldErrors) : []
  const fields = Object.keys(form.getValues())
  const others: string[] = []

  fieldErrors.forEach(([field, messages]) => {
    const message = messages.join(' ')
    if (fields.includes(field)) form.setError(field as FieldPath<TInput>, { message }, { shouldFocus: true })
    else others.push(message)
  })

  if (fieldErrors.length === 0) others.push(errorMessage(error))
  if (others.length > 0) form.setError('root', { message: others.join(' ') })
}
