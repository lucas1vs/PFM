import { Plus } from 'lucide-react'
import { useEffect, useState } from 'react'

import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'

import { DemoSection } from '../demo-section'

export function ButtonsSection() {
  return (
    <DemoSection
      title="Botões"
      description="Um botão principal por área. Os demais usam o estilo secundário, contornado ou discreto."
    >
      <Card>
        <div className="flex flex-wrap items-center gap-3">
          <Button>Salvar lançamento</Button>
          <Button variant="secondary">Exportar</Button>
          <Button variant="outline">Filtrar</Button>
          <Button variant="ghost">Cancelar</Button>
          <Button variant="destructive">Estornar</Button>
          <Button variant="link">Ver extrato</Button>
        </div>
        <div className="flex flex-wrap items-center gap-3">
          <Button size="sm">Compacto</Button>
          <Button>
            <Plus aria-hidden />
            Com ícone
          </Button>
          <Button size="icon" variant="secondary" aria-label="Adicionar conta">
            <Plus aria-hidden />
          </Button>
          <Button disabled>Desabilitado</Button>
          <LoadingButton />
        </div>
      </Card>
    </DemoSection>
  )
}

function LoadingButton() {
  const [loading, setLoading] = useState(false)

  useEffect(() => {
    if (!loading) return
    const timer = setTimeout(() => setLoading(false), 2000)
    return () => clearTimeout(timer)
  }, [loading])

  return (
    <Button variant="secondary" loading={loading} onClick={() => setLoading(true)}>
      Simular carregamento
    </Button>
  )
}
