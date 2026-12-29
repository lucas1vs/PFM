import { LayoutDashboard } from 'lucide-react'

import { EmptyState } from '@/components/ui/empty-state'

/** Página inicial provisória: dá lugar ao dashboard numa próxima entrega. */
export function HomePage() {
  return (
    <EmptyState
      icon={LayoutDashboard}
      title="Seu painel financeiro vai aparecer aqui"
      description="Contas, lançamentos, cartões e planejamento chegam nas próximas etapas."
    />
  )
}
