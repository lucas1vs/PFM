import { act } from '@testing-library/react'

type Viewport = 'desktop' | 'mobile'

let current: Viewport = 'desktop'
const listeners = new Set<() => void>()

/** Simula a largura da tela para o `matchMedia`, que o jsdom não tem. */
export function setViewport(viewport: Viewport) {
  current = viewport
  window.matchMedia = (query) =>
    ({
      get matches() {
        return current === 'desktop'
      },
      media: query,
      addEventListener: (_: string, listener: () => void) => listeners.add(listener),
      removeEventListener: (_: string, listener: () => void) => listeners.delete(listener),
    }) as unknown as MediaQueryList
  act(() => listeners.forEach((listener) => listener()))
}
