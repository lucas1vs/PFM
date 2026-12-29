import { TriangleAlert } from 'lucide-react'

import { Button } from '@/components/ui/button'
import { EmptyState } from '@/components/ui/empty-state'
import { errorMessage } from '@/services/api'

interface LoadErrorProps {
  title: string
  error: unknown
  onRetry: () => void
}

/** Uma consulta falhou e não há nada para mostrar no lugar. */
export function LoadError({ title, error, onRetry }: LoadErrorProps) {
  return (
    <div role="alert" className="w-full">
      <EmptyState
        icon={TriangleAlert}
        title={title}
        description={errorMessage(error)}
        action={
          <Button variant="secondary" onClick={onRetry}>
            Tentar de novo
          </Button>
        }
      />
    </div>
  )
}
