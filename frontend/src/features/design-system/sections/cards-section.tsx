import { Amount } from '@/components/amount'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardDescription, CardFooter, CardHeader, CardTitle } from '@/components/ui/card'
import { formatCurrency } from '@/lib/format'

import { DemoSection } from '../demo-section'
import { BalanceChart } from './balance-chart'

const transactions = [
  { description: 'Salário', category: 'Receita · Salário', kind: 'income', value: 5200 },
  { description: 'Aluguel', category: 'Despesa · Moradia', kind: 'expense', value: 1450 },
  { description: 'Mercado', category: 'Despesa · Alimentação', kind: 'expense', value: 348.9 },
] as const

export function CardsSection() {
  return (
    <DemoSection
      title="Cartões"
      description="Blocos que agrupam informações, com dados fictícios. O destaque vem do tamanho do número, não de cores ou sombras."
    >
      <div className="grid gap-4 lg:grid-cols-3">
        <div className="flex flex-col gap-4">
          <Card>
            <CardHeader>
              <CardTitle>Saldo total</CardTitle>
              <CardDescription>Em 3 contas ativas</CardDescription>
            </CardHeader>
            <p className="text-2xl font-bold tabular-nums">{formatCurrency(12480.9)}</p>
            <CardFooter>
              <Button variant="secondary" size="sm">
                Ver contas
              </Button>
            </CardFooter>
          </Card>
          <Card className="flex-1">
            <CardHeader>
              <CardTitle>Fatura de janeiro</CardTitle>
              <CardDescription>Vence em 5 de janeiro</CardDescription>
            </CardHeader>
            <p className="text-xl font-semibold tabular-nums">{formatCurrency(932.4)}</p>
          </Card>
        </div>

        <Card className="lg:col-span-2">
          <CardHeader>
            <CardTitle>Evolução do saldo</CardTitle>
            <CardDescription>Últimos seis meses</CardDescription>
          </CardHeader>
          <BalanceChart />
        </Card>

        <Card className="lg:col-span-3">
          <CardHeader className="flex-row items-center justify-between">
            <CardTitle>Últimos lançamentos</CardTitle>
            <Badge>Dezembro</Badge>
          </CardHeader>
          <ul className="divide-y">
            {transactions.map(({ description, category, kind, value }) => (
              <li key={description} className="flex items-center justify-between gap-4 py-3 first:pt-0 last:pb-0">
                <div className="min-w-0">
                  <p className="truncate font-medium">{description}</p>
                  <p className="truncate text-sm text-foreground-secondary">{category}</p>
                </div>
                <Amount kind={kind} value={value} />
              </li>
            ))}
          </ul>
        </Card>
      </div>
    </DemoSection>
  )
}
