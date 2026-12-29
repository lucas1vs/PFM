import { Eye, EyeOff } from 'lucide-react'
import { useState, type ComponentProps } from 'react'
import { useController, type Control, type FieldPath, type FieldValues } from 'react-hook-form'

import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'

interface TextFieldProps<TInput extends FieldValues, TOutput> extends Pick<
  ComponentProps<'input'>,
  'type' | 'inputMode' | 'autoComplete' | 'placeholder' | 'maxLength' | 'min' | 'max' | 'disabled'
> {
  control: Control<TInput, unknown, TOutput>
  name: FieldPath<TInput>
  label: string
  hint?: string
  required?: boolean
  hideOptional?: boolean
}

/** Campo de texto, número ou data ligado ao React Hook Form. */
export function TextField<TInput extends FieldValues, TOutput>({
  control,
  name,
  label,
  hint,
  required,
  hideOptional,
  ...input
}: TextFieldProps<TInput, TOutput>) {
  const { field, fieldState } = useController({ control, name })

  return (
    <Field label={label} hint={hint} required={required} hideOptional={hideOptional} error={fieldState.error?.message}>
      {(aria) => <Input {...aria} {...input} {...field} />}
    </Field>
  )
}

/** Campo de senha com o botão de mostrar e ocultar. */
export function PasswordField<TInput extends FieldValues, TOutput>({
  control,
  name,
  label,
  hint,
  ...input
}: Omit<TextFieldProps<TInput, TOutput>, 'type' | 'required' | 'hideOptional'>) {
  const { field, fieldState } = useController({ control, name })
  const [visible, setVisible] = useState(false)
  const Icon = visible ? EyeOff : Eye

  return (
    <Field label={label} hint={hint} required error={fieldState.error?.message}>
      {(aria) => (
        <div className="relative">
          <Input
            {...aria}
            {...input}
            {...field}
            type={visible ? 'text' : 'password'}
            // Senha não vai para o corretor ortográfico, que em alguns navegadores envia o texto para fora.
            spellCheck={false}
            autoCapitalize="none"
            className="pr-12"
          />
          <Button
            variant="ghost"
            size="icon"
            className="absolute top-0 right-0"
            aria-label={visible ? 'Ocultar senha' : 'Mostrar senha'}
            onClick={() => setVisible(!visible)}
          >
            <Icon aria-hidden />
          </Button>
        </div>
      )}
    </Field>
  )
}
