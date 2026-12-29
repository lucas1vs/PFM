import { TriangleAlert } from 'lucide-react'

import { Button } from '@/components/ui/button'
import { EmptyState } from '@/components/ui/empty-state'

/** Erro inesperado ao abrir ou desenhar uma página. Os detalhes técnicos ficam só no console. */
export function RouteErrorPage() {
  return (
    <div role="alert" className="mx-auto w-full max-w-content p-4">
      <EmptyState
        icon={TriangleAlert}
        title="Não foi possível abrir esta página"
        description="Recarregue para tentar de novo. Se continuar, volte mais tarde."
        action={<Button onClick={() => window.location.reload()}>Recarregar</Button>}
      />
    </div>
  )
}
