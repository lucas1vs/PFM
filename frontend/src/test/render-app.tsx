import { render } from '@testing-library/react'
import { createMemoryRouter } from 'react-router'
import { RouterProvider } from 'react-router/dom'

import { Providers } from '@/app/providers'
import { createRoutes } from '@/app/routes'

/** Monta a aplicação inteira (providers, rotas e layout) no endereço pedido. */
export function renderApp(path = '/', { designSystemEnabled = true } = {}) {
  const router = createMemoryRouter(createRoutes({ designSystemEnabled }), { initialEntries: [path] })
  render(
    <Providers>
      <RouterProvider router={router} />
    </Providers>,
  )
  return router
}
