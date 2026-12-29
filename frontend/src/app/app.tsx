import { useState } from 'react'
import { createBrowserRouter } from 'react-router'
import { RouterProvider } from 'react-router/dom'

import { env } from '@/lib/env'

import { Providers } from './providers'
import { createRoutes } from './routes'

export function App() {
  const [router] = useState(() => createBrowserRouter(createRoutes(env)))

  return (
    <Providers>
      <RouterProvider router={router} />
    </Providers>
  )
}
