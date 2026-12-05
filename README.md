# PFM — Personal Finance Manager

API REST para gestão de finanças pessoais: fontes financeiras (contas, carteiras), categorias, receitas, despesas e transferências, com saldo calculado a partir do histórico e isolamento total dos dados de cada usuário.

> 🚧 Em desenvolvimento. Este README é atualizado a cada etapa.

## Stack

- C# / .NET 11, ASP.NET Core Web API (Controllers)
- Entity Framework Core 11 (Code First, Fluent API, migrations)
- SQL Server 2022 em Docker
- ASP.NET Core Identity (autenticação)
- FluentValidation, Serilog, OpenAPI + Scalar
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

## Como rodar

Pré-requisitos: .NET 11 SDK, Docker Desktop.

_Instruções completas em breve (banco no Docker e migrations)._

## Roadmap

- [x] Estrutura da solução
- [ ] SQL Server no Docker
- [ ] Autenticação
- [ ] Fontes financeiras e categorias
- [ ] Receitas, despesas e transferências
- [ ] Saldo e resumo mensal
- [ ] Cartão de crédito e fatura
- [ ] CI com GitHub Actions
