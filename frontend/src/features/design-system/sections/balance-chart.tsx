import { useId } from 'react'
import {
  Area,
  AreaChart,
  CartesianGrid,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
  type TooltipContentProps,
} from 'recharts'

import { formatCurrency } from '@/lib/format'

const history = [
  { month: 'Jul', balance: 8200 },
  { month: 'Ago', balance: 8950 },
  { month: 'Set', balance: 8600 },
  { month: 'Out', balance: 10100 },
  { month: 'Nov', balance: 11350 },
  { month: 'Dez', balance: 12480.9 },
]

const compactCurrency = new Intl.NumberFormat('pt-BR', { notation: 'compact' })
const axisTick = { fill: 'var(--pfm-text-secondary)', fontSize: 12 }

/** Uma série só: o título do card já diz o que é, sem legenda. A tabela traz os mesmos números em texto. */
export function BalanceChart() {
  const gradientId = useId()

  return (
    <div className="flex flex-col gap-4">
      <div className="h-56">
        <ResponsiveContainer width="100%" height="100%" initialDimension={{ width: 480, height: 224 }}>
          <AreaChart
            data={history}
            margin={{ top: 8, right: 8, bottom: 0, left: 0 }}
            title="Evolução do saldo de julho a dezembro"
          >
            <defs>
              <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
                <stop offset="0%" stopColor="var(--pfm-primary)" stopOpacity={0.2} />
                <stop offset="100%" stopColor="var(--pfm-primary)" stopOpacity={0} />
              </linearGradient>
            </defs>
            <CartesianGrid vertical={false} stroke="var(--pfm-border)" />
            <XAxis
              dataKey="month"
              tick={axisTick}
              tickLine={false}
              axisLine={false}
              padding={{ left: 12, right: 12 }}
            />
            <YAxis
              tick={axisTick}
              tickLine={false}
              axisLine={false}
              width={48}
              domain={[0, 15_000]}
              ticks={[0, 5_000, 10_000, 15_000]}
              tickFormatter={(value: number) => compactCurrency.format(value)}
            />
            <Tooltip content={BalanceTooltip} cursor={{ stroke: 'var(--pfm-text-muted)' }} />
            <Area
              dataKey="balance"
              type="linear"
              stroke="var(--pfm-primary)"
              strokeWidth={2}
              fill={`url(#${gradientId})`}
              activeDot={{ r: 5, stroke: 'var(--pfm-surface)', strokeWidth: 2, fill: 'var(--pfm-primary)' }}
              isAnimationActive={false}
            />
          </AreaChart>
        </ResponsiveContainer>
      </div>
      <details className="text-sm">
        <summary className="cursor-pointer text-foreground-secondary">Ver em tabela</summary>
        <table className="mt-3 w-full">
          <thead>
            <tr className="text-left text-foreground-secondary">
              <th scope="col" className="py-1 font-medium">
                Mês
              </th>
              <th scope="col" className="py-1 text-right font-medium">
                Saldo
              </th>
            </tr>
          </thead>
          <tbody>
            {history.map(({ month, balance }) => (
              <tr key={month} className="border-t">
                <td className="py-2">{month}</td>
                <td className="py-2 text-right tabular-nums">{formatCurrency(balance)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </details>
    </div>
  )
}

function BalanceTooltip({ active, payload, label }: TooltipContentProps) {
  const value = payload[0]?.value
  if (!active || typeof value !== 'number') return null

  return (
    <div className="rounded-md border bg-surface-elevated px-3 py-2 text-sm shadow-overlay">
      <p className="text-foreground-secondary">{label}</p>
      <p className="font-medium tabular-nums">{formatCurrency(value)}</p>
    </div>
  )
}
