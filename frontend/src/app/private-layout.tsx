import { AppLayout } from '@/components/layout/app-layout'
import { RequireSession } from '@/features/auth/session-guards'
import { UserMenu } from '@/features/auth/user-menu'

/** Menu e cabeçalho de quem está logado. Fora do pacote inicial: a tela de login não precisa deles. */
export function PrivateLayout({ showDesignSystem }: { showDesignSystem: boolean }) {
  return (
    <RequireSession>
      <AppLayout showDesignSystem={showDesignSystem} userMenu={<UserMenu />} />
    </RequireSession>
  )
}
