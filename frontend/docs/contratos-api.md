# Contratos da API usados pelo frontend

Conferidos nos controllers, DTOs, validators e serviços do backend, e com chamadas à API real em 29/12/2026. A API é a fonte da verdade: se algo aqui divergir dela, vale a API.

Todas as rotas ficam sob `/api/v1`. Toda escrita exige o header `X-CSRF-TOKEN`. Enums trafegam como texto; datas de lançamento, como `AAAA-MM-DD`; valores, como número JSON com até 2 casas.

## Autenticação

| Operação | Método e rota | Entrada | Saída |
|---|---|---|---|
| Token CSRF | `GET /auth/csrf` | nenhuma | `200 { token }` e cookie HttpOnly |
| Usuário da sessão | `GET /auth/me` | nenhuma | `200 { id, email, name }`; sem sessão: `401` |
| Cadastro | `POST /auth/register` | `{ name, email, password }` | `202 { message }`, igual para e-mail já cadastrado; `400` por campo |
| Confirmar e-mail | `POST /auth/confirm-email` | `{ email, code }` | `204`; código inválido ou vencido: `400` |
| Reenviar confirmação | `POST /auth/confirm-email/resend` | `{ email }` | `202 { message }`, sempre igual |
| Login | `POST /auth/login` | `{ email, password }` | `202 { requiresCode, message }`; dispositivo confiável: `204`; `401`; e-mail não confirmado: `403` |
| Código do login | `POST /auth/login/verify` | `{ code, rememberDevice }` | `204` e cookie de sessão; `401` |
| Reenviar código do login | `POST /auth/login/resend` | nenhuma | `202 { message }`; sem login pendente: `401` |
| Pedir recuperação | `POST /auth/password/forgot` | `{ email }` | `202 { message }`, sempre igual |
| Redefinir senha | `POST /auth/password/reset` | `{ email, token, newPassword }` | `204` (não faz login); `400`; `409` |
| Trocar senha | `POST /auth/password/change` | `{ currentPassword, newPassword }` | `204`, a sessão continua; `400`; `409` |
| Sair | `POST /auth/logout` | nenhuma | `204`; sessão atual encerrada, mas as outras não: `500` |

Limite por IP: `429` com `Retry-After`. O reenvio tem também um limite por usuário (60 s entre envios) que **não aparece na resposta**: ela continua `202`, e nenhum e-mail sai.

## Fontes financeiras

`FinancialSource`: `{ id, name, type, isArchived, archivedAt, createdAt, balance }`

| Operação | Método e rota | Entrada | Saída |
|---|---|---|---|
| Listar | `GET /financial-sources` | `?includeArchived` | `200 FinancialSource[]` |
| Consultar | `GET /financial-sources/{id}` | nenhuma | `200 FinancialSource`; `404` |
| Saldo numa data | `GET /financial-sources/{id}/balance` | `?date` | `200 { sourceId, date, balance }` |
| Criar | `POST /financial-sources` | `{ name, type }` | `201 FinancialSource`; nome em uso: `409` |
| Renomear | `PATCH /financial-sources/{id}` | `{ name }` | `200 FinancialSource`; `409` |
| Arquivar / reativar | `POST /financial-sources/{id}/archive`, `/unarchive` | nenhuma | `204`; `422`; nome em uso ao reativar: `409` |
| Totais por grupo | `GET /dashboard/overview` | nenhuma | só `current.availability.freeMoney` e `.benefits`: `{ total, sources[] }` |

- `type`: `BankAccount`, `Cash`, `Other` (dinheiro de uso geral), `MealVoucher` (VR), `FoodVoucher` (VA) e `TransportVoucher` (VT) (benefícios).
- Só o nome é editável. Não há exclusão.
- Os totais vêm prontos da API: o frontend não soma saldos.

## Categorias

`Category`: `{ id, name, kind, parentId, isGlobal, isArchived, archivedAt, createdAt, subcategories[] }`

| Operação | Método e rota | Entrada | Saída |
|---|---|---|---|
| Listar (árvore) | `GET /categories` | `?kind`, `?includeArchived` | `200 Category[]` |
| Criar principal | `POST /categories` | `{ name, kind }` | `201 Category`; `409` |
| Criar subcategoria | `POST /categories` | `{ name, parentId }` | `201 Category`; `409`; `422` |
| Renomear | `PATCH /categories/{id}` | `{ name }` | `200 Category`; `409`; global: `403` |
| Arquivar / reativar | `POST /categories/{id}/archive`, `/unarchive` | nenhuma | `204`; `422`; global: `403` |

`kind`: `Income` ou `Expense`. As globais (`isGlobal`) são as categorias padrão: somente leitura, mas aceitam subcategorias. `GET /categories/{id}` existe e não é usada: a árvore já traz tudo.

## Movimentações

`Transaction`: `{ id, type, status, amount, date, description, sourceId, destinationSourceId, categoryId, confirmedAt, canceledAt, reversalOfId, reversedAt, createdAt, cardInvoiceId }`

| Operação | Método e rota | Entrada | Saída |
|---|---|---|---|
| Listar | `GET /transactions` | `?from&to` (obrigatórios, até 366 dias), `sourceId`, `categoryId`, `type`, `status`, `page`, `pageSize` | `200 { items, page, pageSize, totalCount }` |
| Consultar | `GET /transactions/{id}` | nenhuma | `200 Transaction`; `404` |
| Criar receita ou despesa | `POST /transactions` | `{ type, amount, date, description?, sourceId, categoryId, pending? }` | `201 Transaction`; `400`; `404`; `422` |
| Criar transferência | `POST /transactions` | `{ type: "Transfer", amount, date, description?, sourceId, destinationSourceId, pending? }` | `201 Transaction` |
| Editar | `PATCH /transactions/{id}` | só os campos alterados | `200 Transaction`; `409`; `422` |
| Confirmar | `POST /transactions/{id}/confirm` | nenhuma | `200 Transaction`; `409`; `422` |
| Cancelar | `POST /transactions/{id}/cancel` | nenhuma | `200 Transaction`; `409`; `422` |
| Estornar | `POST /transactions/{id}/reverse` | `{ date?, description? }` | `201 Transaction` (o estorno); `409`; `422` |

- `type`: `Income`, `Expense`, `Transfer`, `Adjustment`, `CardPayment`.
- `status`: `Pending`, `Confirmed`, `Canceled`. **"Estornada" não é um status**: é uma confirmada com `reversedAt`. O estorno é outro lançamento, com `reversalOfId`, do mesmo tipo e com efeito inverso.
- Pendente: tudo muda, menos o tipo. Confirmada: só descrição e categoria. Cancelada: nada.
- Caixinhas são fontes para a API, mas não aparecem em `GET /financial-sources`. Uma movimentação com fonte fora da lista é de caixinha.

## O que a API não oferece

| Previsto na especificação | Situação |
|---|---|
| Busca por descrição | Não há parâmetro. Filtrar só a página carregada enganaria o usuário, então não foi feita |
| Filtro "Estornada" | Não há parâmetro; as estornadas aparecem com o filtro "Confirmada" e um selo próprio |
| Link de recuperação de senha | O e-mail traz um token para copiar; a tela tem um campo para ele |
| Aviso de e-mail já cadastrado | A resposta é neutra de propósito; o dono é avisado por e-mail |
| Trocar o tipo de uma fonte ou categoria | Imutáveis no domínio |
| Compatibilidade entre fontes (ex.: VR só para alimentação) | A API só exige fontes ativas e, na transferência, diferentes. O frontend não cria regra própria |
| Regra de ordem das movimentações | Fixa: da mais recente para a mais antiga |
