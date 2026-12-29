import { Banknote, BusFront, CircleDollarSign, Landmark, ShoppingBasket, Utensils, type LucideIcon } from 'lucide-react'

import type { SelectOptionGroup } from '@/components/form/select-field'

import type { Source, SourceType } from './sources-api'

interface SourceTypeInfo {
  label: string
  icon: LucideIcon
  group: SourceGroup
}

export type SourceGroup = 'general' | 'benefits'

/** Os tipos do domínio. VR, VA e VT são os `FinancialSourceTypes.Benefits` da API: nunca são dinheiro livre. */
export const sourceTypes: Record<SourceType, SourceTypeInfo> = {
  BankAccount: { label: 'Conta bancária', icon: Landmark, group: 'general' },
  Cash: { label: 'Carteira (dinheiro físico)', icon: Banknote, group: 'general' },
  Other: { label: 'Outra fonte', icon: CircleDollarSign, group: 'general' },
  MealVoucher: { label: 'Vale-refeição (VR)', icon: Utensils, group: 'benefits' },
  FoodVoucher: { label: 'Vale-alimentação (VA)', icon: ShoppingBasket, group: 'benefits' },
  TransportVoucher: { label: 'Vale-transporte (VT)', icon: BusFront, group: 'benefits' },
}

export const sourceGroups: Record<SourceGroup, { title: string; description: string }> = {
  general: { title: 'Dinheiro de uso geral', description: 'Contas, dinheiro físico e outras fontes livres.' },
  benefits: {
    title: 'Benefícios de uso restrito',
    description: 'VR, VA e VT só servem para o que cada um cobre. Não são dinheiro livre.',
  },
}

const groupOrder: SourceGroup[] = ['general', 'benefits']

export function groupSources(sources: Source[]) {
  return groupOrder.map((group) => ({
    group,
    sources: sources.filter((source) => sourceTypes[source.type].group === group),
  }))
}

/** Opções de um campo de fonte, com os benefícios separados do dinheiro livre. */
export function sourceOptions(sources: Source[]): SelectOptionGroup[] {
  return groupSources(sources).map(({ group, sources: options }) => ({
    label: sourceGroups[group].title,
    options: options.map(({ id, name, isArchived }) => ({
      value: id,
      label: isArchived ? `${name} (arquivada)` : name,
    })),
  }))
}
