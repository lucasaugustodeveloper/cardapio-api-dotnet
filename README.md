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

O arquivo `.env` é local e ignorado pelo Git. O SQL Server fica disponível em `localhost:1433`. A persistência usa EF Core 10; migrations ficam em `src/Cardapio.Infrastructure/Persistence/Migrations` e não são aplicadas automaticamente no startup da API.

`Persistence__Provider` seleciona o provider de persistência. O único valor suportado é `SqlServer`, que também é o padrão quando a opção é omitida. Qualquer outro valor impede a inicialização antes de abrir conexão; a mensagem de erro identifica `Persistence:Provider` sem mostrar a connection string. O registro do SQL Server reúne o contexto EF, os repositórios de identidade, cardápio, pedidos e mesas, os mapeamentos e suas migrations. A classificação de erros SQL Server permanece nesses repositórios e em `SqlServerWriteErrorClassifier`.

Para aplicar as migrations localmente, instale a ferramenta compatível e atualize o banco configurado em `ConnectionStrings__Default`:

```bash
dotnet tool install --global dotnet-ef --version 10.0.10
dotnet ef database update \
  --project src/Cardapio.Infrastructure \
  --startup-project src/Cardapio.Api
```

Em produção, execute este procedimento de release:

1. Configure `Persistence__Provider=SqlServer` (ou omita a opção), `ConnectionStrings__Default` e `JWT_SECRET` no gerenciador de segredos do ambiente. Confirme que a conexão aponta para o banco de destino, nunca para `ConnectionStrings:Test`.
2. Prepare um banco SQL Server vazio ou já migrado e confirme o estado anterior de `__EFMigrationsHistory` e do schema. Planeje backup e janela de alteração conforme a operação do ambiente.
3. Aplique somente as migrations do projeto `Cardapio.Infrastructure` com o comando acima. Confira `dotnet ef migrations list --project src/Cardapio.Infrastructure --startup-project src/Cardapio.Api` e valide no banco as tabelas, índices, constraints e a migration registrada em `__EFMigrationsHistory`.
4. Inicie a API somente após essa verificação. O startup normal não aplica migrations automaticamente.

Adicionar outro banco exige um provider e um conjunto próprio de repositórios, mapeamentos, tratamento de erros, migrations e snapshot, com testes de contrato em banco dedicado antes de oferecer seu identificador na configuração. A seleção não migra dados entre bancos.

`appsettings.Development.json` mantém `ConnectionStrings:Default` para o banco local e `ConnectionStrings:Test` para o banco dedicado `CardapioTests`. A factory dos testes de integração usa a conexão `Test` como `Default` no host de teste. A migration inicial já foi aplicada nesse banco. Nunca use o banco local principal para migrations ou fixtures de teste.

## Executar e validar

```bash
dotnet restore Cardapio.sln
dotnet user-secrets set "ConnectionStrings:Default" "Server=localhost;Database=Cardapio;User ID=sa;Password=YOUR_LOCAL_SA_PASSWORD;TrustServerCertificate=True" --project src/Cardapio.Api/Cardapio.Api.csproj
dotnet user-secrets set "JWT_SECRET" "$(openssl rand -base64 32)" --project src/Cardapio.Api/Cardapio.Api.csproj
dotnet run --project src/Cardapio.Api/Cardapio.Api.csproj
```

Com a API em execução, `GET http://localhost:5062/api` retorna `{"name":"Cardápio API - .net core","version":"0.1.0","message":"Enjoy then silence..."}` e `GET http://localhost:5062/api/health` retorna `{"status":"ok"}`. Em desenvolvimento, a Swagger UI está em `GET /docs` e o documento OpenAPI JSON em `GET /docs-json` (alias `/openapi/v1.json`).

`ConnectionStrings:Default` e `JWT_SECRET` são obrigatórios; a senha SQL e o segredo JWT ficam no armazenamento local do .NET User Secrets. `JWT_SECRET` precisa ter ao menos 32 bytes UTF-8. `PORT` é opcional e aceita 1–65535 (padrão 3035); em desenvolvimento, o perfil HTTP continua usando a porta 5062. Em desenvolvimento, `CORS_ORIGINS` omisso usa `http://localhost:5173`; em produção, a lista explícita é obrigatória.

Depois de aplicar as migrations, gere os dados demonstrativos locais uma vez:

```bash
dotnet run --project src/Cardapio.Api/Cardapio.Api.csproj -- --seed-demo
```

O comando é repetível e aceito somente no ambiente `Development`. Ele cria `admin@example.com` / `CardapioDemo2026!` (`OWNER`), `garcom@example.com` / `CardapioGarcom2026!` (`WAITER`), catálogo, mesa, sessão e pedido de exemplo. Os tokens previsíveis de demonstração estão listados em `cardapio-api-dotnet.http` e `docs/CARDAPIO_API_PROJECT.md`; use-os somente localmente. Nunca configure essas credenciais em produção. O comando recusa qualquer ambiente diferente de Development.

Para provisionar outro OWNER local, configure `DevelopmentOwner:Email` e `DevelopmentOwner:Password` no User Secrets. A senha deve ter de 12 a 128 caracteres. O provisionamento é repetível, não altera um OWNER já existente e só roda em `Development`; não há rota pública para criar OWNER. Login, refresh rotativo, logout e gestão de equipe estão disponíveis em `/api/auth/*` e `/api/team-members`. Pedidos avulsos podem ser criados em `/api/orders`, acompanhados com `X-Order-Tracking-Token` e operados por perfil; os resumos gerenciais usam `/api/orders/summary` e `/api/orders/approvals/summary`.

Configure produção com `NODE_ENV=production`, `CORS_ORIGINS` contendo origens HTTPS exatas separadas por vírgula e `AUTH_COOKIE_SAME_SITE=strict` quando frontend e API compartilham o mesmo site. Para sites distintos, use `AUTH_COOKIE_SAME_SITE=none` somente com HTTPS; o cookie refresh é `Secure` em produção. Configure `ConnectionStrings__Default` e um `JWT_SECRET` aleatório de pelo menos 32 bytes por meio do gerenciador de segredos do ambiente. Não publique `.env`, credenciais de seed, cookies, JWTs ou tokens.

```bash
dotnet build Cardapio.sln -m:1 --no-incremental
dotnet test Cardapio.sln -m:1
```

Os projetos de teste estão em `tests/Cardapio.UnitTests` e `tests/Cardapio.IntegrationTests`. Os testes de integração usam o host em memória e o banco SQL Server dedicado `CardapioTests`; não executam migrations nem fixtures no banco principal.

## Estrutura

- `src/Cardapio.Api`: fronteira HTTP e inicialização.
- `src/Cardapio.Application`: casos de uso e contratos internos.
- `src/Cardapio.Domain`: modelo e regras independentes de framework.
- `src/Cardapio.Infrastructure`: adaptadores de persistência e serviços técnicos.
- `tests/`: testes unitários e de integração HTTP.

Cardápio, pedidos avulsos e QR, operação de mesas, cestas e contas estão implementados. Consulte o [`ROADMAP.md`](ROADMAP.md) para o estado da verificação de equivalência e release.
