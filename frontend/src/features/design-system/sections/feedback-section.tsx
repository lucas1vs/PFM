import { toast } from 'sonner'

import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'

import { DemoSection } from '../demo-section'

export function FeedbackSection() {
  return (
    <DemoSection
      title="Mensagens"
      description="Alerta fixo quando a pessoa precisa ler ou agir; aviso rápido para confirmar algo que deu certo."
    >
      <div className="grid gap-4 lg:grid-cols-2">
        <Alert variant="success" title="Fatura paga">
          O pagamento saiu da Conta corrente.
        </Alert>
        <Alert variant="error" title="Não foi possível salvar">
          Verifique sua conexão e tente novamente.
        </Alert>
        <Alert variant="warning" title="Orçamento de lazer em 92%">
          Restam R$ 32,00 até o fim do mês.
        </Alert>
        <Alert variant="info" title="Fatura fecha em 3 dias">
          Compras depois do dia 28 entram na próxima.
        </Alert>
      </div>
      <Card>
        <CardHeader>
          <CardTitle>Avisos rápidos</CardTitle>
          <CardDescription>Aparecem no canto da tela e somem sozinhos.</CardDescription>
        </CardHeader>
        <div className="flex flex-wrap gap-3">
          <Button variant="secondary" onClick={() => toast.success('Lançamento salvo.')}>
            Sucesso
          </Button>
          <Button
            variant="secondary"
            onClick={() => toast.error('Não foi possível salvar.', { description: 'Tente novamente.' })}
          >
            Erro
          </Button>
          <Button variant="secondary" onClick={() => toast.warning('A conta vai ficar negativa.')}>
            Alerta
          </Button>
        </div>
      </Card>
    </DemoSection>
  )
}
