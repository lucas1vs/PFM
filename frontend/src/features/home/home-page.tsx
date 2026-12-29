import { ArrowLeftRight, ChevronRight, Tags, Wallet, type LucideIcon } from 'lucide-react'
import { Link } from 'react-router'

import { useCurrentUser } from '@/features/auth/session'

const shortcuts: { to: string; icon: LucideIcon; title: string; description: string }[] = [
  {
    to: '/fontes',
    icon: Wallet,
    title: 'Fontes financeiras',
    description: 'Contas, carteira e benefícios, com o saldo de cada um.',
  },
  {
    to: '/movimentacoes',
    icon: ArrowLeftRight,
    title: 'Movimentações',
    description: 'Receitas, despesas e transferências entre as suas fontes.',
  },
  {
    to: '/categorias',
    icon: Tags,
    title: 'Categorias',
    description: 'Como as receitas e as despesas são organizadas.',
  },
]

/** Início provisório: só atalhos para o que já funciona. Os indicadores chegam com o dashboard. */
export function HomePage() {
  const user = useCurrentUser()

  return (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col gap-1">
        <h2 className="text-xl font-semibold wrap-anywhere">Olá, {user?.name}</h2>
        <p className="text-foreground-secondary">Por onde você quer começar?</p>
      </div>
      <ul className="grid gap-4 lg:grid-cols-3">
        {shortcuts.map(({ to, icon: Icon, title, description }) => (
          <li key={to}>
            <Link
              to={to}
              className="flex h-full items-center gap-4 rounded-lg border bg-surface p-5 transition-colors hover:bg-surface-hover"
            >
              <span className="flex size-10 shrink-0 items-center justify-center rounded-full bg-surface-elevated text-primary-hover">
                <Icon className="size-5" aria-hidden />
              </span>
              <span className="flex flex-1 flex-col gap-1">
                <span className="font-semibold">{title}</span>
                <span className="text-sm text-foreground-secondary">{description}</span>
              </span>
              <ChevronRight className="size-5 shrink-0 text-foreground-secondary" aria-hidden />
            </Link>
          </li>
        ))}
      </ul>
    </div>
  )
}
