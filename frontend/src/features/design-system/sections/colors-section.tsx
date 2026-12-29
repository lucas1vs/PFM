import { cn } from '@/lib/utils'

import { DemoSection } from '../demo-section'

interface Swatch {
  name: string
  /** Token em styles/tokens.css. */
  token: string
  className: string
  use: string
}

const groups: { title: string; swatches: Swatch[] }[] = [
  {
    title: 'Superfícies',
    swatches: [
      {
        name: 'Background',
        token: '--pfm-background',
        className: 'bg-background',
        use: 'Fundo da página e dos campos',
      },
      { name: 'Surface', token: '--pfm-surface', className: 'bg-surface', use: 'Cards, menu lateral e modais' },
      {
        name: 'Surface Elevated',
        token: '--pfm-surface-elevated',
        className: 'bg-surface-elevated',
        use: 'Listas abertas e avisos',
      },
      {
        name: 'Surface Hover',
        token: '--pfm-surface-hover',
        className: 'bg-surface-hover',
        use: 'Item sob o cursor ou ativo',
      },
      { name: 'Border', token: '--pfm-border', className: 'bg-border', use: 'Contorno de cards e divisórias' },
    ],
  },
  {
    title: 'Marca',
    swatches: [
      { name: 'Primary', token: '--pfm-primary', className: 'bg-primary', use: 'Item ativo, ícones e gráficos' },
      {
        name: 'Primary Hover',
        token: '--pfm-primary-hover',
        className: 'bg-primary-hover',
        use: 'Links e contorno de foco',
      },
      {
        name: 'Primary Solid',
        token: '--pfm-primary-solid',
        className: 'bg-primary-solid',
        use: 'Fundo do botão principal',
      },
      {
        name: 'Primary Solid Hover',
        token: '--pfm-primary-solid-hover',
        className: 'bg-primary-solid-hover',
        use: 'Botão principal sob o cursor',
      },
    ],
  },
  {
    title: 'Texto',
    swatches: [
      { name: 'Text Primary', token: '--pfm-text-primary', className: 'bg-foreground', use: 'Títulos e conteúdo' },
      {
        name: 'Text Secondary',
        token: '--pfm-text-secondary',
        className: 'bg-foreground-secondary',
        use: 'Apoio, em qualquer superfície',
      },
      { name: 'Text Muted', token: '--pfm-text-muted', className: 'bg-foreground-muted', use: 'Só sobre o Background' },
      {
        name: 'Text Disabled',
        token: '--pfm-text-disabled',
        className: 'bg-foreground-disabled',
        use: 'Só em controles desativados',
      },
      {
        name: 'Text On Primary',
        token: '--pfm-text-on-primary',
        className: 'bg-primary-foreground',
        use: 'Texto do botão principal',
      },
    ],
  },
  {
    title: 'Estados e valores',
    swatches: [
      { name: 'Success / Income', token: '--pfm-success', className: 'bg-success', use: 'Sucesso e receitas' },
      { name: 'Error / Expense', token: '--pfm-error', className: 'bg-error', use: 'Erros e despesas' },
      { name: 'Warning / Pending', token: '--pfm-warning', className: 'bg-warning', use: 'Alertas e previstos' },
      { name: 'Information', token: '--pfm-info', className: 'bg-info', use: 'Informações' },
    ],
  },
]

export function ColorsSection() {
  return (
    <DemoSection
      title="Cores"
      description="O azul é a marca. Verde, vermelho e amarelo só indicam estado ou valor financeiro, sempre com ícone, sinal ou texto junto."
    >
      {groups.map((group) => (
        <div key={group.title} className="flex flex-col gap-3">
          <h3 className="text-sm font-medium text-foreground-secondary">{group.title}</h3>
          <ul className="grid grid-cols-2 gap-4 lg:grid-cols-3 xl:grid-cols-5">
            {group.swatches.map((swatch) => (
              <SwatchCard key={swatch.token} {...swatch} />
            ))}
          </ul>
        </div>
      ))}
    </DemoSection>
  )
}

function SwatchCard({ name, token, className, use }: Swatch) {
  // Lido do CSS para a página nunca mostrar um valor diferente do que está em uso.
  const value = longHex(getComputedStyle(document.documentElement).getPropertyValue(token).trim())

  return (
    <li className="overflow-hidden rounded-lg border bg-surface">
      <div className={cn('h-12 border-b', className)} />
      <div className="flex flex-col gap-1 p-4">
        <span className="text-sm font-medium">{name}</span>
        <code className="font-sans text-xs text-foreground-secondary tabular-nums">{value}</code>
        <span className="text-xs text-foreground-secondary">{use}</span>
      </div>
    </li>
  )
}

/** O build encurta #ffffff para #fff; aqui volta ao formato da paleta. */
function longHex(color: string) {
  const isShort = color.length === 4
  return (isShort ? color.replace(/[^#]/g, '$&$&') : color).toUpperCase()
}
