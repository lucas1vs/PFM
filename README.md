# PFM — Personal Finance Manager

API REST para gestão de finanças pessoais: fontes financeiras (contas, carteiras), categorias, receitas, despesas, transferências, recorrências, cartões de crédito com faturas, parcelamentos fora do cartão, orçamento mensal, caixinhas, patrimônio líquido e um dashboard consolidado, com saldo calculado a partir do histórico e isolamento total dos dados de cada usuário.

> 🚧 Em desenvolvimento. Este README é atualizado a cada etapa.

## Stack

- C# / .NET 11, ASP.NET Core Web API (Controllers)
- Entity Framework Core 11 (Code First, Fluent API, migrations)
- SQL Server 2022 em Docker
- ASP.NET Core Identity (autenticação)
- FluentValidation, Serilog, OpenAPI + Scalar + Swagger UI
- xUnit, Testcontainers, WebApplicationFactory
- Frontend: React, TypeScript, Vite, Tailwind CSS e shadcn/ui ([README do frontend](frontend/README.md))

## Arquitetura

Clean Architecture simplificada. As dependências apontam sempre para dentro, em direção ao Domain.

```
src/
  PFM.Domain/          Entidades e regras de negócio (sem dependências)
  PFM.Application/     Casos de uso, DTOs, validadores e interfaces
  PFM.Infrastructure/  EF Core, migrations, Identity
  PFM.API/             Controllers, autenticação, tratamento de erros
tests/
  PFM.Tests/           Testes de domínio, aplicação e API
frontend/              Aplicação web (React), servida na mesma origem da API
```

## Decisões principais

- Dinheiro em `decimal` (`decimal(18,2)` no banco), apenas BRL.
- Saldo calculado pela soma das movimentações confirmadas, não armazenado.
- Ids `Guid` e filtro global por usuário para evitar acesso a dados de terceiros (BOLA/IDOR).
- Fontes, categorias e cartões são arquivados, nunca apagados; lançamentos são cancelados ou estornados, e compras no cartão, estornadas.
- Compra no cartão é despesa na data dela; pagar a fatura só tira dinheiro da fonte. A despesa nunca é contada duas vezes.
- Parcela fora do cartão só vira despesa quando é paga; até lá é um compromisso, e não aparece no resumo mensal. O orçamento só informa: nunca bloqueia uma despesa.
- Guardar dinheiro numa caixinha é uma transferência, não uma despesa: a soma de fontes e caixinhas não muda.

## Erros e formato da API

- Respostas de erro em `application/problem+json` (ProblemDetails), sem detalhes internos (tipo da exceção, pilha, SQL):

  | Situação | Status |
  |---|---|
  | dados inválidos (FluentValidation; ou corpo que não é JSON válido, tipo errado, enum inexistente) | `400` com os erros por campo, em português |
  | operação não permitida sobre um registro visível (ex.: alterar categoria global) | `403` |
  | registro inexistente ou de outro usuário (inclusive dono forjado: `OwnershipViolationException` ou `DbUpdateConcurrencyException`) | `404`, sem revelar qual dos dois |
  | nome duplicado (checagem do caso de uso, ou erro 2601/2627 nos índices únicos de nome de `FinancialSources`, `Categories` e `CreditCards`) | `409` |
  | edição simultânea de um registro com versão (`rowversion`: lançamentos, recorrências, cartões, parcelamentos, orçamentos, caixinhas e patrimônio registrado), duas operações ao mesmo tempo no mesmo cartão (inclusive a criação da mesma fatura, índice `IX_CardInvoices_CardId_CycleMonth`), segundo estorno do mesmo lançamento (índice `IX_Transactions_ReversalOfId`) ou geração simultânea da mesma ocorrência (índices `IX_RecurrenceOccurrences_RecurrenceId_ScheduledDate` e `IX_RecurrenceOccurrences_TransactionId`) ou o mesmo mês de orçamento criado ou fechado duas vezes (índices `IX_Budgets_UserId_Month`, `IX_BudgetItems_BudgetId_CategoryId` e `IX_BudgetClosures_BudgetId`) ou a mesma caixinha encerrada duas vezes (índice `IX_SavingsBoxClosures_SavingsBoxId`) ou duas correções simultâneas do mesmo patrimônio registrado (índice `IX_NetWorthCorrections_SnapshotId_Number`) | `409` |
  | regra de negócio (ex.: arquivar o que já está arquivado) | `422` com a mensagem da regra |
  | qualquer outro erro | `500` genérico com `traceId` |
- Índice único de outras tabelas continua `500`. A exceção é o cadastro simultâneo com o mesmo e-mail (índice de `AspNetUsers`): responde o `202` neutro de sempre, porque o `/register` nunca revela que um e-mail existe. A lista dos índices que viram `409` é conferida por teste contra o modelo do EF Core.
- `DbUpdateConcurrencyException`: em entidade sem versão (fontes e categorias, onde o único token é o `UserId`) a falha só acontece com dono forjado e vira `404`; em entidade com `rowversion` (lançamentos, recorrências, cartões, parcelamentos, orçamentos, caixinhas e patrimônio registrado) é edição simultânea de verdade e vira `409` ("recarregue e tente de novo").
- **Headers de segurança** em toda resposta de `/api`: `Cache-Control: no-store` (são dados financeiros), `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'` e `Referrer-Policy: no-referrer`. O header `Server` não é enviado.
- Enums trafegam como texto, no JSON (`"BankAccount"`, `"Expense"`) e na query string ou rota (`?kind=Expense`), sem diferenciar maiúsculas; número (`?kind=2`) ou valor inexistente dá `400` com `"Valor inválido."` no campo.
- Nenhum projeto (Domain, Application, Infrastructure, API) usa operações em lote (`ExecuteUpdate`/`ExecuteDelete`), SQL cru (`FromSql`/`ExecuteSql`/`SqlQuery`) nem `IgnoreQueryFilters()` fora das exceções abaixo: isso contornaria o isolamento por usuário, a proteção de dono e as validações do `SaveChanges`. Um teste de arquitetura lê o IL dos quatro projetos e falha se aparecer uma chamada nova, ou se uma exceção listada deixar de existir. **Exceções ao isolamento** (cada uma com testes próprios):
  - `AppUserManager.AccessFailedAsync` → `ExecuteUpdateAsync`: contagem atômica de tentativas erradas de login (`AspNetUsers` não tem filtro por usuário).
  - `AppDbContext.ParentsQuery` → `IgnoreQueryFilters`: validar a hierarquia de categorias só em operação de sistema (seed das globais); para o usuário, o filtro vale.

  Para incluir uma exceção nova: justificativa em `DataAccessArchitectureTests.AllowedExceptions`, testes do comportamento e esta lista.
- Fora do domínio, lançamento só é criado, editado, confirmado, cancelado ou estornado pelo `TransactionService` (outro teste de arquitetura confere pelo IL). As recorrências, o pagamento de fatura, o de parcela e as caixinhas usam os métodos `Prepare*` dele, para não duplicar regra de lançamento.


## Autenticação

Cookie de sessão com ASP.NET Core Identity, pensado para o front web no mesmo domínio (sem JWT), com e-mail confirmado e código por e-mail no login.

| Rota | Acesso | Resposta |
|---|---|---|
| `GET /api/v1/auth/csrf` | anônimo | `200 { token }` e cookie `__Host-pfm-csrf` |
| `POST /api/v1/auth/register` | anônimo + CSRF | `202` com mensagem neutra; envia o código de confirmação (não faz login) |
| `POST /api/v1/auth/confirm-email` | anônimo + CSRF | `{ email, code }` → `204`; falha: `400 "Código inválido ou expirado."` |
| `POST /api/v1/auth/confirm-email/resend` | anônimo + CSRF | `{ email }` → `202`, sempre a mesma resposta |
| `POST /api/v1/auth/login` | anônimo + CSRF | senha certa: `202` e código por e-mail (ou `204` em dispositivo confiável); e-mail não confirmado com senha certa: `403`; falha: `401 "E-mail ou senha inválidos."` |
| `POST /api/v1/auth/login/verify` | anônimo + CSRF | `{ code, rememberDevice }` → `204` e cookie `__Host-pfm`; falha: `401` |
| `POST /api/v1/auth/login/resend` | anônimo + CSRF | `202`; sem login pendente: `401` |
| `POST /api/v1/auth/password/forgot` | anônimo + CSRF | `{ email }` → `202`, sempre a mesma resposta; envia o token de recuperação se houver conta confirmada |
| `POST /api/v1/auth/password/reset` | anônimo + CSRF | `{ email, token, newPassword }` → `204` (não faz login); token inválido, vencido, já usado ou e-mail inexistente: `400 "Token inválido ou expirado."`; conta alterada ao mesmo tempo: `409` |
| `POST /api/v1/auth/password/change` | logado + CSRF | `{ currentPassword, newPassword }` → `204` e cookie renovado; senha atual errada: `400`; conta alterada ao mesmo tempo: `409` |
| `POST /api/v1/auth/logout` | logado + CSRF | `204`; se não conseguir revogar as outras sessões: `500` (a atual é encerrada mesmo assim) |
| `GET /api/v1/auth/me` | logado | `200 { id, email, name }` |

