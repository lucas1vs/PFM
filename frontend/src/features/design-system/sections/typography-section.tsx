import { Card } from '@/components/ui/card'
import { cn } from '@/lib/utils'

import { DemoSection } from '../demo-section'

const scale = [
  { className: 'text-2xl font-bold tabular-nums', spec: '32px · Bold · text-2xl', sample: 'R$ 12.480,90' },
  { className: 'text-xl font-semibold', spec: '28px · Semibold · text-xl', sample: 'Visão de dezembro' },
  { className: 'text-lg font-semibold', spec: '20px · Semibold · text-lg', sample: 'Próximos vencimentos' },
  { className: 'text-base', spec: '16px · Regular · text-base', sample: 'Sua fatura fecha em três dias.' },
  { className: 'text-sm font-medium', spec: '14px · Medium · text-sm', sample: 'Conta de origem' },
  {
    className: 'text-xs text-foreground-secondary',
    spec: '12px · Regular · text-xs',
    sample: 'Atualizado hoje às 14:32',
  },
]

export function TypographySection() {
  return (
    <DemoSection
      title="Tipografia"
      description="Inter, hospedada no próprio projeto. Valores em dinheiro usam algarismos de largura fixa (tabular-nums)."
    >
      <Card>
        <dl className="flex flex-col divide-y">
          {scale.map(({ className, spec, sample }) => (
            <div
              key={spec}
              className="flex flex-col gap-1 py-4 first:pt-0 last:pb-0 sm:flex-row sm:items-baseline sm:gap-6"
            >
              <dt className="w-52 shrink-0 text-xs text-foreground-secondary">{spec}</dt>
              <dd className={cn(className)}>{sample}</dd>
            </div>
          ))}
        </dl>
      </Card>
    </DemoSection>
  )
}
