import { fileURLToPath } from 'node:url'

import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { loadEnv, type ProxyOptions } from 'vite'
import { defineConfig } from 'vitest/config'

const DEFAULT_API_TARGET = 'https://localhost:7180'

/** Os mesmos headers recomendados no README para o servidor de produção, para o teste E2E validar a CSP. */
const productionHeaders = {
  'Content-Security-Policy': [
    "default-src 'self'",
    // O Radix e o sonner criam elementos <style> em tempo de execução. Scripts inline continuam proibidos.
    "style-src 'self' 'unsafe-inline'",
    "img-src 'self' data:",
    "object-src 'none'",
    "base-uri 'none'",
    "form-action 'self'",
    "frame-ancestors 'none'",
  ].join('; '),
  'X-Content-Type-Options': 'nosniff',
  'Referrer-Policy': 'no-referrer',
}

/**
 * Encaminha o /api para a API, então o navegador vê uma origem só, como em produção: os cookies SameSite=Strict
 * funcionam e a API não precisa de CORS.
 */
function apiProxy(target: string): Record<string, ProxyOptions> {
  const { hostname } = new URL(target)
  return {
    '/api': {
      target,
      // O certificado de desenvolvimento do ASP.NET não é reconhecido pelo Node. Só se aceita isso na própria máquina.
      secure: !['localhost', '127.0.0.1'].includes(hostname),
    },
  }
}

export default defineConfig(({ mode }) => {
  // Sem o prefixo VITE_, a variável fica só aqui e não vai para o código público.
  const { API_PROXY_TARGET = DEFAULT_API_TARGET } = loadEnv(mode, import.meta.dirname, 'API_')
  const proxy = apiProxy(API_PROXY_TARGET)

  return {
    plugins: [react(), tailwindcss()],
    resolve: {
      alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) },
    },
    server: { port: 5173, strictPort: true, proxy },
    preview: { port: 4173, strictPort: true, proxy, headers: productionHeaders },
    build: {
      rolldownOptions: {
        output: {
          codeSplitting: {
            // Mudam só quando a versão muda: separados, continuam no cache do navegador de uma publicação para a outra.
            groups: [{ name: 'react', test: /node_modules[\\/](react|react-dom|react-router|scheduler)[\\/]/ }],
          },
        },
      },
    },
    test: {
      environment: 'jsdom',
      include: ['src/**/*.test.{ts,tsx}'],
      setupFiles: ['src/test/setup.ts'],
      restoreMocks: true,
      // Acima do asyncUtilTimeout de src/test/setup.ts, para a falha mostrar o que não apareceu.
      testTimeout: 15_000,
    },
  }
})
