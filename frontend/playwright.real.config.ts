import { defineConfig } from '@playwright/test'

import simulated from './playwright.config.ts'

/**
 * Os mesmos navegadores e o mesmo build de `playwright.config.ts`, mas contra a API, o banco e os e-mails de verdade.
 * Precisa do ambiente no ar: ver "Testes" no README.
 */
export default defineConfig({
  ...simulated,
  testDir: 'e2e-real',
  // Cada teste cria a própria conta e espera e-mails chegarem.
  timeout: 90_000,
  expect: { timeout: 10_000 },
  projects: simulated.projects?.filter(({ name }) => name === 'desktop'),
})
