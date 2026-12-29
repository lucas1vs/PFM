import { ArrowDownLeft, ArrowLeftRight, ArrowUpRight, CreditCard, Scale, Undo2, type LucideIcon } from 'lucide-react'

import type { Transaction, TransactionStatus, TransactionType } from './transactions-api'

/** Como cada tipo aparece. Transferência não tem sinal: o dinheiro só muda de lugar, não é receita nem despesa. */
export const typeInfo: Record<TransactionType, { label: string; icon: LucideIcon; sign: '+' | '−' | '' }> = {
  Income: { label: 'Receita', icon: ArrowDownLeft, sign: '+' },
  Expense: { label: 'Despesa', icon: ArrowUpRight, sign: '−' },
  Transfer: { label: 'Transferência', icon: ArrowLeftRight, sign: '' },
  Adjustment: { label: 'Ajuste de saldo', icon: Scale, sign: '+' },
  CardPayment: { label: 'Pagamento de fatura', icon: CreditCard, sign: '−' },
}

export const statusLabels: Record<TransactionStatus, string> = {
  Pending: 'Pendente',
  Confirmed: 'Confirmada',
  Canceled: 'Cancelada',
}

interface Situation {
  label: string
  variant: 'neutral' | 'success' | 'warning' | 'info'
  explanation: string
}

/** "Estornada" não é um status da API: é a confirmada que já tem um estorno (`reversedAt`). */
export function situationOf({ status, reversedAt, reversalOfId }: Transaction): Situation {
  if (status === 'Pending') {
    return { label: 'Pendente', variant: 'warning', explanation: 'Ainda não aconteceu e não entrou no saldo.' }
  }
  if (status === 'Canceled') {
    return {
      label: 'Cancelada',
      variant: 'neutral',
      explanation: 'Foi cancelada antes de ser confirmada e nunca entrou no saldo.',
    }
  }
  if (reversedAt !== null) {
    return {
      label: 'Estornada',
      variant: 'info',
      explanation: 'Foi desfeita por um estorno, que aparece na lista como outra movimentação.',
    }
  }
  return {
    label: 'Confirmada',
    variant: 'success',
    explanation: reversalOfId === null ? 'Já entrou no saldo.' : 'Este estorno já entrou no saldo.',
  }
}

export function typeLabelOf({ type, reversalOfId }: Transaction) {
  const { label } = typeInfo[type]
  return reversalOfId === null ? label : `Estorno de ${label.toLowerCase()}`
}

type Tone = 'income' | 'expense' | 'neutral' | 'inactive'

/** Sinal, ícone e cor do valor. O número é sempre o da API; aqui só se decide como mostrá-lo. */
export function amountViewOf(transaction: Transaction): { icon: LucideIcon; sign: string; tone: Tone } {
  const { type, amount, status, reversalOfId, reversedAt } = transaction
  const isReversal = reversalOfId !== null
  const { icon, sign } = typeInfo[type]

  // Só o ajuste pode vir negativo; e o estorno tem o efeito contrário ao do original.
  const isNegative = ((sign === '−') !== amount < 0) !== isReversal
  const isSettled = status === 'Confirmed' && reversedAt === null

  return {
    icon: isReversal ? Undo2 : icon,
    sign: sign === '' ? '' : isNegative ? '−' : '+',
    tone: !isSettled
      ? 'inactive'
      : isReversal
        ? 'neutral'
        : type === 'Income'
          ? 'income'
          : type === 'Expense'
            ? 'expense'
            : 'neutral',
  }
}

export type EditableFields = 'all' | 'classification' | 'description' | 'none'

/** O que a API deixa mudar em cada situação (`TransactionService.PrepareUpdateAsync`). */
export function editableFieldsOf({ type, status, reversalOfId, reversedAt }: Transaction): EditableFields {
  if (status === 'Canceled') return 'none'
  const isEntry = type === 'Income' || type === 'Expense'
  if (status === 'Pending') return isEntry || type === 'Transfer' ? 'all' : 'description'
  return isEntry && reversalOfId === null && reversedAt === null ? 'classification' : 'description'
}

/** Só uma confirmada, que não seja estorno nem já tenha sido estornada. */
export function canReverse({ status, reversalOfId, reversedAt }: Transaction) {
  return status === 'Confirmed' && reversalOfId === null && reversedAt === null
}
