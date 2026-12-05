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

`Persistence__Provider` seleciona `SqlServer` ou `PostgreSql`; se omitido, usa SQL Server. Qualquer outro valor impede a inicialização antes de abrir conexão; a mensagem identifica `Persistence:Provider` sem mostrar a connection string. Cada seleção registra seu contexto EF, os quatro repositórios e suas migrations sem misturar providers. O PostgreSQL usa `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.3, em `src/Cardapio.Infrastructure.PostgreSql`.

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

Para uma instalação PostgreSQL, configure `Persistence__Provider=PostgreSql` e `ConnectionStrings__Default` com uma conexão PostgreSQL que contenha `Host`. Prepare o banco escolhido e aplique somente as migrations de `Cardapio.Infrastructure.PostgreSql` antes de iniciar a API:

```bash
rtk dotnet ef database update --project src/Cardapio.Infrastructure.PostgreSql --startup-project src/Cardapio.Infrastructure.PostgreSql
```

O comando usa `ConnectionStrings__Default` do ambiente; confira o banco de destino antes de executá-lo. A seleção não copia dados entre bancos. O comando `--seed-demo` continua disponível somente com SQL Server.

Para uma instalação já populada, consulte o [roteiro de migração de dados](docs/FASE_6_CHANGE_DB.md). O comando de transferência é separado da API, exige origem com escrita congelada e destino vazio com migrations aplicadas; a seleção do provider não copia dados. Configure os seis valores `CARDAPIO_MIGRATION_{SOURCE,TARGET}_{PROVIDER,CONNECTION,DATABASE}` no gerenciador de segredos. Depois de verificar backup e restauração em ambiente isolado, execute:

```bash
rtk dotnet run --project tools/Cardapio.DataMigration -- copy --apply
rtk dotnet run --project tools/Cardapio.DataMigration -- verify
```

`verify` retorna 0 apenas se as contagens, assinaturas por entidade e somas em centavos coincidirem. O comando não aplica migrations e não grava arquivo de exportação; mantenha a origem intacta para retorno antes da abertura de escrita no destino.

`appsettings.Development.json` mantém `ConnectionStrings:Default` para o banco local e `ConnectionStrings:Test` para o banco SQL Server dedicado `CardapioTests`. A factory dos testes de integração usa a conexão `Test` como `Default` no host de teste. A migration inicial já foi aplicada nesse banco. Os testes PostgreSQL usam `CardapioPostgreSqlTests` em um serviço local separado, com dados temporários e porta vinculada somente a `127.0.0.1`. Inicie esse serviço antes da suíte completa:

```bash
rtk docker compose -f compose.postgres-tests.yaml up -d postgres-tests
```

As migrations e fixtures dos testes PostgreSQL são aplicadas somente a esse banco. Nunca use o banco principal para testes.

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

Configure produção com `NODE_ENV=production`, `CORS_ORIGINS` contendo origens HTTPS exatas separadas por vírgula e `AUTH_COOKIE_SAME_SITE=strict` quando frontend e API compartilham o mesmo site. Para frontend no Netlify e API no Render em sites distintos, configure `AUTH_COOKIE_SAME_SITE=none` e `CORS_ORIGINS=https://<seu-site>.netlify.app` (ou a origem HTTPS exata do domínio personalizado), sem barra final. O cookie refresh é `Secure` em produção; o HTTPS pode terminar no proxy do Render, sem porta HTTPS no container. O frontend deve enviar requisições de login, refresh e logout com credenciais de cookie (`credentials: 'include'`). Configure `ConnectionStrings__Default` e um `JWT_SECRET` aleatório de pelo menos 32 bytes por meio do gerenciador de segredos do ambiente. Não publique `.env`, credenciais de seed, cookies, JWTs ou tokens.

O Render define `RENDER=true` e redireciona HTTP público para HTTPS na borda. Nesse ambiente, a API não executa `UseHttpsRedirection`, pois recebe HTTP do proxy e não possui porta HTTPS local.

```bash
dotnet build Cardapio.sln -m:1 --no-incremental
dotnet test Cardapio.sln -m:1
```

Os projetos de teste estão em `tests/Cardapio.UnitTests` e `tests/Cardapio.IntegrationTests`. Os testes de integração usam o host em memória e o banco SQL Server dedicado `CardapioTests`; não executam migrations nem fixtures no banco principal.

## Estrutura

- `src/Cardapio.Api`: fronteira HTTP e inicialização.
- `src/Cardapio.Application`: casos de uso e contratos internos.
- `src/Cardapio.Domain`: modelo e regras independentes de framework.
- `src/Cardapio.Infrastructure`: adaptador SQL Server, composição dos providers e serviços técnicos.
- `src/Cardapio.Infrastructure.PostgreSql`: adaptador PostgreSQL, migration e snapshot próprios.
- `tests/`: testes unitários e de integração HTTP.

Cardápio, pedidos avulsos e QR, operação de mesas, cestas e contas estão implementados. Consulte o [`ROADMAP.md`](ROADMAP.md) para o estado da verificação de equivalência e release.
