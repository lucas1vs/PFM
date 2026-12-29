import { defineConfig, devices } from '@playwright/test'

const isCI = Boolean(process.env.CI)
const baseURL = 'http://localhost:4173'
const browser = {
  ...devices['Desktop Chrome'],
  // Para usar um Chromium já instalado no lugar do que o Playwright baixa.
  launchOptions: { executablePath: process.env.PLAYWRIGHT_CHROMIUM_PATH },
}

export default defineConfig({
  testDir: 'e2e',
  fullyParallel: true,
  forbidOnly: isCI,
  // Sem novas tentativas: teste instável tem que aparecer e ser corrigido.
  retries: 0,
  reporter: isCI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: { baseURL, locale: 'pt-BR', trace: 'retain-on-failure' },
  projects: [
    { name: 'desktop', use: { ...browser, viewport: { width: 1440, height: 900 } } },
    { name: 'tablet', use: { ...browser, viewport: { width: 768, height: 1024 } } },
    { name: 'celular', use: { ...browser, viewport: { width: 360, height: 740 }, hasTouch: true, isMobile: true } },
  ],
  webServer: {
    // Testa o build de produção, com os headers de segurança do preview, numa pasta separada do dist/ de verdade.
    command: 'npx vite build --outDir node_modules/.e2e-dist && npx vite preview --outDir node_modules/.e2e-dist',
    env: { VITE_ENABLE_DESIGN_SYSTEM: 'true' },
    url: baseURL,
    reuseExistingServer: false,
  },
})
