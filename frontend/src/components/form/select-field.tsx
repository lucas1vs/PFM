import { useController, type Control, type FieldPath, type FieldValues } from 'react-hook-form'

import { Field } from '@/components/ui/field'
import {
  Select,
  SelectContent,
  SelectGroup,
  SelectItem,
  SelectLabel,
  SelectTrigger,
  SelectValue,
} from '@/components/ui/select'

export interface SelectOption {
  value: string
  label: string
}

export interface SelectOptionGroup {
  label: string
  options: SelectOption[]
}

interface SelectFieldProps<TInput extends FieldValues, TOutput> {
  control: Control<TInput, unknown, TOutput>
  name: FieldPath<TInput>
  label: string
  hint?: string
  required?: boolean
  hideOptional?: boolean
  disabled?: boolean
  placeholder?: string
  options?: SelectOption[]
  groups?: SelectOptionGroup[]
}

/** Lista de opções, soltas ou em grupos, ligada ao React Hook Form. */
export function SelectField<TInput extends FieldValues, TOutput>({
  control,
  name,
  label,
  hint,
  required,
  hideOptional,
  disabled,
  placeholder = 'Selecione',
  options = [],
  groups = [],
}: SelectFieldProps<TInput, TOutput>) {
  const { field, fieldState } = useController({ control, name })

  return (
    <Field label={label} hint={hint} required={required} hideOptional={hideOptional} error={fieldState.error?.message}>
      {(aria) => (
        <Select value={field.value} onValueChange={field.onChange} disabled={disabled}>
          <SelectTrigger {...aria} ref={field.ref} onBlur={field.onBlur}>
            <SelectValue placeholder={placeholder} />
          </SelectTrigger>
          <SelectContent>
            {options.map(toItem)}
            {groups
              .filter((group) => group.options.length > 0)
              .map((group) => (
                <SelectGroup key={group.label}>
                  <SelectLabel>{group.label}</SelectLabel>
                  {group.options.map(toItem)}
                </SelectGroup>
              ))}
          </SelectContent>
        </Select>
      )}
    </Field>
  )
}

const toItem = ({ value, label }: SelectOption) => (
  <SelectItem key={value} value={value}>
    {label}
  </SelectItem>
)
