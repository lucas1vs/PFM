import { describe, expect, it } from 'vitest'

import { parseEnv } from './env'

describe('parseEnv', () => {
  it('sem nada configurado, usa /api/v1 e só mostra o Design System em desenvolvimento', () => {
    expect(parseEnv({ DEV: true })).toEqual({ apiBaseUrl: '/api/v1', designSystemEnabled: true })
    expect(parseEnv({ DEV: false })).toEqual({ apiBaseUrl: '/api/v1', designSystemEnabled: false })
  })

  it('a variável do Design System vale mais que o ambiente', () => {
    expect(parseEnv({ DEV: false, VITE_ENABLE_DESIGN_SYSTEM: 'true' }).designSystemEnabled).toBe(true)
    expect(parseEnv({ DEV: true, VITE_ENABLE_DESIGN_SYSTEM: 'false' }).designSystemEnabled).toBe(false)
  })

  it.each(['https://api.exemplo.com', '//api.exemplo.com/v1', '/\\api.exemplo.com', '/api/v1/', 'api/v1', '/', ''])(
    'recusa endereço da API que sai da mesma origem ou está malformado: "%s"',
    (value) => {
      expect(() => parseEnv({ DEV: false, VITE_API_BASE_URL: value })).toThrow(/VITE_API_BASE_URL/)
    },
  )
})
