# PFM: frontend

Aplicação web do PFM em React e TypeScript. Já funcionam: conta e login, fontes financeiras, categorias, receitas, despesas e transferências. Dashboard, cartões, planejamento, caixinhas e relatórios aparecem no menu como "Em breve".

As rotas da API usadas, com entradas, saídas e o que a API não oferece, estão em [docs/contratos-api.md](docs/contratos-api.md).

## Stack

| Uso | Biblioteca |
|---|---|
| Interface | React 19, Tailwind CSS 4, componentes no padrão [shadcn/ui](https://ui.shadcn.com) (Radix), Lucide |
| Rotas | React Router |
| Dados da API | TanStack Query (cache em memória) |
| Formulários | React Hook Form + Zod |
| Gráficos | Recharts |
| Build | Vite |
| Testes | Vitest, Testing Library, MSW (unitários, de componentes e de integração); Playwright e axe (ponta a ponta) |

## Como rodar

Pré-requisito: Node 26 (o 24.15 ou mais novo da linha 24 também serve).

```bash
cd frontend
npm ci        # instala exatamente as versões do package-lock.json
npm run dev   # http://localhost:5173
```

Para as chamadas funcionarem, a API precisa estar no ar com o perfil `https` (ver o README da raiz). O Vite encaminha `/api` para `https://localhost:7180`.

Use Chrome ou Edge em desenvolvimento. Os cookies da API exigem HTTPS (`Secure`, prefixo `__Host-`), e o Chromium abre exceção para `http://localhost`; o Safari não abre.

| Comando | O que faz |
|---|---|
| `npm run lint` | ESLint, com regras de tipos, acessibilidade e arquitetura |
| `npm run typecheck` | TypeScript em modo `strict` |
| `npm test` | testes unitários, de componentes e de integração (`npm run test:watch` fica observando) |
| `npm run test:e2e` | testes no Chromium, contra o build de produção e uma API **simulada**. Na primeira vez: `npx playwright install chromium` |
| `npm run test:e2e:real` | jornadas no Chromium contra a API, o banco e os e-mails **de verdade** (ver "Testes") |
| `npm run build` | confere os tipos e gera o site em `dist/` |
| `npm run preview` | serve o `dist/` em http://localhost:4173, com os headers de segurança de produção |

## Variáveis de ambiente

Todas têm padrão. Para mudar alguma, copie `.env.example` para `.env.local` (fora do git).

| Variável | Padrão | Uso |
|---|---|---|
| `VITE_API_BASE_URL` | `/api/v1` | Caminho da API, na mesma origem. URL de outro domínio é recusada na inicialização: os cookies são `SameSite=Strict` e a API não tem CORS |
| `VITE_ENABLE_DESIGN_SYSTEM` | ligada no `dev`, desligada no build | Página interna `/design-system` |
| `API_PROXY_TARGET` | `https://localhost:7180` | Só para o servidor do Vite: para onde vai o `/api` |

Tudo que começa com `VITE_` fica público no JavaScript. **Nunca coloque segredo aqui.**

## Estrutura

```
src/
  app/          Inicialização, providers, rotas e páginas de erro
  components/
    layout/     Barra lateral, cabeçalho e estrutura da página
    form/       Campos ligados ao React Hook Form, erro geral e formulário em modal
    ui/         Componentes do Design System (botão, campo, modal...)
  features/     Uma pasta por funcionalidade: páginas, componentes e consultas dela
  hooks/        Hooks compartilhados
  lib/          Utilitários e configuração
  services/api/ Cliente HTTP, CSRF e erros
  styles/       Tokens e tema
  test/         Apoio dos testes
e2e/            Testes no navegador, com a API simulada
e2e-real/       Testes no navegador, contra a API real
docs/           Contratos da API usados pelas telas
```

As dependências seguem uma direção só: `app` → `features` → `components`, `services` e `hooks` → `lib`. O ESLint falha se o código compartilhado importar uma página ou funcionalidade. Tipos ficam junto do código que os usa, por isso não há uma pasta `types`.

**Para criar uma página:** crie a pasta em `features/`, acrescente a rota em `app/routes.tsx` com `handle: { title }` (é o que o cabeçalho e a aba do navegador mostram) e preencha o `to` do módulo em `components/layout/navigation.ts`. Ações da página vão no cabeçalho com `<PageActions>`.

## Design System

Com `npm run dev`, abra `/design-system`: ela usa os componentes reais e é a referência das próximas telas.

- `styles/tokens.css` é a única fonte de cores, raios e medidas. Mudar a cara do PFM é mudar esse arquivo.
- `styles/theme.css` transforma os tokens em classes do Tailwind e define a escala de texto. A paleta padrão do Tailwind foi removida: `bg-red-500` não existe aqui.
- O ESLint recusa cor ou medida solta (`#3b82f6`, `w-[13px]`).

| Precisa de | Use |
|---|---|
| Fundo de card, lista aberta, item sob o cursor | `bg-surface`, `bg-surface-elevated`, `bg-surface-hover` |
| Texto principal e de apoio | `text-foreground`, `text-foreground-secondary` |
| Botão principal | `<Button>` (usa `primary-solid`) |
| Link, ícone ou item ativo | `text-primary-hover`, `bg-primary` |
| Receita e despesa | `<Amount kind="income" value={10} />` |
| Altura de 44px ou 40px, coluna do menu | `h-control`, `h-control-sm`, `w-sidebar` |

Regras que evitam problema de acessibilidade:

- **Botão principal:** o fundo é `#2563EB`, e não o `#3B82F6` da marca. Texto branco sobre o azul da marca tem contraste 3,7:1; o mínimo é 4,5:1.
- **`text-foreground-muted`** só tem contraste sobre o fundo da página. Dentro de cards, use `text-foreground-secondary`.
- **Verde e vermelho nunca sozinhos:** são quase iguais para parte dos daltônicos. Junte sempre sinal, ícone ou texto, como o `<Amount>` faz.

Os contrastes são conferidos por teste (`styles/tokens.test.ts`).

O `components.json` permite trazer outros componentes com `npx shadcn@latest add <nome>`. Eles já chegam com as cores do PFM; confira a altura (44px), o foco e troque os nomes de classe pelos nossos.

## Comunicação com a API

Todo acesso passa pelo `api`, de `@/services/api`. O `fetch` direto é barrado pelo ESLint.

```ts
import { z } from 'zod'
import { api } from '@/services/api'

const sourceSchema = z.object({ id: z.string(), name: z.string() })

// O schema valida a resposta e define o tipo dela.
const sources = await api.get('/financial-sources', {
  schema: z.array(sourceSchema),
  query: { includeArchived: true },
})

// Sem schema, o corpo da resposta é ignorado (rotas 204).
await api.post(`/financial-sources/${id}/archive`)
```

**Sessão.** É o cookie `__Host-pfm`, HttpOnly: o JavaScript não o vê, e não há JWT. O cliente só usa `credentials: 'include'`. O ESLint proíbe `localStorage` e `sessionStorage`.

**CSRF.** Nas escritas, o cliente busca o token em `GET /auth/csrf`, guarda só em memória e envia no header `X-CSRF-TOKEN`.

- O token é ligado ao usuário. Em login, confirmação do código, troca de senha e logout, passe `changesSession: true`: o token é descartado ao final, mesmo com erro (um logout com `500` encerra a sessão atual assim mesmo).
- Com alguém logado, o cliente só usa um token depois de `GET /auth/me` confirmar de quem é a sessão. A API só aceita o token junto com a sessão desse mesmo usuário. Se o cookie mudar depois da conferência, é ela que recusa a escrita.
- **Escrita recusada por CSRF nunca é repetida pelo cliente.** Ela vira um `ApiError` com `kind: 'csrf-rejected'`, o token é descartado, e só uma nova ação do usuário envia outra. A recusa é reconhecida pelo título do erro no `AntiforgeryValidationFilter`; se ele mudar no backend, mude em `problem-details.ts`.

**Erros.** Toda falha vira `ApiError`, com `message` em português pronta para mostrar:

| Campo | Conteúdo |
|---|---|
| `kind` | `http`, `network`, `timeout` (30 s), `invalid-response`, `csrf-rejected` ou `session-changed` (outra conta no cookie; a escrita nem saiu) |
| `notExecuted` | certeza de que a escrita não aconteceu |
| `status` | status HTTP, se houve resposta |
| `fieldErrors` | erros por campo em camelCase (`Email` vira `email`), como nos formulários |
| `retryAfterSeconds` | quanto esperar, num `429` |
| `traceId` | para achar um `500` no log da API |

Requisição cancelada continua sendo o `AbortError` do navegador.

**Repetição.** O TanStack Query repete consultas até duas vezes, só em falha passageira (rede, tempo esgotado, 5xx). Escrita nunca é repetida por falha: poderia duplicar um lançamento.

## Sessão

Quem está logado é só o que `GET /auth/me` responde (`features/auth/session.ts`). O frontend não guarda nenhum "está logado" próprio.

- **Rotas privadas** ficam dentro de `<RequireSession>`. Sem sessão, a pessoa vai para `/entrar` e volta à página pedida depois do login.
- **Quando a sessão é conferida:** ao abrir, ao voltar para a aba, a cada 31 minutos (a da API dura 30 sem uso) e quando outra aba avisa que alguém entrou ou saiu. Um `401` em qualquer chamada também a encerra.
- **Troca de usuário:** no logout, na expiração e ao trocar de conta, todo o cache é apagado e a página é desmontada. O cache existe só em memória.
- **Escrita barrada** (`csrf-rejected` ou `session-changed`): a sessão é consultada de novo.
  - Mesma pessoa: a tela e o formulário ficam como estão, com o erro. Ela decide se envia outra vez.
  - Sessão terminada ou de outra conta: os dados saem, e a tela muda.
  - Não deu para confirmar (rede caiu, API com erro): os dados também saem, até a API responder quem está logado.

## Telas financeiras

- **O frontend não soma.** Saldos e totais vêm da API; depois de cada escrita, listas e saldos são pedidos de novo. Se essa atualização falhar, um aviso diz que os valores na tela podem estar velhos.
- **Valor digitado:** `lib/amount-input.ts` lê `1.234,56`. Texto ambíguo, como `12.50`, é recusado.
- **Datas sem hora** (a da movimentação) são texto `AAAA-MM-DD`, como na API, e aparecem em `dd/mm/aaaa` com `formatDate`. Nunca passam pelo fuso do computador. "Hoje" é o de Brasília (`lib/dates.ts`).
- **Instantes** (`createdAt`, com fuso) usam `formatInstantDay`, que mostra o dia em Brasília. Nenhuma tela exibe um por enquanto.
- **Campo de data:** `<DateField>` num formulário, `<DateInput>` fora dele. Mostram `dd/mm/aaaa` em qualquer idioma do navegador e entregam `AAAA-MM-DD`.
- **Resposta perdida numa escrita:** a movimentação pode ter sido gravada. A tela manda conferir a lista em vez de sugerir repetir (`saveAndRefresh`).
- **Filtros** ficam na URL.

**Para criar um formulário:** schema Zod com as mensagens da API, `useForm`, `useFormAction` (põe os erros da API nos campos certos) e `<FormDialog>`. `features/sources/source-dialogs.tsx` é o exemplo mais curto.

## Tamanho do pacote

Cada página é uma rota com `lazy` em `app/routes.tsx`: o código dela é baixado na primeira visita, e o layout mostra um carregamento enquanto isso. Página nova segue o mesmo formato. O Recharts só é baixado por quem usa gráfico.

React, React DOM e React Router ficam num arquivo próprio, que continua no cache do navegador entre publicações. Isso não reduz o que se baixa na primeira visita.

| JavaScript (comprimido) | Tudo num arquivo só | Dividido |
|---|---|---|
| Maior arquivo da aplicação | 722 kB (225 kB) | 317 kB |
| Baixado para abrir o login | 722 kB (223 kB) | 597 kB (189 kB) |
| Baixado para abrir a página inicial | 722 kB (223 kB) | 666 kB (216 kB) |

O que resta é quase todo de bibliotecas usadas em qualquer tela: React DOM, React Router e Zod somam perto de 400 kB.

## Testes

| Onde | O que prova | Contra |
|---|---|---|
| `src/**/*.test.ts` | regras isoladas: valores, datas, schemas, filtros, cliente HTTP | nada ou MSW |
| `src/**/*.test.tsx` | telas inteiras, com rotas, cache e sessão | API simulada (MSW) |
| `e2e/` | o build de produção no navegador, em 1440, 768 e 360 px, com axe e sem rolagem horizontal | API simulada |
| `e2e-real/` | que o frontend e a API combinam: conta, código por e-mail, saldos, estorno, isolamento entre contas, recusa por CSRF | API, SQL Server e Mailpit reais |

A API simulada é uma só, `src/test/fake-api.ts`, com os formatos da real. Ela não prova a integração: isso é papel do `e2e-real`, que **não roda no CI** (precisa da API com e-mail no Mailpit). Rode-o antes de uma PR que mexa em contrato.

Para o `e2e-real`: suba o ambiente do README da raiz e rode a API com limites de tentativa folgados, porque os testes criam várias contas em seguida (PowerShell):

```powershell
$env:RateLimiting__Register__PermitLimit = 1000
$env:RateLimiting__Login__PermitLimit = 1000
$env:RateLimiting__Verify__PermitLimit = 1000
$env:RateLimiting__Resend__PermitLimit = 1000
$env:Authentication__CodeResend__MinIntervalSeconds = 1
dotnet run --project src/PFM.API --launch-profile https
```

O e-mail precisa ir para o Mailpit: se os User Secrets apontam para um SMTP real, remova os `Email:*` antes. As contas criadas (`e2e-...@example.com`) ficam no banco local. Mailpit em outro endereço: `MAILPIT_URL`.

## Produção

`npm run build` gera arquivos estáticos. O mesmo domínio precisa servir os dois:

- `/api/*` vai para a API (configure `ForwardedHeaders:KnownProxies`, no README da raiz);
- o resto vem do `dist/`, com `index.html` para endereços que não são arquivo. Um `/api` desconhecido **não** pode cair no `index.html`.

Headers recomendados para o site (os testes E2E rodam com eles; estão em `vite.config.ts`):

```
Content-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'
X-Content-Type-Options: nosniff
Referrer-Policy: no-referrer
```

O `'unsafe-inline'` vale só para estilos: o Radix e o sonner criam `<style>` em tempo de execução. Scripts inline e `eval` continuam bloqueados.

## Limitações conhecidas

- A API não tem busca por descrição, filtro de estornadas nem link de recuperação de senha. Detalhes em [docs/contratos-api.md](docs/contratos-api.md#o-que-a-api-não-oferece).
- Ajuste de saldo, pagamento de fatura e movimentação de caixinha aparecem nas listas, mas ainda não são criados pelo frontend.
- Com o Design System desligado, a página não abre e o código dela não é baixado, mas o arquivo ainda sai no `dist/`. Ele só tem dados de exemplo.
- **TypeScript 6.0, e não 7:** o `typescript-eslint` ainda não aceita o 7.
- **`overrides` no `package.json`:** o `eslint-plugin-jsx-a11y` funciona com o ESLint 10, mas ainda não o declara como compatível.
