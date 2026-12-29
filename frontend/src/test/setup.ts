import '@testing-library/jest-dom/vitest'

import { cleanup, configure } from '@testing-library/react'
import { toast } from 'sonner'
import { afterAll, afterEach, beforeAll, beforeEach } from 'vitest'

import { server } from './server'
import { setViewport } from './viewport'

// O primeiro teste que abre uma página carregada sob demanda espera o Vitest compilá-la, o que passa do limite padrão
// de 1 segundo numa máquina ocupada. Só muda quanto se espera: o que não aparecer continua falhando.
configure({ asyncUtilTimeout: 10_000 })

// O jsdom não implementa estas APIs do navegador, usadas pelo Radix, pelo Recharts e pelo roteador.
globalThis.ResizeObserver = class {
  observe() {}
  unobserve() {}
  disconnect() {}
}
Element.prototype.scrollIntoView = () => {}
Element.prototype.hasPointerCapture = () => false
Element.prototype.releasePointerCapture = () => {}
window.scrollTo = () => {}

beforeAll(() => server.listen({ onUnhandledFrame: 'error' }))
beforeEach(() => setViewport('desktop'))
afterEach(() => {
  cleanup()
  // Os avisos ficam numa lista global do sonner, e apareceriam no teste seguinte.
  toast.dismiss()
  server.resetHandlers()
})
afterAll(() => server.close())
