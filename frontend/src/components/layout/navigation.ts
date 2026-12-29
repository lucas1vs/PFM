import {
  ArrowLeftRight,
  CalendarClock,
  ChartColumn,
  CreditCard,
  House,
  Palette,
  PiggyBank,
  Tags,
  Wallet,
  type LucideIcon,
} from 'lucide-react'

export interface NavigationItem {
  label: string
  icon: LucideIcon
  /** Sem `to`, o módulo ainda não tem página e aparece como "Em breve". */
  to?: string
}

export interface NavigationGroup {
  label: string
  items: NavigationItem[]
}

/** Menu do PFM. Ao criar a página de um módulo, basta preencher o `to` dele. */
export const navigation: NavigationGroup[] = [
  {
    label: 'Dia a dia',
    items: [
      { label: 'Visão geral', icon: House, to: '/' },
      { label: 'Fontes financeiras', icon: Wallet, to: '/fontes' },
      { label: 'Movimentações', icon: ArrowLeftRight, to: '/movimentacoes' },
      { label: 'Categorias', icon: Tags, to: '/categorias' },
    ],
  },
  {
    label: 'Próximos módulos',
    items: [
      { label: 'Cartões', icon: CreditCard },
      { label: 'Planejamento', icon: CalendarClock },
      { label: 'Caixinhas', icon: PiggyBank },
      { label: 'Relatórios', icon: ChartColumn },
    ],
  },
]

export const designSystemGroup: NavigationGroup = {
  label: 'Desenvolvimento',
  items: [{ label: 'Design System', icon: Palette, to: '/design-system' }],
}
