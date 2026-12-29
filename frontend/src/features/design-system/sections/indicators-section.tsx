import { CalendarClock, CircleCheck, CircleX, Info } from 'lucide-react'

import { Amount } from '@/components/amount'
import { Badge } from '@/components/ui/badge'
import { Card } from '@/components/ui/card'

import { DemoSection } from '../demo-section'

export function IndicatorsSection() {
  return (
    <DemoSection title="Etiquetas e indicadores" description="A cor reforça a informação, mas nunca é a única pista.">
      <Card>
        <div className="flex flex-wrap items-center gap-3">
          <Badge>Arquivada</Badge>
          <Badge variant="primary">Fatura atual</Badge>
          <Badge variant="success">
            <CircleCheck aria-hidden />
            Confirmado
          </Badge>
          <Badge variant="warning">
            <CalendarClock aria-hidden />
            Previsto
          </Badge>
          <Badge variant="error">
            <CircleX aria-hidden />
            Vencida
          </Badge>
          <Badge variant="info">
            <Info aria-hidden />
            Recorrente
          </Badge>
        </div>
        <div className="flex flex-wrap items-center gap-6">
          <Amount kind="income" value={5200} />
          <Amount kind="expense" value={348.9} />
        </div>
      </Card>
    </DemoSection>
  )
}
