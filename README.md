# PFM — Personal Finance Manager

API REST para gestão de finanças pessoais: fontes financeiras (contas, carteiras), categorias, receitas, despesas e transferências, com saldo calculado a partir do histórico e isolamento total dos dados de cada usuário.

> 🚧 Em desenvolvimento. Este README é atualizado a cada etapa.

## Stack

- C# / .NET 11, ASP.NET Core Web API (Controllers)
- Entity Framework Core 11 (Code First, Fluent API, migrations)
- SQL Server 2022 em Docker
- ASP.NET Core Identity (autenticação)
- FluentValidation, Serilog, OpenAPI + Scalar + Swagger UI
- xUnit, Testcontainers, WebApplicationFactory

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
```

## Decisões principais

- Dinheiro em `decimal` (`decimal(18,2)` no banco), apenas BRL.
- Saldo calculado pela soma das movimentações confirmadas, não armazenado.
- Ids `Guid` e filtro global por usuário para evitar acesso a dados de terceiros (BOLA/IDOR).
- Fontes e categorias são arquivadas, nunca apagadas; lançamentos são cancelados ou estornados.

## Autenticação

Cookie de sessão com ASP.NET Core Identity, pensado para o front web no mesmo domínio (sem JWT).

| Rota | Acesso | Resposta |
|---|---|---|
| `GET /api/v1/auth/csrf` | anônimo | `200 { token }` e cookie `__Host-pfm-csrf` |
| `POST /api/v1/auth/register` | anônimo + CSRF | `202` com mensagem neutra (não faz login) |
| `POST /api/v1/auth/login` | anônimo + CSRF | `204` e cookie `__Host-pfm`; falha: `401 "E-mail ou senha inválidos."` |
| `POST /api/v1/auth/logout` | logado + CSRF | `204` |
| `GET /api/v1/auth/me` | logado | `200 { id, email, name }` |

- **Fechado por padrão:** toda rota exige login, exceto as marcadas como anônimas (acima) e a documentação em Development. Sem login → `401`; sem permissão → `403`; nunca redireciona.
- **Cookie `__Host-pfm`:** HttpOnly, Secure, SameSite=Strict, Path=/, sem Domain; sessão de 30 minutos renovada com o uso; sem "lembrar de mim".
- **CSRF:** todo `POST/PUT/PATCH/DELETE` exige o header `X-CSRF-TOKEN`. O token é ligado ao usuário, então o front deve chamar `GET /csrf` **ao abrir, depois do login e depois do logout**. Sem token válido → `400`.
- **Senha:** 8 a 128 caracteres, com maiúscula, minúscula, número e caractere especial.
- **Logout revoga todas as sessões:** troca o `SecurityStamp` do usuário, e o cookie é conferido com o banco a cada requisição (`Authentication:SecurityStampValidationIntervalSeconds`, padrão `0`). Outras abas, outros dispositivos e cookies copiados passam a receber `401`.
- **Bloqueio:** 5 senhas erradas bloqueiam a conta por 15 minutos (a resposta continua a mesma mensagem genérica).
- **Limite de requisições por IP** (seção `RateLimiting` do `appsettings.json`): login 5/minuto, cadastro 3/10 minutos → `429`.
- **Respostas genéricas:** o cliente nunca descobre se um e-mail existe; o motivo real vai para o log, que nunca registra senha nem e-mail (só o Id do usuário ou um hash do e-mail).

## Requisitos pendentes (obrigatórios)

- **Casos de uso de categorias:** ao criar ou renomear, recusar nome igual (sem diferenciar maiúsculas) ao de outra categoria visível do mesmo nível e tipo, incluindo as globais. O índice único do banco só garante a unicidade dentro do mesmo dono.
- **Respostas HTTP para erros esperados:** hoje toda exceção não tratada vira `500` genérico (sem vazar detalhes). Junto com os casos de uso, classificar os erros esperados:
  - `ValidationException` (FluentValidation) → `400` com os erros por campo;
  - `DomainException` → `400`/`422` com a mensagem da regra;
  - `OwnershipViolationException` e `DbUpdateConcurrencyException` vinda do dono forjado → `404` (não revelar que o registro existe);
  - violação de índice único (nome duplicado) → `409`;
  - demais exceções continuam `500` genérico com `traceId`.
- **Operações em lote e SQL cru:** não usar `ExecuteUpdate`/`ExecuteDelete`, `FromSql`/`ExecuteSql` nem `IgnoreQueryFilters()` em entidades de usuário na API; cobrir com teste de arquitetura.
- **Autenticação — próximos passos:** confirmação de e-mail; recuperação e troca de senha; MFA; checagem de senha vazada (ex.: Have I Been Pwned, k-anonymity); Forwarded Headers ao publicar atrás de proxy/load balancer (senão o limite por IP enxerga só o IP do proxy).
- **Banco:** login próprio da aplicação no SQL Server, com permissões mínimas, no lugar do `sa`.

## Como rodar

Pré-requisitos: .NET 11 SDK, Docker Desktop.

1. Copie `.env.example` para `.env` e defina uma senha forte para o `sa` (o `.env` não vai para o git).
2. Suba o SQL Server: `docker compose up -d`
3. Configure a connection string nos User Secrets da API (nunca no `appsettings`):
   `dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=127.0.0.1,1433;Database=PFM;User Id=sa;Password=<senha do .env>;TrustServerCertificate=True;Encrypt=True" --project src/PFM.API`
4. Restaure as ferramentas e aplique as migrations:
   `dotnet tool restore`
   `dotnet ef database update --project src/PFM.Infrastructure --startup-project src/PFM.API`
5. Rode a API: `dotnet run --project src/PFM.API --launch-profile https`
   Em Development: Scalar em `/scalar/v1`, Swagger UI em `/swagger`, documento OpenAPI em `/openapi/v1.json`.

Testes: `dotnet test PFM.slnx`. Os testes de integração sobem um SQL Server descartável com Testcontainers, então o Docker precisa estar aberto.

## Roadmap

- [x] Estrutura da solução
- [x] SQL Server no Docker
- [x] Autenticação (cookie + Identity)
- [ ] Fontes financeiras e categorias
- [ ] Receitas, despesas e transferências
- [ ] Saldo e resumo mensal
- [ ] Cartão de crédito e fatura
- [ ] CI com GitHub Actions
