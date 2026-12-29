import {
  ArrowLeftRight,
  ChartColumn,
  ChartPie,
  CreditCard,
  House,
  Palette,
  PiggyBank,
  Receipt,
  Repeat,
  Tags,
  TrendingUp,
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
  { label: 'Visão geral', items: [{ label: 'Início', icon: House, to: '/' }] },
  {
    label: 'Dia a dia',
    items: [
      { label: 'Contas', icon: Wallet },
      { label: 'Lançamentos', icon: ArrowLeftRight },
      { label: 'Categorias', icon: Tags },
      { label: 'Recorrências', icon: Repeat },
      { label: 'Cartões', icon: CreditCard },
      { label: 'Parcelamentos', icon: Receipt },
    ],
  },
  {
    label: 'Planejamento',
    items: [
      { label: 'Orçamento', icon: ChartPie },
      { label: 'Caixinhas', icon: PiggyBank },
      { label: 'Patrimônio', icon: TrendingUp },
      { label: 'Relatórios', icon: ChartColumn },
    ],
  },
]

export const designSystemGroup: NavigationGroup = {
  label: 'Desenvolvimento',
  items: [{ label: 'Design System', icon: Palette, to: '/design-system' }],
}
