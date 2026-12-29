import { Inbox, Plus } from 'lucide-react'

import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { EmptyState } from '@/components/ui/empty-state'
import { Skeleton } from '@/components/ui/skeleton'
import { Spinner } from '@/components/ui/spinner'

import { DemoSection } from '../demo-section'

export function StatesSection() {
  return (
    <DemoSection
      title="Carregamento e vazio"
      description="Esqueleto quando o formato do conteúdo é conhecido; indicador giratório para o resto."
    >
      <div className="grid gap-4 lg:grid-cols-2">
        <Card>
          <div role="status" className="flex flex-col gap-4">
            <span className="sr-only">Carregando lançamentos</span>
            {[0, 1, 2].map((row) => (
              <div key={row} className="flex items-center gap-4">
                <Skeleton className="size-10 rounded-full" />
                <div className="flex flex-1 flex-col gap-2">
                  <Skeleton className="h-4 w-2/3" />
                  <Skeleton className="h-3 w-1/3" />
                </div>
                <Skeleton className="h-4 w-20" />
              </div>
            ))}
          </div>
          <Spinner label="Carregando saldo" className="mx-auto" />
        </Card>
        <EmptyState
          icon={Inbox}
          title="Nenhum lançamento em dezembro"
          description="Registre uma receita ou despesa para acompanhar o mês."
          action={
            <Button>
              <Plus aria-hidden />
              Novo lançamento
            </Button>
          }
        />
      </div>
    </DemoSection>
  )
}
