import type { RouteObject } from 'react-router'

import { AppLayout } from '@/components/layout/app-layout'
import type { PageHandle } from '@/components/layout/page-handle'
import { Spinner } from '@/components/ui/spinner'
import { HomePage } from '@/features/home/home-page'

import { NotFoundPage } from './not-found-page'
import { RouteErrorPage } from './route-error-page'

interface RouteOptions {
  designSystemEnabled: boolean
}

export function createRoutes({ designSystemEnabled }: RouteOptions): RouteObject[] {
  const designSystemRoute: RouteObject = {
    path: 'design-system',
    handle: { title: 'Design System', description: 'Referência visual do PFM' } satisfies PageHandle,
    // Carregada só quando aberta: não pesa no pacote principal.
    lazy: async () => ({ Component: (await import('@/features/design-system/design-system-page')).DesignSystemPage }),
  }

  return [
    {
      element: <AppLayout showDesignSystem={designSystemEnabled} />,
      errorElement: <RouteErrorPage />,
      hydrateFallbackElement: <Spinner label="Carregando a página" className="mx-auto mt-12" />,
      children: [
        {
          // Erro numa página mantém o menu e o cabeçalho no lugar.
          errorElement: <RouteErrorPage />,
          children: [
            { index: true, element: <HomePage />, handle: { title: 'Início' } satisfies PageHandle },
            ...(designSystemEnabled ? [designSystemRoute] : []),
            { path: '*', element: <NotFoundPage />, handle: { title: 'Página não encontrada' } satisfies PageHandle },
          ],
        },
      ],
    },
  ]
}
