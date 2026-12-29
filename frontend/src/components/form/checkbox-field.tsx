import { useId } from 'react'
import { useController, type Control, type FieldPath, type FieldValues } from 'react-hook-form'

import { Checkbox } from '@/components/ui/checkbox'
import { Label } from '@/components/ui/label'

interface CheckboxFieldProps<TInput extends FieldValues, TOutput> {
  control: Control<TInput, unknown, TOutput>
  name: FieldPath<TInput>
  label: string
  hint?: string
}

export function CheckboxField<TInput extends FieldValues, TOutput>({
  control,
  name,
  label,
  hint,
}: CheckboxFieldProps<TInput, TOutput>) {
  const {
    field: { ref, value, onChange, onBlur },
    fieldState,
  } = useController({ control, name })
  const id = useId()
  const hintId = `${id}-hint`
  const errorId = `${id}-error`
  const error = fieldState.error?.message

  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-start gap-3">
        <Checkbox
          id={id}
          ref={ref}
          checked={value === true}
          onCheckedChange={(checked) => onChange(checked === true)}
          onBlur={onBlur}
          aria-describedby={[hint && hintId, error && errorId].filter(Boolean).join(' ') || undefined}
          aria-invalid={error ? true : undefined}
        />
        <div className="flex flex-col gap-1">
          <Label htmlFor={id}>{label}</Label>
          {hint && (
            <p id={hintId} className="text-sm text-foreground-secondary">
              {hint}
            </p>
          )}
        </div>
      </div>
      {error && (
        <p id={errorId} role="alert" className="text-sm text-error">
          {error}
        </p>
      )}
    </div>
  )
}
