import type { RouteObject } from 'react-router'

import { AppLayout } from '@/components/layout/app-layout'
import type { PageHandle } from '@/components/layout/page-handle'
import { Spinner } from '@/components/ui/spinner'
import { AuthLayout } from '@/features/auth/auth-layout'
import { ChangePasswordPage } from '@/features/auth/pages/change-password-page'
import { ConfirmEmailPage } from '@/features/auth/pages/confirm-email-page'
import { ForgotPasswordPage } from '@/features/auth/pages/forgot-password-page'
import { LoginCodePage } from '@/features/auth/pages/login-code-page'
import { LoginPage } from '@/features/auth/pages/login-page'
import { RegisterPage } from '@/features/auth/pages/register-page'
import { ResetPasswordPage } from '@/features/auth/pages/reset-password-page'
import { GuestOnly, RequireSession } from '@/features/auth/session-guards'
import { UserMenu } from '@/features/auth/user-menu'
import { HomePage } from '@/features/home/home-page'

import { NotFoundPage } from './not-found-page'
import { RouteErrorPage } from './route-error-page'

interface RouteOptions {
  designSystemEnabled: boolean
}

const page = (title: string, description?: string): PageHandle => ({ title, description })

export function createRoutes({ designSystemEnabled }: RouteOptions): RouteObject[] {
  const errorElement = <RouteErrorPage />
  const hydrateFallbackElement = <Spinner label="Carregando a página" className="mx-auto mt-12" />

  const publicRoutes: RouteObject = {
    element: (
      <GuestOnly>
        <AuthLayout />
      </GuestOnly>
    ),
    errorElement,
    hydrateFallbackElement,
    children: [
      { path: 'entrar', element: <LoginPage />, handle: page('Entrar') },
      {
        path: 'entrar/codigo',
        element: <LoginCodePage />,
        handle: page('Confirme que é você', 'Falta só o código que enviamos por e-mail.'),
      },
      { path: 'cadastro', element: <RegisterPage />, handle: page('Criar conta') },
      { path: 'confirmar-email', element: <ConfirmEmailPage />, handle: page('Confirmar e-mail') },
      {
        path: 'recuperar-senha',
        element: <ForgotPasswordPage />,
        handle: page('Recuperar senha', 'Informe o e-mail da conta para receber as instruções.'),
      },
      { path: 'redefinir-senha', element: <ResetPasswordPage />, handle: page('Redefinir senha') },
    ],
  }

  const privateRoutes: RouteObject = {
    element: (
      <RequireSession>
        <AppLayout showDesignSystem={designSystemEnabled} userMenu={<UserMenu />} />
      </RequireSession>
    ),
    errorElement,
    hydrateFallbackElement,
    children: [
      {
        // Erro numa página mantém o menu e o cabeçalho no lugar.
        errorElement,
        children: [
          { index: true, element: <HomePage />, handle: page('Visão geral') },
          {
            path: 'fontes',
            handle: page('Fontes financeiras', 'Onde está o seu dinheiro'),
            lazy: async () => ({ Component: (await import('@/features/sources/sources-page')).SourcesPage }),
          },
          {
            path: 'fontes/:id',
            handle: page('Fonte financeira'),
            lazy: async () => ({ Component: (await import('@/features/sources/source-page')).SourcePage }),
          },
          {
            path: 'movimentacoes',
            handle: page('Movimentações', 'Receitas, despesas e transferências'),
            lazy: async () => ({
              Component: (await import('@/features/transactions/transactions-page')).TransactionsPage,
            }),
          },
          {
            path: 'movimentacoes/:id',
            handle: page('Movimentação'),
            lazy: async () => ({
              Component: (await import('@/features/transactions/transaction-page')).TransactionPage,
            }),
          },
          {
            path: 'categorias',
            handle: page('Categorias', 'Como você organiza receitas e despesas'),
            lazy: async () => ({ Component: (await import('@/features/categories/categories-page')).CategoriesPage }),
          },
          { path: 'conta/senha', element: <ChangePasswordPage />, handle: page('Alterar senha') },
          { path: '*', element: <NotFoundPage />, handle: page('Página não encontrada') },
        ],
      },
    ],
  }

  // Só tem dados de exemplo, então abre sem login e até sem a API no ar.
  const designSystemRoute: RouteObject = {
    element: <AppLayout showDesignSystem />,
    errorElement,
    hydrateFallbackElement,
    children: [
      {
        errorElement,
        children: [
          {
            path: 'design-system',
            handle: page('Design System', 'Referência visual do PFM'),
            // Carregada só quando aberta: não pesa no pacote principal.
            lazy: async () => ({
              Component: (await import('@/features/design-system/design-system-page')).DesignSystemPage,
            }),
          },
        ],
      },
    ],
  }

  return [publicRoutes, privateRoutes, ...(designSystemEnabled ? [designSystemRoute] : [])]
}
