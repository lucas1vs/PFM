import { useId, type ReactNode } from 'react'

import { cn } from '@/lib/utils'

import { Label } from './label'

/** Atributos que ligam o controle ao rótulo, à dica e ao erro. */
export interface FieldControlProps {
  id: string
  'aria-describedby': string | undefined
  'aria-invalid': true | undefined
  'aria-required': true | undefined
}

interface FieldProps {
  label: string
  hint?: string
  error?: string
  required?: boolean
  /** Não escreve "(opcional)": num filtro, todo campo é opcional. */
  hideOptional?: boolean
  className?: string
  children: (control: FieldControlProps) => ReactNode
}

/** Campo de formulário com rótulo, dica e erro, já acessível: `<Field label="Nome">{(c) => <Input {...c} />}</Field>`. */
export function Field({ label, hint, error, required = false, hideOptional = false, className, children }: FieldProps) {
  const id = useId()
  const hintId = `${id}-hint`
  const errorId = `${id}-error`
  const describedBy = [hint && hintId, error && errorId].filter(Boolean).join(' ')

  return (
    <div className={cn('flex flex-col gap-2', className)}>
      <Label htmlFor={id}>
        {label}{' '}
        {!required && !hideOptional && <span className="font-normal text-foreground-secondary">(opcional)</span>}
      </Label>
      {children({
        id,
        'aria-describedby': describedBy || undefined,
        'aria-invalid': error ? true : undefined,
        'aria-required': required || undefined,
      })}
      {hint && (
        <p id={hintId} className="text-sm text-foreground-secondary">
          {hint}
        </p>
      )}
      {error && (
        <p id={errorId} role="alert" className="text-sm text-error">
          {error}
        </p>
      )}
    </div>
  )
}
