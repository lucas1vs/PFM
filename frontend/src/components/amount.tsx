import { ArrowDownLeft, ArrowUpRight } from 'lucide-react'

import { formatCurrency } from '@/lib/format'
import { cn } from '@/lib/utils'

const kinds = {
  income: { icon: ArrowDownLeft, sign: '+', label: 'Receita', color: 'text-income' },
  expense: { icon: ArrowUpRight, sign: '−', label: 'Despesa', color: 'text-expense' },
}

interface AmountProps {
  /** Valor positivo, como a API envia: o sinal vem do `kind`. */
  value: number
  kind: keyof typeof kinds
  className?: string
}

/** Receita ou despesa com sinal e ícone: verde e vermelho sozinhos não são distinguíveis por quem é daltônico. */
export function Amount({ value, kind, className }: AmountProps) {
  const { icon: Icon, sign, label, color } = kinds[kind]

  return (
    <span className={cn('inline-flex items-center gap-1 font-medium whitespace-nowrap tabular-nums', color, className)}>
      <Icon className="size-4 shrink-0" aria-hidden />
      <span className="sr-only">{label}: </span>
      {sign} {formatCurrency(value)}
    </span>
  )
}
