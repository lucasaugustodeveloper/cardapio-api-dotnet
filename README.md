# Cardápio API (.NET)

API ASP.NET Core em .NET 10. A especificação funcional completa está em [`docs/CARDAPIO_API_PROJECT.md`](docs/CARDAPIO_API_PROJECT.md); as convenções de código estão em [`docs/CONVENTIONS.md`](docs/CONVENTIONS.md).

## Requisitos

- .NET SDK 10.0 ou superior
- Docker Compose

## SQL Server local

A configuração Compose inicia somente SQL Server 2022 e mantém os dados no volume `cardapio-sqlserver-data`.

```bash
cp .env.example .env
# Edite .env e use uma senha local forte em MSSQL_SA_PASSWORD.
docker compose up -d sqlserver
```

O arquivo `.env` é local e ignorado pelo Git. O SQL Server fica disponível em `localhost:1433`. Ainda não há migrations ou conexão de persistência implementadas nesta fase.

## Executar e validar

```bash
dotnet restore Cardapio.sln
dotnet run --project src/Cardapio.Api/Cardapio.Api.csproj
```

Com a API em execução, `GET http://localhost:5062/api` retorna `{"name":"Cardápio API - .net core","version":"0.1.0","message":"Enjoy then silence..."}` e `GET http://localhost:5062/api/health` retorna `{"status":"ok"}`. O documento OpenAPI de desenvolvimento está em `GET /openapi/v1.json`.

```bash
dotnet build Cardapio.sln -m:1 --no-incremental
dotnet test Cardapio.sln -m:1
```

Os projetos de teste estão em `tests/Cardapio.UnitTests` e `tests/Cardapio.IntegrationTests`. Os testes de integração desta fase usam o host em memória e não conectam nem alteram bancos de dados.

## Estrutura

- `src/Cardapio.Api`: fronteira HTTP e inicialização.
- `src/Cardapio.Application`: casos de uso e contratos internos.
- `src/Cardapio.Domain`: modelo e regras independentes de framework.
- `src/Cardapio.Infrastructure`: adaptadores de persistência e serviços técnicos.
- `tests/`: testes unitários e de integração HTTP.

Autenticação, persistência, migrations e os fluxos de cardápio/pedidos/mesas continuam pendentes no [`ROADMAP.md`](ROADMAP.md).