- **Fechado por padrão:** toda rota exige login, exceto as marcadas como anônimas (acima) e a documentação em Development. Sem login → `401`; sem permissão → `403`; nunca redireciona.
- **Códigos por e-mail:** 6 dígitos, gerados pelo próprio Identity (TOTP ligado ao `SecurityStamp`, sem tabela de códigos), válidos por poucos minutos. Errar o código conta para o bloqueio.
- **Cookies** (todos HttpOnly, Secure, SameSite=Strict, Path=/, sem Domain):
  - `__Host-pfm`: sessão de 30 minutos renovada com o uso; sem "lembrar de mim";
  - `__Host-pfm-2fa`: login pendente (senha certa, esperando o código), 5 minutos; deixa de valer se a senha mudar ou houver logout;
  - `__Host-pfm-device`: "confiar neste dispositivo" (`rememberDevice: true`), 30 dias sem pedir código.
- **CSRF:** todo `POST/PUT/PATCH/DELETE` exige o header `X-CSRF-TOKEN`. O token é ligado ao usuário, então o front deve chamar `GET /csrf` **ao abrir, depois do login (verify) e depois do logout**. Sem token válido → `400`.
- **Senha:** 8 a 128 caracteres, com maiúscula, minúscula, número e caractere especial, e fora das listas de senhas vazadas (abaixo). A regra é a mesma no cadastro, na recuperação e na troca.
- **Logout revoga todas as sessões:** troca o `SecurityStamp` do usuário, e os cookies são conferidos com o banco a cada requisição (`Authentication:SecurityStampValidationIntervalSeconds`, padrão `0`). Outras abas, outros dispositivos, cookies copiados e dispositivos confiáveis deixam de valer. Se a troca falhar, a sessão atual é encerrada mesmo assim e a resposta é `500` ("Não foi possível encerrar as outras sessões."), nunca um `204` enganoso.
- **Bloqueio:** 5 tentativas erradas (senha ou código) bloqueiam a conta por 15 minutos (a resposta continua genérica). A contagem é um único `UPDATE` atômico no banco (`AppUserManager`): tentativas em paralelo não se perdem.
- **Limite de requisições por IP** (seção `RateLimiting` do `appsettings.json`): login 5/minuto, cadastro 3/10 minutos, conferência de código 5/minuto, reenvio de código 3/10 minutos → `429`. O pedido de recuperação usa o limite do reenvio; a recuperação e a troca de senha, o da conferência de código.
- **Limite de reenvio por usuário** (`Authentication:CodeResend`, em memória): no mínimo 60 s entre envios e no máximo 5 por hora, separado para o código de confirmação, o de login, a recuperação de senha e o aviso de cadastro repetido (o `/register` com e-mail já existente também passa por ele). Acima do limite a resposta é a mesma (`202`) e nenhum e-mail sai; o código anterior continua valendo.
- **Tempo mínimo de resposta** (`Authentication:ResendConfirmationMinimumMilliseconds`, `RegisterMinimumMilliseconds` e `ForgotPasswordMinimumMilliseconds`, padrão 1000 cada): `confirm-email/resend`, `register` e `password/forgot` demoram o mesmo com ou sem envio de e-mail, para o tempo de resposta não revelar contas. O SMTP não entra nessa conta: a requisição só grava a mensagem na Outbox.
- **Respostas genéricas:** o cliente nunca descobre se um e-mail existe. Cadastro com e-mail já confirmado responde igual e avisa o dono por e-mail. O motivo real vai para o log, que nunca registra senha, código nem e-mail (só o Id do usuário ou um hash do e-mail).
- **Hash do e-mail nos logs:** HMAC-SHA256 com a chave secreta `Logging:EmailHashKey` (mínimo 32 caracteres; User Secrets em desenvolvimento, variável `Logging__EmailHashKey` em produção). Sem a chave a API não sobe; e quem não tem a chave não consegue reverter o hash testando e-mails conhecidos.
- **E-mail:** SMTP com MailKit (seção `Email`), validado na inicialização: `From` (endereço válido) e `Smtp:Host` obrigatórios, porta 1–65535, `Smtp:TimeoutSeconds` (padrão 15) e, fora de Development, `Security` só `StartTls` ou `SslOnConnect` (as que aceitam seguir sem TLS são recusadas). Em desenvolvimento vai para o Mailpit. O envio é feito em segundo plano (ver "Outbox de e-mails").

### Recuperação e troca de senha

**Recuperação** (esqueci a senha):

1. `password/forgot` responde sempre igual. Só uma conta com e-mail **confirmado** recebe o e-mail; a pendente usa o reenvio da confirmação.
2. O e-mail traz um token longo do Identity, protegido pelo Data Protection, que vale por 30 minutos a partir do envio. Ainda não há front, então ele vem para copiar e colar; o link entra junto com o front.
3. `password/reset` grava a senha nova, confere a política e as senhas vazadas, e zera o bloqueio por tentativas. O token é ligado ao `SecurityStamp`, que muda junto com a senha: por isso só funciona **uma vez**, e qualquer outro token pendente da conta também cai. Duas requisições ao mesmo tempo com o mesmo token: só uma troca a senha.
4. O pedido só vale para o estado de segurança em que a conta estava quando ele foi feito. Se a senha mudar (ou houver logout) antes do envio ou de uma nova tentativa, a mensagem é descartada, e nenhum token novo é gerado. Se a mudança acontecer durante o envio, o token entregue já sai inválido.

**Troca** (logado): exige a senha atual. Errar a senha atual conta para o bloqueio, como no login, e a senha nova precisa ser diferente.

**Sessões depois de trocar a senha:**

| | Recuperação | Troca logado |
|---|---|---|
| Sessão que fez o pedido | não existe: é preciso fazer login | **continua**, com o cookie renovado na resposta (os anteriores deixam de valer) |
| Todas as outras sessões | encerradas | encerradas |
| Dispositivos confiáveis | todos deixam de valer | todos deixam de valer, inclusive o atual |

A senha, o novo `SecurityStamp` e o aviso "sua senha foi alterada" são gravados no mesmo `SaveChanges`: ou tudo, ou nada. Depois da troca, o front deve buscar um token novo em `GET /csrf`. O log registra só o Id do usuário e o resultado, nunca senha ou token.

### Senhas vazadas

