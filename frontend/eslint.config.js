import js from '@eslint/js'
import jsxA11y from 'eslint-plugin-jsx-a11y'
import reactHooks from 'eslint-plugin-react-hooks'
import reactRefresh from 'eslint-plugin-react-refresh'
import { defineConfig, globalIgnores } from 'eslint/config'
import globals from 'globals'
import tseslint from 'typescript-eslint'

/** Cor ou medida solta em texto ou classe (#3b82f6, w-[13px]): tudo isso vem dos tokens. calc() é permitido. */
const LOOSE_VALUE = String.raw`/#[0-9a-fA-F]{3,8}\b|-\[(#|\d|rgb|hsl|oklch)/`
const looseValueMessage = 'Use um token do Design System (src/styles/tokens.css) no lugar de um valor solto.'

const storageMessage =
  'Nada de sessão, token ou dado financeiro no armazenamento do navegador: a sessão é o cookie HttpOnly da API.'
const fetchMessage = 'Use o cliente de @/services/api, que cuida de cookies, CSRF e erros.'

export default defineConfig([
  globalIgnores(['dist', 'playwright-report', 'test-results']),
  {
    files: ['**/*.{ts,tsx}'],
    extends: [
      js.configs.recommended,
      tseslint.configs.strictTypeChecked,
      reactHooks.configs.flat.recommended,
      reactRefresh.configs.vite,
      jsxA11y.flatConfigs.recommended,
    ],
    languageOptions: {
      globals: globals.browser,
      parserOptions: { projectService: true, tsconfigRootDir: import.meta.dirname },
    },
    rules: {
      '@typescript-eslint/restrict-template-expressions': ['error', { allowNumber: true }],
      // onClick={() => fechar()} é idiomático no React.
      '@typescript-eslint/no-confusing-void-expression': ['error', { ignoreArrowShorthand: true }],
      // onSubmit={form.handleSubmit(...)} devolve uma Promise, que o React Hook Form já trata.
      '@typescript-eslint/no-misused-promises': ['error', { checksVoidReturn: { attributes: false } }],
    },
  },
  {
    files: ['src/**/*.{ts,tsx}'],
    rules: {
      'no-restricted-globals': [
        'error',
        { name: 'localStorage', message: storageMessage },
        { name: 'sessionStorage', message: storageMessage },
        { name: 'fetch', message: fetchMessage },
      ],
      'no-restricted-properties': [
        'error',
        { object: 'window', property: 'localStorage', message: storageMessage },
        { object: 'window', property: 'sessionStorage', message: storageMessage },
        { object: 'window', property: 'fetch', message: fetchMessage },
      ],
      'no-restricted-syntax': [
        'error',
        { selector: `Literal[value=${LOOSE_VALUE}]`, message: looseValueMessage },
        { selector: `TemplateElement[value.raw=${LOOSE_VALUE}]`, message: looseValueMessage },
      ],
    },
  },
  {
    // Direção das dependências: app → features → components, services, hooks → lib. Nunca o contrário.
    files: ['src/{components,hooks,lib,services}/**/*.{ts,tsx}'],
    ignores: ['**/*.test.{ts,tsx}'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          patterns: [
            {
              group: ['@/app/*', '@/features/*'],
              message: 'O código compartilhado não conhece páginas nem funcionalidades.',
            },
          ],
        },
      ],
    },
  },
  {
    files: ['src/services/api/client.ts'],
    rules: { 'no-restricted-globals': 'off' },
  },
  {
    // Componentes no padrão do shadcn/ui exportam as partes juntas; as rotas exportam só configuração.
    files: ['src/components/ui/**', 'src/components/layout/page-actions.tsx', 'src/app/routes.tsx', 'src/test/**'],
    rules: { 'react-refresh/only-export-components': 'off' },
  },
  {
    files: ['**/*.test.{ts,tsx}', 'src/test/**', 'e2e/**', 'e2e-real/**'],
    rules: {
      // Nos testes, conferir a cor exata e que nada foi gravado no navegador é o próprio objetivo.
      'no-restricted-globals': 'off',
      'no-restricted-syntax': 'off',
      '@typescript-eslint/no-non-null-assertion': 'off',
      '@typescript-eslint/no-empty-function': 'off',
    },
  },
])
