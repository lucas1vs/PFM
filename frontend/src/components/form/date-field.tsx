import { useController, type Control, type FieldPath, type FieldValues } from 'react-hook-form'

import { DateInput } from '@/components/ui/date-input'
import { Field } from '@/components/ui/field'

interface DateFieldProps<TInput extends FieldValues, TOutput> {
  control: Control<TInput, unknown, TOutput>
  name: FieldPath<TInput>
  label: string
  required?: boolean
  hideOptional?: boolean
  min?: string
  max?: string
}

/** Campo de data ligado ao React Hook Form. O valor é "AAAA-MM-DD", ou o texto digitado se não for uma data. */
export function DateField<TInput extends FieldValues, TOutput>({
  control,
  name,
  label,
  required,
  hideOptional,
  min,
  max,
}: DateFieldProps<TInput, TOutput>) {
  const { field, fieldState } = useController({ control, name })

  return (
    <Field label={label} required={required} hideOptional={hideOptional} error={fieldState.error?.message}>
      {(aria) => <DateInput {...aria} {...field} min={min} max={max} />}
    </Field>
  )
}
