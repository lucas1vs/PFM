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

## Requisitos pendentes (obrigatórios)

- **Casos de uso de categorias:** ao criar ou renomear, recusar nome igual (sem diferenciar maiúsculas) ao de outra categoria visível do mesmo nível e tipo, incluindo as globais. O índice único do banco só garante a unicidade dentro do mesmo dono.
- **Respostas HTTP para erros esperados:** hoje toda exceção não tratada vira `500` genérico (sem vazar detalhes). Junto com os casos de uso, classificar os erros esperados:
  - `ValidationException` (FluentValidation) → `400` com os erros por campo;
  - `DomainException` → `400`/`422` com a mensagem da regra;
  - `OwnershipViolationException` e `DbUpdateConcurrencyException` vinda do dono forjado → `404` (não revelar que o registro existe);
  - violação de índice único (nome duplicado) → `409`;
  - demais exceções continuam `500` genérico com `traceId`.
- **Operações em lote e SQL cru:** não usar `ExecuteUpdate`/`ExecuteDelete`, `FromSql`/`ExecuteSql` nem `IgnoreQueryFilters()` em entidades de usuário na API; cobrir com teste de arquitetura.

## Como rodar

Pré-requisitos: .NET 11 SDK, Docker Desktop.

1. Copie `.env.example` para `.env` e defina uma senha forte para o `sa` (o `.env` não vai para o git).
2. Suba o SQL Server: `docker compose up -d`
3. Configure a connection string nos User Secrets da API (nunca no `appsettings`):
   `dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=localhost,1433;Database=PFM;User Id=sa;Password=<senha do .env>;TrustServerCertificate=True;Encrypt=True" --project src/PFM.API`
4. Restaure as ferramentas e aplique as migrations:
   `dotnet tool restore`
   `dotnet ef database update --project src/PFM.Infrastructure --startup-project src/PFM.API`
5. Rode a API: `dotnet run --project src/PFM.API --launch-profile https`
   Em Development: Scalar em `/scalar/v1`, Swagger UI em `/swagger`, documento OpenAPI em `/openapi/v1.json`.

Testes: `dotnet test PFM.slnx`. Os testes de integração sobem um SQL Server descartável com Testcontainers, então o Docker precisa estar aberto.

## Roadmap

- [x] Estrutura da solução
- [x] SQL Server no Docker
- [ ] Autenticação
- [ ] Fontes financeiras e categorias
- [ ] Receitas, despesas e transferências
- [ ] Saldo e resumo mensal
- [ ] Cartão de crédito e fatura
- [ ] CI com GitHub Actions
