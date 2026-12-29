import { Wallet } from 'lucide-react'

import { NavItem } from '@/components/layout/nav-item'
import { Card, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'

import { DemoSection } from '../demo-section'

export function NavigationSection() {
  return (
    <DemoSection title="Navegação" description="O menu troca de página; as abas trocam a visão dentro da mesma página.">
      <div className="grid items-start gap-4 lg:grid-cols-2">
        <Card>
          <CardHeader>
            <CardTitle>Itens do menu</CardTitle>
            <CardDescription>Disponível, página atual e módulo que ainda não existe.</CardDescription>
          </CardHeader>
          <ul className="max-w-sidebar space-y-1">
            <li>
              <NavItem item={{ label: 'Início', icon: Wallet, to: '/' }} />
            </li>
            <li>
              <NavItem item={{ label: 'Design System', icon: Wallet, to: '/design-system' }} />
            </li>
            <li>
              <NavItem item={{ label: 'Contas', icon: Wallet }} />
            </li>
          </ul>
        </Card>
        <Card>
          <Tabs defaultValue="open">
            <TabsList aria-label="Faturas">
              <TabsTrigger value="open">Aberta</TabsTrigger>
              <TabsTrigger value="closed">Fechadas</TabsTrigger>
              <TabsTrigger value="paid">Pagas</TabsTrigger>
            </TabsList>
            <TabsContent value="open">A fatura de janeiro recebe compras até o dia 28.</TabsContent>
            <TabsContent value="closed">A fatura de dezembro vence no dia 5.</TabsContent>
            <TabsContent value="paid">Todas as faturas até novembro estão pagas.</TabsContent>
          </Tabs>
        </Card>
      </div>
    </DemoSection>
  )
}