A senha nova (cadastro, recuperação e troca) é conferida no [Have I Been Pwned](https://haveibeenpwned.com/API/v3#PwnedPasswords) com *k-anonymity*: a API envia só os **5 primeiros caracteres do SHA-1** e compara o resto localmente. A senha e o hash completo nunca saem do servidor, e o pedido usa *padding* para o tamanho da resposta não dar pistas. Senha encontrada é recusada com `400`.

**Se o serviço estiver fora do ar** (erro, resposta inválida ou mais de `Authentication:BreachedPasswords:TimeoutSeconds`, padrão 3 s), a senha é **aceita** e fica um aviso no log. É de propósito: um serviço de terceiros não pode impedir alguém de recuperar a conta, e a política de senha continua valendo. O login nunca faz essa consulta. Em produção, o servidor precisa alcançar `api.pwnedpasswords.com` por HTTPS.

### Outbox de e-mails

Nenhuma requisição espera o SMTP. A mensagem é gravada na tabela `EmailOutbox` no **mesmo `SaveChanges`** da operação (não existe usuário cadastrado sem o e-mail registrado, nem o contrário), e um `BackgroundService` envia.

- **O que fica gravado:** destinatário, tipo do e-mail e situação; na recuperação de senha e no código de login, também o SHA-256 do `SecurityStamp` no momento do pedido (`SecurityVersion`), para reconhecer se a conta mudou. **Código e token nunca são gravados**: são gerados na hora do envio.
- **Estados:** `Pending` (esperando) → `Processing` (um worker reservou) → `Sent` ou `Failed` (finais). Falha temporária volta para `Pending`.
- **Novas tentativas:** até 8, com espera que dobra de 30 s até 30 min. Recusa definitiva do servidor (ex.: endereço inexistente) vai direto para `Failed`. E-mail que perdeu a utilidade também: o código de login vence em 5 minutos, e o de recuperação, em 30; os dois também são descartados assim que o `SecurityStamp` mudar (`LastError` = `NotApplicable`).
- **Queda no meio do envio:** a reserva vale por 5 minutos. Se o processo cair, a mensagem volta a ser enviada quando o prazo acaba, sem ação manual.
- **Concorrência:** a reserva é conferida por `rowversion`. Se dois workers disputarem a mesma mensagem, o banco só aceita um.
- **Retenção:** `Sent` e `Failed` são apagadas 7 dias depois de finalizadas; pendentes, nunca. Apagar o usuário apaga as mensagens dele.
- **Entrega "pelo menos uma vez":** se o SMTP aceitar o e-mail e o banco cair antes de gravar isso, ele é enviado de novo. O SMTP não tem como evitar; o `Message-ID` fixo ajuda o provedor a descartar a cópia.
- **Acompanhamento:** o log traz tipo, Id do usuário, Id da mensagem, tentativa e a categoria do erro, sem endereço nem conteúdo. Falha definitiva sai como `Error`. Para ver o que está parado: `SELECT Purpose, Status, Attempts, NextAttemptAt, LastError FROM EmailOutbox WHERE Status <> 'Sent'`.

Configuração (seção `Email:Outbox`, conferida na inicialização): `PollingIntervalSeconds` 5, `BatchSize` 10, `MaxAttempts` 8, `RetryBaseSeconds` 30, `RetryMaxSeconds` 1800, `LeaseSeconds` 300, `RetentionDays` 7. A requisição acorda o worker, então o intervalo só importa para as novas tentativas.

### Testando no Swagger (Development)

Rode `docker compose up -d` (SQL Server + Mailpit) e a API pelo perfil `https`. Os e-mails aparecem em http://127.0.0.1:8025.

1. `GET /api/v1/auth/csrf` → copie o `token` → **Authorize** → cole em `csrf`.
2. `POST /register` → veja o código no Mailpit → `POST /confirm-email` com `{ email, code }`.
3. `POST /login` → `202` → veja o novo código no Mailpit → `POST /login/verify` com `{ code, rememberDevice }` → `204`.
4. Pegue um novo token em `GET /csrf` e cole de novo no **Authorize** (o token muda depois do login).
5. `GET /me` → `200`; `POST /logout` → `204`; `GET /me` → `401`.

## Fontes financeiras

Contas bancárias, carteira, vales etc. do usuário logado. Todas as rotas exigem login; as que alteram dados exigem também o header `X-CSRF-TOKEN`.

| Rota | Resposta |
|---|---|
| `GET /api/v1/financial-sources` | `200` com as fontes ativas, em ordem de nome; `?includeArchived=true` inclui as arquivadas |
| `GET /api/v1/financial-sources/{id}` | `200`; inexistente ou de outro usuário: `404` |
| `GET /api/v1/financial-sources/{id}/balance?date=AAAA-MM-DD` | `200` com `{ sourceId, date, balance }`: saldo ao fim do dia (sem `date`: hoje, no horário de Brasília) |
| `POST /api/v1/financial-sources` | `{ name, type }` → `201` com `Location` e a fonte criada |
| `PATCH /api/v1/financial-sources/{id}` | `{ name }` → `200` com a fonte atualizada (o tipo não muda) |
| `POST /api/v1/financial-sources/{id}/archive` | `204`; já arquivada: `422` |
| `POST /api/v1/financial-sources/{id}/unarchive` | `204`; não arquivada: `422`; nome em uso por outra fonte ativa: `409` |

- `type`: `BankAccount`, `Cash`, `MealVoucher` (VR), `FoodVoucher` (VA), `TransportVoucher` (VT) ou `Other`. Definido na criação, não muda.
- Nome obrigatório, até 100 caracteres (sem espaços nas pontas), único entre as fontes **ativas** do usuário, sem diferenciar maiúsculas → `409`. As caixinhas ativas dividem os mesmos nomes. Arquivar libera o nome: uma fonte nova pode usá-lo, e reativar a antiga com o nome em uso por outra ativa dá `409` (renomeie antes). O índice único do banco é filtrado (`ArchivedAt IS NULL`) e segura também requisições simultâneas.
- Caixinhas não aparecem nestas rotas, nem podem ser usadas como fonte nas outras: têm rotas próprias (ver "Caixinhas e reservas").
- Não há `DELETE`: fontes são arquivadas e podem ser reativadas. Arquivar preserva o histórico (nada é apagado ou alterado além de `archivedAt`), e a fonte arquivada continua consultável e pode ser renomeada.
- Fonte arquivada não recebe movimentações novas (`FinancialSource.IsUsableForNewEntries()`, no domínio). Cancelar e estornar lançamentos dela continuam permitidos; confirmar previsto, não.
- **Saldo** (`balance`, em toda resposta de fonte, e a rota `/balance`): não é armazenado, é somado no banco a cada consulta. Só lançamentos confirmados entram: receita e ajuste somam; despesa e transferência subtraem na origem; transferência soma no destino; pagamento de fatura subtrai na fonte que pagou (a compra no cartão não mexe em saldo nenhum); o estorno inverte o sinal. Pode ser negativo, e a fonte arquivada mantém o saldo. Data futura dá o saldo de hoje (previsto não entra).

## Categorias

Categorias de receita (`Income`) e despesa (`Expense`), em no máximo dois níveis (principal e subcategoria). O usuário vê as próprias e as **globais** (padrão do sistema, `isGlobal: true`, somente leitura). Todas as rotas exigem login; as que alteram dados exigem também o header `X-CSRF-TOKEN`.

| Rota | Resposta |
|---|---|
| `GET /api/v1/categories` | `200` com a árvore: principais (do usuário e globais) com as subcategorias do usuário em `subcategories`, em ordem de nome; `?kind=Income\|Expense` filtra; `?includeArchived=true` inclui as arquivadas |
| `GET /api/v1/categories/{id}` | `200` (principal com as subcategorias); inexistente ou de outro usuário: `404` |
| `POST /api/v1/categories` | principal: `{ name, kind }`; subcategoria: `{ name, parentId }` (`kind` opcional) → `201` com `Location` |
| `PATCH /api/v1/categories/{id}` | `{ name }` → `200` com a categoria atualizada |
| `POST /api/v1/categories/{id}/archive` | `204`; já arquivada: `422` |
| `POST /api/v1/categories/{id}/unarchive` | `204`; não arquivada: `422` |

- **Subcategoria:** a principal pode ser do usuário ou global; herda o tipo da principal (`kind` diferente → `400`); principal arquivada ou terceiro nível → `422`.
- **Globais:** renomear, arquivar ou reativar → `403`. Elas aceitam subcategorias do usuário.
- **Nome único** (até 100 caracteres, sem diferenciar maiúsculas, inclusive arquivadas) → `409`:
  - principal: entre as principais do mesmo tipo do usuário **e as globais** (ex.: criar "alimentação" de despesa);
  - subcategoria: entre as irmãs na mesma principal.
- Tipo e principal não mudam depois da criação. Não há `DELETE`: categorias são arquivadas. Arquivar uma principal esconde as subcategorias dela da listagem padrão (sem alterá-las).

## Lançamentos

Receitas, despesas, transferências e ajustes de saldo do usuário logado. Todas as rotas exigem login; as que alteram dados exigem também o header `X-CSRF-TOKEN`. Lançamento de outro usuário dá `404` em todas as rotas.

| Rota | Resposta |
|---|---|
| `GET /api/v1/transactions?from=&to=` | `200` paginado (`items`, `page`, `pageSize`, `totalCount`), do mais recente para o mais antigo. Período obrigatório, até 366 dias. Filtros: `sourceId` (origem ou destino), `categoryId` (a principal inclui as subcategorias), `type`, `status`, `page`, `pageSize` (até 100) |
| `GET /api/v1/transactions/{id}` | `200` |
| `POST /api/v1/transactions` | `{ type, amount, date, description?, sourceId, destinationSourceId?, categoryId?, pending? }` → `201` com `Location` |
| `PATCH /api/v1/transactions/{id}` | só os campos enviados (`description: ""` apaga) → `200` |
| `POST /api/v1/transactions/{id}/confirm` | previsto → confirmado, `200` |
| `POST /api/v1/transactions/{id}/cancel` | previsto → cancelado, `200` |
| `POST /api/v1/transactions/{id}/reverse` | `{ date?, description? }` (opcional) → `201` com o estorno |

- **Tipos:** `Income` e `Expense` exigem categoria do mesmo tipo (sua ou global, ativa); `Transfer` exige `destinationSourceId` (diferente da origem) e não tem categoria; `Adjustment` (saldo inicial ou acerto com o extrato) não tem categoria e pode ser negativo. `CardPayment` (pagamento de fatura) aparece aqui, com `cardInvoiceId`, mas só é criado pela rota da fatura (`400` no `POST /transactions`); não tem categoria, e estorná-lo devolve o saldo e a dívida da fatura.
- **Valor** em reais, com até 2 casas decimais, entre -999.999.999.999,99 e 999.999.999.999,99; maior que zero (o ajuste pode ser negativo, só não pode ser zero). Fora disso, `400` com a mensagem do campo (nunca `500`, nem para `decimal.MinValue`). **Data** no formato `AAAA-MM-DD`; "hoje" é calculado no horário de Brasília.
- **Situação:** nasce `Confirmed`; com `pending: true`, `Pending` (previsto). Data futura só como previsto, e ele só é confirmado quando a data chega (altere a data se pagou antes). Só o confirmado entra no saldo.
- **Editar:** previsto muda valor, data, descrição, fontes e categoria (o tipo nunca muda); confirmado muda só descrição e categoria; cancelado não muda.
- **Cancelar** vale para o previsto. **Estornar** vale para o confirmado: cria um lançamento inverso, ligado ao original (`reversalOfId`), com data entre a do original e hoje; cada lançamento é estornado uma vez só, e estorno não se estorna. Nada é apagado; não há `DELETE`.
- **Fonte ou categoria arquivada:** não recebe lançamento novo, não confirma previsto e não pode ser escolhida numa edição; cancelar, estornar e mudar só a descrição (de previsto ou confirmado) continuam permitidos. Qualquer alteração financeira de um previsto (valor, data, fontes, categoria) revalida tudo, inclusive a fonte e a categoria que ele já tinha.
- **Edição simultânea** do mesmo lançamento (ou dois estornos ao mesmo tempo): a segunda gravação dá `409` ("recarregue e tente de novo").
- **No banco:** FK composta garante que lançamento e fonte têm o mesmo dono; check constraints garantem o formato de cada tipo e situação; índice único em `ReversalOfId` garante um estorno por lançamento.

## Resumo mensal

`GET /api/v1/reports/monthly-summary?year=2026&month=12` → `200`, só leitura, com o usuário da sessão (nunca de um parâmetro). `year` (1 a 9999) e `month` (1 a 12) são obrigatórios; fora disso, `400` com a mensagem do campo.

- **Mês** pela data do lançamento (`date`), com todas as fontes consolidadas (não há filtro por fonte).
- **Só receitas e despesas.** Transferências, ajustes e pagamentos de fatura não são receita nem despesa e ficam de fora; cancelados também.
- **Realizado** (`realized`): confirmados; `result` = receitas − despesas (não é o saldo das fontes). **Previsto** (`pending`): aparece à parte e não entra no realizado nem no resultado.
- **Estorno** conta no mês da própria data, com efeito inverso; o original continua no mês dele. Por isso, um estorno de outro mês pode deixar uma categoria ou um total do mês negativo.
- **Cartão:** a compra entra inteira em despesas, no mês e na categoria dela, mesmo parcelada; o estorno abate no mês do estorno. Pagar a fatura não muda o resumo.
- **Categorias** em árvore (`categories.income` e `categories.expenses`), com o nome atual: `realizedDirectAmount`/`pendingDirectAmount` são o que foi lançado nela, e `realizedTotalAmount`/`pendingTotalAmount` somam as subcategorias. Os totais gerais vêm só dos valores diretos, uma vez cada. Aparecem as categorias ativas (mesmo zeradas) e as arquivadas com movimento no mês; uma principal arquivada sem movimento aparece só como nó da subcategoria que precisa ser mostrada (`isArchived` indica).
- As somas ficam num lugar só (`CategoryMovements`), usado também pelos relatórios de despesas: os dois sempre batem.
- Calculado a cada consulta: quatro consultas sem rastreamento (somas agrupadas no SQL Server de lançamentos, compras no cartão e estornos de compra, e categorias visíveis), sem tabela de resumo e sem saldo armazenado.

## Relatórios de despesas

Dados prontos para os gráficos do front (pizza, rosca, barras e linhas), só leitura. Contam as **despesas realizadas** com as mesmas regras do resumo mensal: cada mês é igual ao `realized.expenses` dele. Períodos em meses (`AAAA-MM`, inclusive), até o mês atual e com no máximo 60 meses.

| Rota | Resposta |
|---|---|
| `GET /api/v1/reports/expenses?months=6` ou `?from=2026-01&to=2026-04` | `200`: total, evolução mensal, indicadores e categorias (total, participação e série mensal). `categoryId` restringe a uma categoria (a principal inclui as subcategorias); de outro usuário: `404`; de receita: `422` |
| `GET /api/v1/reports/expenses/comparison?from=&to=&baseFrom=&baseTo=` | `200`: o período contra a base, no total e por categoria, com o maior aumento e a maior redução. Sem `from` e `to`: o mês atual. Sem `baseFrom` e `baseTo`: o período anterior com a mesma quantidade de meses |

- **Mês sem movimento** aparece com zero. O **mês atual** vem com `isPartial: true`, porque ainda não terminou.
- **Variação:** em reais e em percentual (`percent: null` quando o valor de partida é zero ou negativo). Percentuais e médias com 2 casas.
- **Participação** (`share`): sobre a soma das categorias principais com gasto positivo; `null` na que só teve estorno ou nada.
- **Indicadores** só com os meses terminados, inclusive os zerados: média, maior e menor mês, e tendência (média da primeira metade dos meses contra a da segunda; com quantidade ímpar, o do meio fica de fora).
- **Durações diferentes** (`sameDuration: false`, por quantidade de meses ou porque só um dos períodos tem o mês atual): compare por `monthlyAverageChange`.
- Quatro consultas agrupadas no banco por relatório (sete na comparação), qualquer que seja a quantidade de meses ou categorias.

## Recorrências

Receitas e despesas que se repetem (salário, aluguel, assinaturas). Cada data da regra vira um **lançamento previsto comum**, criado pelo mesmo caminho do `POST /transactions`; confirmar, cancelar e editar usam o fluxo de lançamentos. Todas as rotas exigem login (e `X-CSRF-TOKEN` nas que alteram dados); recorrência ou ocorrência de outro usuário dá `404`.

| Rota | Resposta |
|---|---|
| `GET /api/v1/recurrences?status=` | `200`, lista (`Active`, `Paused`, `Ended`) |
| `GET /api/v1/recurrences/{id}` | `200` |
| `POST /api/v1/recurrences` | `{ type, amount, description?, sourceId, categoryId, frequency, startDate, endDate? }` → `201`, já com as ocorrências geradas |
| `PATCH /api/v1/recurrences/{id}` | só os campos enviados (`removeEndDate: true` tira a data final; `applyToPending: true` leva a mudança às previstas elegíveis) → `200` |
| `POST /api/v1/recurrences/{id}/pause` · `/end` | `{ cancelPending? }` (opcional) → `200` |
| `POST /api/v1/recurrences/{id}/resume` | `200` |
| `POST /api/v1/recurrences/generate` | `200` `{ generated, blocked[] }`: mantém a janela de todas as recorrências ativas (o front chama ao abrir) |
| `GET /api/v1/recurrences/{id}/occurrences?from=&to=` | `200`, por data programada, com o lançamento de cada uma |
| `GET` · `PATCH /api/v1/recurrences/{id}/occurrences/{occurrenceId}` | `PATCH` edita o previsto (`amount`, `date`, `description`, `sourceId`, `categoryId`): mudar `date` antecipa ou adia |
| `POST .../occurrences/{occurrenceId}/confirm` · `/cancel` · `/skip` | `200` (ignorar cancela o previsto e marca a ocorrência) |
| `POST /api/v1/recurrences/{id}/skips` | `{ date }` → `201`: ignora uma data futura antes de ela ser gerada |

- **Depósito em caixinha:** é uma recorrência do tipo `Transfer`, criada em `/savings-boxes/{id}/recurring-deposits` e gerida por estas rotas. Vem com `savingsBoxId` e sem categoria.
- **Tipos e frequências:** nesta rota, só `Income` ou `Expense` (categoria do mesmo tipo, sua ou global, ativa); `Daily`, `Weekly`, `Monthly`, `Yearly`, sempre contadas a partir da data inicial (dia 31 vira o último dia dos meses curtos; 29/02 vira 28/02 nos anos não bissextos, sem "andar" nos meses seguintes).
- **Janela:** cada geração cria as atrasadas desde a data inicial válida (até 1 ano no passado, respeitando pausas e data final) e as próximas até hoje + 29 dias, como previstas. Atrasada continua prevista até o usuário confirmar. Cada data tem no máximo uma ocorrência (índice único), e uma data já processada nunca é gerada de novo, nem depois de ignorada ou cancelada.
- **Datas:** a ocorrência guarda a data programada (fixa); o lançamento tem a data financeira (`date`), que é a que o saldo e o resumo mensal usam. Confirmar não muda a data; a tabela de lançamentos não ganhou colunas.
- **Previstas já geradas nunca mudam sozinhas.** Só com `applyToPending` (editar) ou `cancelPending` (pausar/encerrar), e só as elegíveis: ainda previstas, com data programada a partir de hoje e sem edição individual (o lançamento está como a regra o gerou).
- **Mudar a frequência ou a data inicial** exige nova data inicial a partir de hoje; a geração recomeça dela.
- **Pausa:** o período pausado não é gerado; ao reativar, recomeça no dia da reativação. **Encerrar** é definitivo.
- **Fonte ou categoria arquivada:** a geração pula a recorrência sem avançar, e o `generate` avisa em `blocked`; nada é pausado automaticamente. Ao desarquivar, a próxima geração recupera o que faltou. Pausar ou encerrar com vencidas a gerar, ou reativar, enquanto a geração está bloqueada dá `422` e não muda nada (situação, cursor, ocorrências e lançamentos).
- **Atomicidade e concorrência:** criar, editar, reativar e cada recorrência do `generate` gravam tudo num único `SaveChanges` (lançamentos, ocorrências e cursor): ou tudo, ou nada. No `generate`, cada recorrência roda num escopo novo; se outra geração gravou antes, tenta uma única vez mais num escopo novo e, se falhar de novo, responde `409` (nunca sucesso sem gravar).
- **No banco:** tabelas `Recurrences` e `RecurrenceOccurrences`; FKs compostas garantem o mesmo dono para recorrência, fonte, ocorrência e lançamento; `rowversion` na recorrência.

## Cartões de crédito e faturas

Cartões, compras à vista e parceladas, limite, faturas e pagamentos. Todas as rotas exigem login (e `X-CSRF-TOKEN` nas que alteram dados); cartão, compra ou fatura de outro usuário, ou de outro cartão, dá `404`.

| Rota (sob `/api/v1/credit-cards`) | Resposta |
|---|---|
| `GET /?includeArchived=` · `GET /{id}` | `200`, com `usedLimit`, `availableLimit` e as datas do ciclo atual |
| `POST /` | `{ name, limit, closingDay, dueDay }` → `201` |
| `PATCH /{id}` | só os campos enviados → `200` |
| `POST /{id}/archive` · `/unarchive` | `204` |
| `GET /{id}/purchases?from=&to=&page=&pageSize=` · `GET /{id}/purchases/{purchaseId}` | `200`; período obrigatório na lista, até 366 dias |
| `POST /{id}/purchases` | `{ description, totalAmount, date, categoryId, installments? }` → `201`, com as parcelas e as faturas delas |
| `PATCH /{id}/purchases/{purchaseId}` | `{ description?, categoryId? }` → `200`; valor, data e parcelas se corrigem com estorno |
| `POST /{id}/purchases/{purchaseId}/refunds` | `{ amount?, date?, description? }` → `201`; sem `amount`, estorna tudo o que falta (cancelamento) |
| `GET /{id}/invoices` | `200`, da mais antiga para a mais nova: as que têm movimento ou crédito e, sempre, a do ciclo atual |
| `GET /{id}/invoices/{invoiceId}` | `200`, com parcelas, estornos e pagamentos |
| `POST /{id}/invoices/{invoiceId}/payments` | `{ sourceId, amount, date?, description? }` → `201` com o lançamento criado |

**O que cada operação muda:**

| Operação | Despesa do mês | Saldo da fonte | Limite disponível |
|---|---|---|---|
| Compra (à vista ou parcelada) | sobe o valor total, no mês da compra | não muda | desce o valor total |
| Pagamento de fatura | não muda | desce | sobe |
| Estorno do pagamento (`POST /transactions/{id}/reverse`) | não muda | sobe | desce |
| Estorno da compra | desce, no mês do estorno | não muda | sobe |

- **Fatura:** vai do fechamento anterior até a véspera do próximo; compra no dia do fechamento entra na seguinte. Dias de 1 a 31 (o mês que não tem o dia usa o último). Vence no mês do fechamento se o dia de vencimento for maior que o de fechamento; senão, no mês seguinte.
- **Ciclo atual sem movimento:** a fatura aparece na lista calculada na hora, com as datas do ciclo, o crédito que vier da anterior e `id: null`, porque ainda não foi gravada (a consulta não grava nada). Ela ganha `id` quando a primeira operação do ciclo a cria.
- **Situação**, calculada pela data e pelo que falta pagar: `Upcoming` (futura), `Open` (aberta), `Closed` (fechada, a pagar), `Overdue` (passou do vencimento) e `Paid`. Atraso só é indicado: não há cálculo de juros nem bloqueio de compra.
- **Parcelas:** de 1 a 48, a primeira na fatura da compra e as outras nas seguintes; os centavos que sobram da divisão ficam na primeira.
- **Limite:** a compra parcelada ocupa o total de uma vez. Compra acima do disponível dá `422`. O limite pode ser reduzido abaixo do utilizado; isso só bloqueia compras novas.
- **Data da compra:** até 1 ano no passado (mesmo que a fatura já esteja fechada ou paga, que volta a ter valor a pagar), nunca no futuro.
- **Pagamento:** total ou parcial, com qualquer fonte ativa, inclusive antecipado na fatura aberta; nunca acima do que falta, nem em fatura futura. O que não foi pago continua na mesma fatura.
- **Estorno de compra:** até o valor da compra, vira crédito na fatura da data do estorno; as parcelas continuam como estão. Crédito que sobra passa para as faturas seguintes, e `availableLimit` pode passar do limite.
- **Mudar os dias** vale a partir do próximo ciclo: a fatura atual e as anteriores não mudam, e as futuras que já têm parcelas são reagendadas.
- **Cartão arquivado** não recebe compras, mas aceita pagamento e estorno. O nome é único entre os ativos (`409`).
- **Nada calculado é gravado:** limite utilizado, valores e situação da fatura vêm da soma de parcelas, estornos e pagamentos a cada consulta.
- **Concorrência:** compra, estorno de compra, pagamento e estorno de pagamento atualizam a versão do cartão (`rowversion`) na mesma gravação. De duas operações ao mesmo tempo no mesmo cartão, a segunda dá `409` e não grava nada, então uma compra nunca usa um limite que outra operação acabou de ocupar, nem a fatura é paga duas vezes. Estornar um pagamento não depende do limite: se ele já foi usado, o disponível fica negativo e só bloqueia compras novas. Cada operação é um único `SaveChanges`: ou tudo, ou nada.
- **No banco:** tabelas `CreditCards`, `CardInvoices`, `CardPurchases`, `CardInstallments` e `CardRefunds`, e a coluna `Transactions.CardInvoiceId`. FKs compostas garantem o mesmo dono e o mesmo cartão; índice único garante uma fatura por ciclo; o `SaveChanges` recusa compra cujas parcelas não somam o total e alteração de valores já gravados.

## Parcelamentos fora do cartão

Compromissos parcelados em loja, boleto, curso ou empréstimo. Todas as rotas exigem login (e `X-CSRF-TOKEN` nas que alteram dados); de outro usuário dá `404`. Prefixo: `/api/v1/installment-plans`.

| Rota | Corpo e resposta |
|---|---|
| `GET ?status=Active\|Settled\|Ended` | `200`, com os valores de cada compromisso |
| `GET /summary?month=AAAA-MM` | `200`: totais, o mês, atrasadas e os 10 próximos vencimentos |
| `GET /{id}` | `200`, com parcelas, pagamentos (inclusive estornados) e alterações |
| `POST` | `{ description, totalAmount, installments, firstDueDate, categoryId, sourceId, paidInstallments?, notes? }` → `201` |
| `PATCH /{id}` | `{ description?, notes?, categoryId?, sourceId? }` → `200`; fonte e categoria valem para os próximos pagamentos |
| `PATCH /{id}/installments` | `{ installments: [{ number, amount?, dueDate? }] }` → `200`, com `affectedInstallments`; ou todas mudam, ou nenhuma |
| `POST /{id}/installments/{number}/pay` | `{ sourceId?, date?, description? }` → `201`, com a despesa criada em `transactionId` |
| `POST /{id}/installments/{number}/cancel` | `200` |
| `POST /{id}/pay-off` | `{ amount?, sourceId?, date?, description? }` → `201`: quita tudo o que está em aberto |
| `POST /{id}/end` | `200`: cancela tudo o que está em aberto |

| Operação | Despesas | Saldo da fonte | Restante do compromisso |
|---|---|---|---|
| Cadastrar | não muda | não muda | nasce com o total, menos as já pagas |
| Pagar parcela | sobe, no mês do pagamento | desce | desce |
| Quitar | sobe o valor pago | desce o valor pago | vai a zero |
| Estornar o pagamento | desce, no mês do estorno | sobe | volta |
| Alterar, cancelar, encerrar | não muda | não muda | acompanha as parcelas |

- **Parcelas:** de 1 a 48, uma por mês a partir do primeiro vencimento (de 48 meses atrás a 1 ano à frente). O mês que não tem o dia usa o último, e o seguinte volta ao dia original. Os centavos que sobram ficam na primeira.
- **Já começado:** `paidInstallments` marca as primeiras como pagas antes do PFM (`paidBeforeTracking`). Não criam lançamento nem mexem em saldo ou despesa, e aparecem à parte nos totais.
- **Situação da parcela:** `Pending`, `Overdue` (em aberto com vencimento antes de hoje), `Paid` ou `Canceled`, sempre calculada. Do compromisso: `Active`, `Settled` ou `Ended` (sem nada em aberto e com alguma cancelada).
- **Pagamento** é do valor da parcela, em qualquer data até hoje. Juros ou multa por atraso entram como outra despesa.
- **Quitação:** uma despesa só, do valor realmente pago, até o restante; a diferença fica como `discount`.
- **Estorno:** pela rota de lançamentos (`POST /transactions/{id}/reverse`). Reabre só as parcelas que aquele lançamento pagou: o estorno da quitação não mexe nas pagas antes, uma a uma.
- **Alterar** só parcela em aberto, com vencimento novo de hoje em diante. O total atual acompanha; `original` e cada alteração ficam guardados.
- **No resumo**, `total` (compromisso), `month.due` (vence no mês) e `month.paid` (despesa paga no mês, menos estornos) são medidas diferentes e não se somam.
- **Concorrência:** toda operação atualiza a versão do compromisso (`rowversion`) na mesma gravação, inclusive o estorno do pagamento. De duas ao mesmo tempo, a segunda dá `409` e não grava nada.
- **No banco:** tabelas `InstallmentPlans`, `PlanInstallments`, `InstallmentPayments` e `InstallmentChanges`, com FKs compostas para garantir o mesmo dono. O `SaveChanges` recusa parcelas que não somam o total e qualquer alteração no histórico.

## Orçamento mensal

Limites por categoria de despesa, em percentual da renda ou valor fixo, comparados com o realizado. Prefixo: `/api/v1/budgets/{AAAA-MM}`; mês sem orçamento dá `404`.

| Rota | Corpo e resposta |
|---|---|
| `GET` | `200`: renda, totais e, por categoria, limite, realizado, restante, percentual consumido e situação |
| `PUT` | `{ items: [{ categoryId, percent? ou amount? }] }` → `200`; troca a distribuição inteira (cria o orçamento, se não existe) |
| `POST /copy` | `{ from? }` → `201`: copia os limites de outro mês (padrão: o anterior), sem as categorias arquivadas (`skippedCategories`) |
| `POST /fix-income` e `/release-income` | `200`: preserva a renda confirmada até agora, ou volta a acompanhar |
| `POST /close` e `/reopen` | `200`: congela renda e limites de um mês terminado, ou reabre |
| `GET /closures` | `200`: histórico de fechamentos, com o que cada um congelou |

- **Renda:** receitas confirmadas no mês, menos os estornos. Transferência, ajuste e previsto não entram. O recebido em VR, VA e VT fica fora (`benefits`), porque não é dinheiro livre; `income.sources` mostra a origem, fonte a fonte.
- **Realizado:** as despesas do resumo mensal, inclusive as pagas com benefícios (parte em `realizedWithBenefits`). Compra no cartão conta no mês dela; pagar a fatura não conta. `realized` + `realizedWithoutBudget` é o total de despesas do mês.
- **À parte, sem consumir o limite:** `pending` (lançamentos previstos) e `installmentsDue` (parcelas em aberto que vencem no mês).
- **Limites:** os percentuais somam até 100%, e o que sobra aparece em `unallocatedPercent`. O percentual é arredondado para baixo, no centavo. O limite da principal inclui as subcategorias, e por isso as duas não podem ter limite no mesmo mês (`422`).
- **Situação:** `WithinLimit` (abaixo de 80%), `Warning` (de 80% até 100%), `Reached` (100%), `Exceeded` (acima) e `NoIncome` (limite percentual num mês sem renda).
- **Fechamento** é sempre uma ação do usuário: o fim do mês não congela nada, e lançamento retroativo continua mudando renda e limites. Depois de fechado, só o realizado acompanha os lançamentos. A renda aparece com `isFixed: true` e `fixedAt` igual a `closedAt`, mesmo sem ter sido fixada antes. Reabrir preserva o fechamento anterior no histórico.
- **Nada se repete sozinho**, e consultar não grava nada. Dá para planejar até 12 meses à frente.
- **No banco:** tabelas `Budgets` (uma linha por usuário e mês), `BudgetItems`, `BudgetClosures` (no máximo um em vigor) e `BudgetClosureItems`. Duas alterações simultâneas: a segunda dá `409`.

## Caixinhas e reservas

Dinheiro separado para uma reserva, um objetivo ou uma compra, com meta e prazo opcionais. Prefixo: `/api/v1/savings-boxes`. Todas as rotas exigem login (e `X-CSRF-TOKEN` nas que alteram dados); de outro usuário dá `404`.

| Rota | Corpo e resposta |
|---|---|
| `GET ?includeClosed=` · `GET /{id}` | `200`, com `balance` e, se houver meta, `goal` (percentual, quanto falta e se foi atingida) |
| `POST` | `{ name, purpose?, targetAmount?, deadline?, linkedSourceId?, initialBalance?, initialBalanceSourceId?, initialBalanceOutsideSources?, initialBalanceDate? }` → `201` |
| `PATCH /{id}` | `{ name?, purpose?, targetAmount?, removeTarget?, deadline?, removeDeadline? }` → `200`; o saldo e o vínculo não mudam por aqui |
| `POST /{id}/deposits` | `{ amount, sourceId?, date?, description? }` → `201` |
| `POST /{id}/withdrawals` | `{ amount?, sourceId?, date?, description? }` → `201`; sem `amount`, retira tudo |
| `POST /{id}/transfers` | `{ destinationBoxId, amount?, date?, description? }` → `201`; sem `amount`, transfere tudo |
| `GET /{id}/movements?from=&to=&page=&pageSize=` | `200` paginado, do mais recente para o mais antigo; valor positivo entra, negativo sai |
| `POST /{id}/close` · `POST /{id}/reopen` | `200` |
| `GET /{id}/closures` | `200`, encerramentos do mais recente para o mais antigo, cada um com a data de reabertura |
| `GET` · `POST /{id}/recurring-deposits` | lista, ou cria com `{ amount, sourceId?, frequency, startDate, endDate?, description? }` → `201` |

| Operação | Receita ou despesa | Saldo da fonte | Saldo da caixinha | Fontes + caixinhas |
|---|---|---|---|---|
| Depósito | não muda | desce | sobe | não muda |
| Retirada | não muda | sobe | desce | não muda |
| Transferência entre caixinhas | não muda | não muda | uma desce, a outra sobe | não muda |
| Saldo inicial vindo de uma fonte | não muda | desce | sobe | não muda |
| Saldo inicial de fora das fontes | não muda | não muda | sobe | sobe: o dinheiro ainda não estava registrado |

- **Independente ou integrada:** sem `linkedSourceId`, a fonte é escolhida (e obrigatória) em cada depósito e retirada. Com ele, só a fonte vinculada movimenta a caixinha, e ela precisa ser uma conta bancária ativa (`BankAccount`; outro tipo dá `422`), e o vínculo não muda. As duas transferem para outras caixinhas. Não há integração bancária.
- **Saldo inicial** exige a origem, para o mesmo dinheiro não ser contado duas vezes: uma fonte (na integrada, a vinculada é o padrão) ou `initialBalanceOutsideSources: true`, para o que ainda não está em nenhuma fonte.
- **Movimentos são lançamentos comuns:** uma transferência, ou um ajuste no saldo inicial de fora. Aparecem em `/transactions`, e o estorno é o de lá (`POST /transactions/{id}/reverse`).
- **O saldo nunca fica negativo, em nenhum dia:** retirada, transferência ou estorno que deixaria negativo o dia dela, ou um seguinte, dá `422`.
- **Encerrar** exige saldo zero, nenhum depósito previsto e nenhuma recorrência em vigor. O histórico continua disponível, o nome fica livre, e nada movimenta a caixinha enquanto ela estiver encerrada.
- **Reabrir** só muda a situação: não cria lançamento nem altera o saldo. O encerramento desfeito fica em `closures`, com as duas datas. Aberta dá `422`; nome já usado por outra ativa dá `409`.
- **Estornar um movimento de caixinha encerrada** exige reabrir antes (`422` até lá). O estorno direto deixaria dinheiro numa caixinha encerrada, que não se movimenta; assim, encerrada tem sempre saldo zero. Depois de reabrir, valem as regras de qualquer estorno: uma vez só, ligado ao original por `reversalOfId`, sem deixar o saldo negativo.
- **Fonte vinculada arquivada** trava depósito e retirada. O dinheiro continua podendo ir para outra caixinha.
- **Depósito recorrente:** nasce previsto e só move dinheiro quando é confirmado. Geração, pausa, edição e encerramento são os de "Recorrências".
- **Concorrência:** toda operação que muda o saldo atualiza a versão da caixinha (`rowversion`) na mesma gravação. De duas ao mesmo tempo, a segunda dá `409` e não grava nada.
- **No banco:** tabela `SavingsBoxes`, com o mesmo id da fonte (`FinancialSources`, tipo `SavingsBox`) que guarda o nome, a situação e o dinheiro. FKs compostas garantem o mesmo dono da fonte vinculada, do saldo inicial, da recorrência e dos encerramentos (`SavingsBoxClosures`, só com inclusão e data de reabertura).
- **Desfazer a migration `AddSavingsBoxes`:** com qualquer caixinha cadastrada, ela para com erro antes de alterar o banco. `scripts/sql/release-savings-boxes.sql` faz o tratamento explícito: transforma as caixinhas em fontes comuns, sem mexer em lançamentos nem saldos (o que se perde está no próprio script). Se for gerar o SQL da reversão com `dotnet ef migrations script`, rode com `sqlcmd -b`, para parar no erro.

## Patrimônio líquido

Quanto o usuário tem, quanto deve e a evolução mês a mês. Prefixo: `/api/v1/reports/net-worth`. Todas as rotas exigem login (e `X-CSRF-TOKEN` nas que gravam); registro de outro usuário não aparece.

| Rota | Corpo e resposta |
|---|---|
| `GET` | `200`, com a situação de hoje: `referenceDate`, `netWorth`, `assets` e `liabilities`, cada grupo com `total` e `items` |
| `GET /history?from=AAAA-MM&to=AAAA-MM` | `200`: os meses registrados no período (até 60 meses), do mais antigo para o mais novo; mês sem registro não aparece |
| `POST /snapshots` | `{ month }` → `201`: registra o fim de um mês já terminado; se já existe, `200` com o existente, sem recalcular |
| `GET /snapshots/{AAAA-MM}` | `200`; mês sem registro: `404` |
| `POST /snapshots/{AAAA-MM}/corrections` | `{ reason? }` → `201`: recalcula e guarda a correção; se nada mudou, `422` |

**Patrimônio líquido = ativos − passivos.** Nada disso é armazenado como saldo: é a soma do que os outros módulos já calculam.

| Grupo | O que entra |
|---|---|
| `assets.generalMoney` | saldo das contas, do dinheiro em carteira e das outras fontes |
| `assets.benefits` | VR, VA e VT, à parte porque não são dinheiro livre |
| `assets.savingsBoxes` | saldo das caixinhas; o depósito já saiu da conta, então nada conta duas vezes |
| `assets.cardCredits` | crédito a favor em cada cartão, como o de uma compra estornada depois de paga; à parte porque não é saldo bancário |
| `liabilities.creditCards` | tudo o que ainda se deve em cada cartão, inclusive as parcelas das próximas faturas (o `usedLimit` do cartão) |
| `liabilities.installmentPlans` | parcelas em aberto dos parcelamentos fora do cartão (o `remaining` de cada compromisso) |
| `liabilities.otherObligations` | fontes com saldo negativo, como o cheque especial |

- **Só o confirmado conta.** Previstos, orçamento e recorrências não entram. Fontes e cartões arquivados continuam contando.
- **Pagar fatura ou parcela não muda o patrimônio:** o dinheiro e a dívida descem juntos. O que muda é a compra no cartão, na data dela, ou o cadastro do parcelamento.
- **Crédito no cartão é ativo**, identificado por cartão: o cartão está nos ativos ou nos passivos, nunca nos dois, e o crédito de um não abate a dívida de outro. Uma compra nova consome primeiro o crédito do próprio cartão.
- **Registro mensal** é uma fotografia do último dia do mês, criada só por ação do usuário. Mês atual ou futuro dá `422`, e mês sem nada registrado até o fim dele também: nenhum valor é inventado.
- **Mês passado registrado depois** usa as datas: lançamentos, compras e estornos pela data deles; cancelamento e mudança de valor de parcela, pelo dia em que foram feitos. O parcelamento conta desde o cadastro ou o primeiro vencimento, o que vier antes.
- **Lançamento retroativo não altera o registro.** A correção é explícita e numerada: `values` passa a ser o recalculado, `original` nunca muda, e `corrections` guarda todas, com data e motivo.
- **Concorrência:** de dois registros simultâneos do mesmo mês, um é gravado e os dois respondem com ele. De duas correções simultâneas, a segunda dá `409`.
- **Leitura consistente:** a situação de hoje, o registro e a correção leem todos os grupos numa transação `Serializable`, só de leitura e curta. Um pagamento gravado no meio entra inteiro ou não entra; quem grava nos mesmos dados espera a leitura terminar, e num deadlock a leitura recomeça (até 3 tentativas).
- **No banco:** tabelas `NetWorthSnapshots` (uma linha por usuário e mês) e `NetWorthCorrections`. Checks garantem que os totais são a soma dos grupos, e o `SaveChanges` recusa alterar ou apagar o histórico. Desfazer a migration com algum registro para com erro, sem mudar nada.

## Dashboard

`GET /api/v1/dashboard/overview?year=2026&month=12` → `200`: tudo o que a tela inicial precisa, numa consulta só, só leitura. Exige login. `year` (2000 a 2099) e `month` vão juntos; sem os dois, o mês atual. Só um deles, ou fora do intervalo: `400`.

A resposta tem duas partes, que não se misturam:

| Parte | Seção | O que traz |
|---|---|---|
| `period`: o mês pedido | `month`, `isPartial` | o mês, e se ele ainda não terminou (a comparação é com um mês inteiro) |
| | `summary` | `realized` (receitas, despesas e resultado), `pending` (previstos, à parte) e `previous` (o mês anterior e a variação, em reais e percentual) |
| | `budget` | totais e, por categoria, limite, realizado, percentual, restante e `status`; `null` se o mês não tem orçamento |
| `current`: hoje | `referenceDate` | hoje, no horário de Brasília |
| | `availability` | `freeMoney`, `benefits` (VR, VA e VT), `sourcesTotal` (a soma dos dois) e `reserved` (caixinhas) |
| | `commitments` | `cardInvoices`, `installments`, `recurringExpenses` e `recurringIncome`, com `totalPayable` e `totalReceivable` |
| | `savingsBoxes` | total, quantidade de ativas e, por caixinha, saldo, meta e `isNearGoal` |
| | `netWorth` | patrimônio, ativos, passivos e `latestEvolution` (o último mês registrado contra o registro anterior) |

- **Pedir outro mês não muda `current`:** saldos, compromissos, caixinhas e patrimônio são sempre os de hoje.
- **Nenhuma regra é refeita:** cada valor é o que a rota do módulo devolve (resumo mensal, orçamento, fontes, cartões, parcelamentos, caixinhas e patrimônio), e nenhum total é armazenado.
- **Variação** com `percent: null` quando o valor de partida é zero ou negativo, como nos relatórios.
- **Disponibilidade:** saldo negativo desconta do total do grupo. `reserved` não está em `sourcesTotal`: o depósito na caixinha já saiu da fonte. A soma dos dois é o que o patrimônio conta de fontes e caixinhas. Fonte arquivada só aparece se tem saldo.
- **Compromissos:**
  - Fatura: o que falta pagar em cada uma, vencida, fechada, aberta ou futura. As parcelas da compra não aparecem à parte.
  - Parcela fora do cartão: as em aberto.
  - Recorrência: as previstas já geradas (até hoje + 29 dias; a consulta não gera nada, quem gera é o `POST /recurrences/generate`). Ao encerrar uma recorrência, as previstas que o usuário escolheu manter continuam aqui.
  - Ficam de fora o depósito recorrente em caixinha (é transferência) e o previsto avulso, que aparece em `summary.pending`.
  - `total`, `count` e `overdueTotal` contam tudo; `items` traz todos os vencidos e os 10 próximos de cada grupo, com `origin`, `originId` e `itemId` para abrir o registro.
- **Não some `commitments` com `summary.pending`:** a recorrência prevista do mês está nos dois, vista de dois jeitos.
- **`isNearGoal`:** 80% da meta ou mais, sem ter chegado a ela.
- **Leitura consistente:** tudo é lido numa transação `Serializable` curta, a mesma do patrimônio. Um pagamento gravado no meio aparece no saldo e nos compromissos, ou em nenhum dos dois. A quantidade de consultas é fixa, qualquer que seja o volume de dados.

## Melhorias futuras

- **MFA por aplicativo autenticador**, opcional, além do código por e-mail.
- **Mais de uma instância:** cache distribuído para o limite de reenvio (hoje em memória).
- **Front-end:** o e-mail de recuperação passa a trazer um link no lugar do token para copiar.

## Como rodar

Pré-requisitos: .NET 11 SDK, Docker Desktop.

1. Copie `.env.example` para `.env` e defina uma senha forte para o `sa` (o `.env` não vai para o git).
2. Suba o SQL Server e o Mailpit (e-mails de desenvolvimento, em http://127.0.0.1:8025): `docker compose up -d`
3. Configure a connection string nos User Secrets da API (nunca no `appsettings`):
   `dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=127.0.0.1,1433;Database=PFM;User Id=sa;Password=<senha do .env>;TrustServerCertificate=True;Encrypt=True" --project src/PFM.API`
   e uma chave aleatória para o hash dos e-mails nos logs (PowerShell):
   `dotnet user-secrets set "Logging:EmailHashKey" ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))) --project src/PFM.API`
4. Restaure as ferramentas e aplique as migrations:
   `dotnet tool restore`
   `dotnet ef database update --project src/PFM.Infrastructure --startup-project src/PFM.API`
5. Rode a API: `dotnet run --project src/PFM.API --launch-profile https`
   Em Development: Scalar em `/scalar/v1`, Swagger UI em `/swagger`, documento OpenAPI em `/openapi/v1.json`.
6. Rode o frontend (opcional, com a API no ar): `cd frontend`, `npm ci` e `npm run dev`, em http://localhost:5173. Detalhes no [README do frontend](frontend/README.md).

Para rodar também em desenvolvimento com o login restrito, crie os logins (ver "Banco de dados") e troque o `sa` pelo `pfm_app` na connection string dos User Secrets; as migrations passam a usar o `pfm_migrator`.

Testes: `dotnet test PFM.slnx`. Neles, a API roda como `pfm_app` e as migrations como `pfm_migrator`, com os logins criados pelo mesmo script de produção. Os testes de integração sobem um SQL Server descartável com Testcontainers, então o Docker precisa estar aberto.

## Publicação (produção)

Em Development nada disso é exigido; fora dele a API **não sobe** se faltar algo obrigatório. Toda configuração sensível vai em variáveis de ambiente (ou num cofre de segredos), nunca no repositório. Em variáveis de ambiente, `:` vira `__`.

| Configuração | Exemplo (variável de ambiente) | Observação |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | `ConnectionStrings__DefaultConnection` | **obrigatória**, só com o login SQL `pfm_app`; qualquer outro, a autenticação do Windows e a do Entra ID são recusados. A API confere o nome, não as permissões: quem as limita é o script de logins |
| `Logging:EmailHashKey` | `Logging__EmailHashKey` | **obrigatória**; chave aleatória, mínimo 32 caracteres, diferente da de desenvolvimento |
| `Email:From`, `Email:Smtp:Host` | `Email__From`, `Email__Smtp__Host` | **obrigatórias**; o remetente precisa ser um endereço válido |
| `Email:Smtp:*` | `Email__Smtp__Port`, `Email__Smtp__Security`, `Email__Smtp__Username`, `Email__Smtp__Password` | conforme o provedor; `Security` precisa ser `StartTls` ou `SslOnConnect`; opções que aceitam seguir sem TLS são recusadas |
| `AllowedHosts` | `AllowedHosts=api.seudominio.com.br` | **obrigatória**; domínios da API separados por `;`; `*` é recusado |
| `DataProtection:KeysPath` | `DataProtection__KeysPath` | **obrigatória**; caminho absoluto de uma pasta persistente que já existe |
| `DataProtection:CertificatePath` | `DataProtection__CertificatePath` | **obrigatória**; arquivo `.pfx` com chave privada RSA, fora da pasta das chaves |
| `DataProtection:CertificatePassword` | `DataProtection__CertificatePassword` | senha do `.pfx` |
| `DataProtection:PreviousCertificates` | `DataProtection__PreviousCertificates__0__Path`, `..._0__Password` | só depois de trocar o certificado (abaixo) |
| `ForwardedHeaders:KnownProxies` | `ForwardedHeaders__KnownProxies__0=10.0.0.5` | **necessária atrás de um proxy**: IP do proxy reverso / load balancer (ver abaixo) |

Opcionais, com padrão no `appsettings.json`: `Email:Outbox:*`, `Authentication:*` e `RateLimiting:*`.

- **Frontend:** os arquivos do `npm run build` são servidos no mesmo domínio da API, com `/api` encaminhado para ela. Regras de rota e headers no [README do frontend](frontend/README.md#produção).
- **Proxy reverso:** com `ForwardedHeaders:KnownProxies` configurado, o primeiro middleware passa a usar o `X-Forwarded-For` e o `X-Forwarded-Proto` **só quando a conexão vem de um desses IPs**, e só o último salto (`ForwardLimit = 1`). Assim o limite por IP enxerga o cliente real. Sem a configuração, os headers são ignorados (todos os clientes atrás do proxy dividiriam o mesmo limite). Nunca coloque ali um IP que não seja do seu proxy: quem estiver nele pode escolher o próprio IP.
- **SMTP:** use o provedor de e-mail com TLS (`StartTls`, geralmente na porta 587, ou `SslOnConnect`, na 465) e uma credencial só para o PFM. O domínio do remetente precisa de SPF e DKIM configurados no provedor, senão os códigos caem no spam. SMTP fora do ar não derruba a API nem o cadastro: as mensagens esperam na Outbox.

### Data Protection: chaves e certificado

As chaves do Data Protection protegem os cookies (sessão, login pendente, dispositivo confiável, CSRF) e os tokens de recuperação de senha. O nome da aplicação é fixo (`PFM`) e não deve mudar.

- **Pasta das chaves:** um volume que sobreviva a deploy, reinício e troca de contêiner. A API não cria a pasta: se ela não existir (ex.: volume não montado), não sobe. Perder a pasta não perde dado financeiro, mas desloga todo mundo, invalida os dispositivos confiáveis e os tokens de recuperação.
- **Permissões:** só o usuário que roda a API lê e grava na pasta (Linux: `chown <usuário> <pasta>` e `chmod 700 <pasta>`) e só ele lê o certificado (`chmod 400`). O certificado fica **fora** dessa pasta, em outro segredo ou volume, para uma cópia das chaves não levar junto o que as protege.
- **Backup:** da pasta e do certificado, guardados separados. Sem o certificado, as chaves não abrem.
- **Criar o certificado** (autoassinado serve, porque ninguém o valida: ele só cifra as chaves). As senhas são pedidas no terminal:

  ```bash
  openssl req -x509 -newkey rsa:3072 -keyout pfm-dp.key -out pfm-dp.crt -days 730 -subj "/CN=PFM Data Protection"
  openssl pkcs12 -export -inkey pfm-dp.key -in pfm-dp.crt -out pfm-dp.pfx
  rm pfm-dp.key pfm-dp.crt
  ```
- **Rotação das chaves:** automática, a cada 90 dias. As antigas continuam na pasta para ler o que já foi emitido: não apague.
- **Renovação do certificado** (antes de vencer: com ele vencido, a API em execução continua, mas **não sobe de novo**):
  1. gere o novo `.pfx`, com outro nome;
  2. aponte `CertificatePath` e `CertificatePassword` para ele;
  3. coloque o antigo em `PreviousCertificates` (um certificado já vencido é aceito aqui, só para leitura);
  4. reinicie a API. Ninguém é deslogado.

  Mantenha o antigo enquanto existirem na pasta chaves protegidas por ele. Se o certificado **vazar**, não o mantenha: apague as chaves da pasta e suba com um certificado novo. Todos precisarão fazer login de novo.

O repositório nunca recebe certificado nem chave (`.gitignore`: `*.pfx`, `*.p12`, `*.pem`, `*.key`, `key-*.xml`).

### Banco de dados: logins e migrations

| Login | Permissão | Uso |
|---|---|---|
| `pfm_app` | `db_datareader` + `db_datawriter` | o único da API; não altera a estrutura do banco |
| `pfm_migrator` | `db_owner` só no banco do PFM | só para aplicar migrations; nunca fica na configuração da API |
| `sa` | administrador do servidor | só para criar o banco e os logins |

**Criar os logins** (uma vez, com o banco já criado). As senhas entram por variáveis de ambiente, nunca pelo arquivo nem pela linha de comando, e não podem conter aspas simples:

```bash
read -rs AppPassword;      export AppPassword
read -rs MigratorPassword; export MigratorPassword
export DatabaseName=PFM
sqlcmd -S <servidor> -U sa -C -b -i scripts/sql/create-app-logins.sql
unset AppPassword MigratorPassword
```

No PowerShell: `$env:AppPassword = Read-Host -MaskInput` (idem para a outra) e `$env:DatabaseName = "PFM"`. O script pode ser rodado de novo sem efeito colateral: ele não troca a senha de quem já existe. `-C` aceita qualquer certificado do servidor SQL; em produção, com certificado válido, tire o `-C` e o `TrustServerCertificate`.

**Aplicar migrations** com o `pfm_migrator`, de uma máquina com o SDK (não do servidor da API):

```bash
dotnet tool restore
read -rs ConnectionStrings__DefaultConnection; export ConnectionStrings__DefaultConnection   # a do pfm_migrator
dotnet ef database update --project src/PFM.Infrastructure --startup-project src/PFM.API
unset ConnectionStrings__DefaultConnection
```

Se preferir revisar o SQL antes, gere um script que só aplica o que falta e rode-o com o `pfm_migrator`:

```bash
dotnet ef migrations script --idempotent -o migrations.sql --project src/PFM.Infrastructure --startup-project src/PFM.API
sqlcmd -S <servidor> -U pfm_migrator -d PFM -C -b -I -i migrations.sql
```

(O `-I` é necessário por causa dos índices filtrados.) A API nunca aplica migrations sozinha.

### Deploy e reinício

1. Faça backup do banco.
2. Aplique as migrations. A `AddEmailOutbox` só **cria** a tabela `EmailOutbox`, e a `AddEmailOutboxSecurityVersion` acrescenta uma coluna opcional a ela: nenhuma altera ou apaga dados, e a versão anterior da API continua funcionando com ela.
3. Pare a versão antiga e suba a nova, com as variáveis acima e os mesmos volume de chaves e certificado.
4. Confira o log de início. Se faltar algo obrigatório, a API não sobe e a mensagem diz qual configuração corrigir.

Ao reiniciar: sessões, dispositivos confiáveis e e-mails pendentes são mantidos; os limites em memória (reenvio por usuário e requisições por IP) recomeçam do zero. Dê ao processo pelo menos 30 segundos para encerrar, tempo de terminar um envio em andamento; se for morto antes, o e-mail é reenviado (e pode chegar duplicado).

### Limitações conhecidas

- **Uma instância só.** O limite de reenvio por usuário e o de requisições por IP ficam em memória: com várias instâncias, cada uma contaria separado. A Outbox já suporta mais de um worker, e as chaves podem ser compartilhadas.
- **E-mail pode chegar duplicado** numa queda entre o aceite do SMTP e a gravação no banco (ver "Outbox de e-mails"). A cópia vai para o mesmo dono, com um código ou token novo.
- **Sem limite de requisições geral** para rotas autenticadas; só as de autenticação têm limite.

### Riscos aceitos

- **Código por e-mail reutilizável dentro da validade:** o código é um TOTP do Identity (sem tabela de códigos). Enquanto estiver válido (poucos minutos), o mesmo código pode ser usado de novo, por exemplo em outra aba com login pendente do mesmo usuário. Mitigação: validade curta, o código só vale junto com a senha certa (cookie de login pendente) e erros contam para o bloqueio.
- **Bloqueio usado como negação de serviço:** quem souber o e-mail de alguém pode errar a senha 5 vezes de propósito e bloquear a conta por 15 minutos. É o preço de frear tentativas de senha; o limite por IP reduz o ritmo, e o bloqueio acaba sozinho.
- **Checagem de senha vazada indisponível:** com o serviço fora do ar, uma senha vazada pode ser aceita (ver "Senhas vazadas"). O aviso fica no log.

## Roadmap

- [x] Estrutura da solução
- [x] SQL Server no Docker
- [x] Autenticação (cookie + Identity)
- [x] Fontes financeiras e categorias
- [x] Receitas, despesas e transferências
- [x] Saldo por fonte (atual e numa data)
- [x] Resumo mensal
- [x] Recorrências (receitas e despesas que se repetem)
- [x] Cartões de crédito e faturas
- [x] Parcelamentos fora do cartão, orçamento mensal e relatórios de despesas
- [x] Caixinhas e reservas, com depósito recorrente
- [x] Patrimônio líquido, com registro mensal e correções
- [x] Dashboard com a visão financeira consolidada
- [x] CI com GitHub Actions
- [x] Recuperação e troca de senha, Outbox de e-mails e preparação para produção
- [x] Fundação do frontend: Design System, layout e comunicação com a API
- [x] Frontend: conta e login, fontes financeiras, categorias, receitas, despesas e transferências
- [ ] Frontend: dashboard, cartões, planejamento, caixinhas e relatórios
