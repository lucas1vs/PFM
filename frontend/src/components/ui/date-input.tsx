import { CalendarDays } from 'lucide-react'
import { useRef, type ComponentProps } from 'react'

import { fromDateInput, toDateInput } from '@/lib/date-input'
import { isDate } from '@/lib/dates'

import { Button } from './button'
import { Input } from './input'

interface DateInputProps extends Omit<ComponentProps<typeof Input>, 'type' | 'value' | 'onChange'> {
  /** "AAAA-MM-DD" ou, enquanto não é uma data, o que foi digitado. */
  value: string
  onChange: (value: string) => void
  min?: string
  max?: string
}

/**
 * Data em dd/mm/aaaa. O campo nativo mostra a data no idioma do navegador, que pode ser mm/dd: aqui ele serve só de
 * calendário, aberto pelo botão.
 */
export function DateInput({ value, onChange, min, max, disabled, ...props }: DateInputProps) {
  const calendarRef = useRef<HTMLInputElement>(null)
  const text = toDateInput(value)

  return (
    <div className="relative">
      <Input
        {...props}
        disabled={disabled}
        className="pr-12 tabular-nums"
        inputMode="numeric"
        autoComplete="off"
        placeholder="dd/mm/aaaa"
        value={text}
        onChange={(event) => onChange(fromDateInput(event.target.value, text))}
      />
      <input
        ref={calendarRef}
        type="date"
        tabIndex={-1}
        aria-hidden
        className="pointer-events-none absolute right-0 bottom-0 size-0 opacity-0"
        min={min}
        max={max}
        value={isDate(value) ? value : ''}
        onChange={(event) => onChange(event.target.value)}
      />
      <Button
        variant="ghost"
        size="icon"
        className="absolute top-0 right-0"
        aria-label="Abrir calendário"
        disabled={disabled}
        onClick={() => calendarRef.current?.showPicker()}
      >
        <CalendarDays aria-hidden />
      </Button>
    </div>
  )
}
