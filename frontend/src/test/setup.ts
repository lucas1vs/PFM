import '@testing-library/jest-dom/vitest'

import { cleanup } from '@testing-library/react'
import { afterEach, beforeEach } from 'vitest'

import { setViewport } from './viewport'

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

beforeEach(() => setViewport('desktop'))
afterEach(cleanup)
