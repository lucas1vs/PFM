// Antes de validar: na divisão do pacote, este módulo pode rodar antes do main.tsx.
import './zod-config'

import { z } from 'zod'

const envSchema = z.object({
  /**
   * Caminho da API, sempre na mesma origem do frontend. Uma URL de outro domínio é recusada de propósito: os cookies
   * de sessão são SameSite=Strict e a API não tem CORS, então ela nunca funcionaria, e o token CSRF iria para fora.
   */
  VITE_API_BASE_URL: z
    .string()
    .regex(/^(\/[\w.-]+)+$/, 'use um caminho da mesma origem, sem barra no final (ex.: /api/v1)')
    .default('/api/v1'),
  VITE_ENABLE_DESIGN_SYSTEM: z.enum(['true', 'false']).optional(),
  DEV: z.boolean(),
})

export interface Env {
  apiBaseUrl: string
  designSystemEnabled: boolean
}

/** Valida as variáveis de ambiente. Configuração errada falha na inicialização, e não na primeira requisição. */
export function parseEnv(raw: Record<string, unknown>): Env {
  const result = envSchema.safeParse(raw)
  if (!result.success) {
    throw new Error(`Configuração inválida do frontend:\n${z.prettifyError(result.error)}`)
  }

  const { VITE_API_BASE_URL, VITE_ENABLE_DESIGN_SYSTEM, DEV } = result.data
  return {
    apiBaseUrl: VITE_API_BASE_URL,
    designSystemEnabled: VITE_ENABLE_DESIGN_SYSTEM ? VITE_ENABLE_DESIGN_SYSTEM === 'true' : DEV,
  }
}

export const env = parseEnv(import.meta.env)
