# Arquitetura

## Estado do documento

Este documento descreve a arquitetura da réplica .NET da especificação em [`CARDAPIO_API_PROJECT.md`](CARDAPIO_API_PROJECT.md). A FASE 0 entrega a solução em camadas, contratos `GET /api` e `GET /api/health`, e configuração local de SQL Server. A FASE 2 iniciou o modelo de domínio, o acesso via EF Core e a migration inicial, aplicada somente ao banco dedicado `CardapioTests`. A FASE 3 implementa login, access JWT HS256, refresh rotativo, logout e gestão de equipe. A FASE 4 implementa categorias e produtos. A FASE 5 implementa pedidos avulsos, tracking, ciclo operacional e resumos. A FASE 6 implementa administração de mesas, rotação/revogação de QR, entrada de participantes e mutações de sessão com controle otimista por `If-Match`. A FASE 7 implementa envio QR individual, snapshots, tracking, cancelamento do participante e operações de mesa em lote. A FASE 8 implementa contas de mesa com fechamento por WAITER e verificação em SQL Server dedicado. A FASE 9 entrega seed repetível restrito a Development, exemplos HTTP, esquemas de segurança no OpenAPI e instruções de migrations e deploy.

## Visão geral

Aplicação HTTP modular em ASP.NET Core 10. Todas as rotas da API usam obrigatoriamente o prefixo global `/api`. SQL Server é o provider padrão; PostgreSQL pode ser selecionado em uma instalação com banco preparado. A API publica OpenAPI e mantém os contratos, estados e regras de acesso especificados no documento de referência.

Fluxo de dependências:

```text
HTTP (Endpoints/Controllers)
        ↓
Aplicação (casos de uso, validação, autorização)
        ↓
Domínio (regras, estados, cálculos)
        ↓
Infraestrutura (SQL Server, tokens, relógio)
```

As dependências apontam para o domínio e para interfaces de aplicação. Regras de negócio não dependem de ASP.NET Core, EF Core ou detalhes de transporte.

## Módulos

- **Bootstrap/configuração:** valida variáveis, configura JSON, CORS, rate limiting (100 requisições por 60 segundos), autenticação, autorização e OpenAPI.
- **Identity:** login, JWT de acesso, refresh rotativo, logout, famílias de refresh token, usuários e políticas por perfil.
- **Menu:** categorias, produtos, disponibilidade, filtros, paginação e exclusão lógica.
- **Orders:** pedidos avulsos e de mesa, snapshots de preço, tracking, transições e resumos operacionais.
- **Tables:** mesas, token QR, sessão de visita, participantes e cestas individuais.
- **Accounts:** consulta, solicitação e fechamento de conta da visita.
- **Persistence:** mapeamentos relacionais, migrations, transações, constraints e queries.

Uma organização inicial possível em `src/` é `Api`, `Application`, `Domain` e `Infrastructure`, com testes em `tests/`. A estrutura física pode evoluir desde que os limites de dependência sejam preservados.

## Persistência e consistência

O acesso ao SQL Server usa EF Core 10 com o provider estável `Microsoft.EntityFrameworkCore.SqlServer` 10.0.10. `CardapioDbContext` é registrado como scoped por requisição; o container libera contexto e conexão ao encerrar o escopo. Migrations versionadas ficam em `Cardapio.Infrastructure/Persistence/Migrations`. A migration inicial foi aplicada e verificada em `CardapioTests`; nenhuma migration foi aplicada ao banco principal.

`Persistence:Provider` escolhe o conjunto de persistência no startup. `SqlServer` é o padrão; `PostgreSql` seleciona o segundo conjunto. `AddCardapioPersistence` registra o contexto e os repositórios de identidade, cardápio, pedidos e mesas do mesmo provider. Um valor desconhecido falha na leitura de configuração antes de criar o host. `Cardapio.Infrastructure.PostgreSql` mantém mapeamento, repositórios, classificação de erros, migration e snapshot próprios. As suítes HTTP e de persistência compartilhadas verificam fluxos funcionais, financeiros, de segurança e concorrência nos dois bancos; a matriz está em [`FASE_5_CHANGE_DB.md`](FASE_5_CHANGE_DB.md).

Para uma instalação populada, `MigrationAudit` captura um inventário de leitura com contagens, assinaturas e somas em centavos. `MigrationTransfer` exporta em memória e importa em transação para um banco vazio, comparando os inventários antes do commit; `tools/Cardapio.DataMigration` executa cópia e verificação fora da API. O [roteiro da Fase 6](FASE_6_CHANGE_DB.md) detalha o mapa de dados, o corte e o retorno.

Os hints de lock, a classificação de violações específicas de constraint e a interpretação de contagens de atualização permanecem na infraestrutura SQL Server. As garantias por operação e os testes da Fase 3 da troca de banco estão em [`FASE_3_CHANGE_DB.md`](FASE_3_CHANGE_DB.md).

SQL Server armazena entidades com UUID (`uniqueidentifier`). Valores de produto e pedido são persistidos em centavos inteiros; os itens do pedido guardam snapshots de nome, preço, total de linha, participante e observação. Contas armazenam o total final em `bigint`. Tokens QR, de participante, refresh e acompanhamento são emitidos em texto uma única vez e persistidos como hash SHA-256.

Constraints e transações protegem unicidade de email e hashes, uma conta/sessão ativa por mesa e um item por participante + produto na cesta. O esquema declara essas constraints, chaves estrangeiras, checks de estado/faixa e índices de consulta. Envio de cesta, ações em lote e fechamento de conta são atômicos. Operações concorrentes da mesma sessão/conta devem ser serializadas ou detectar revisão obsoleta e responder 409.

`PriceCents` rejeita zero, valores negativos, frações menores que um centavo e valores acima de `2.147.483.647` centavos. `OrderPricing` calcula linhas e total usando aritmética larga intermediária e rejeita pedidos vazios, com mais de 50 itens, quantidades fora de 1–99 ou total acima do limite. `AccountTotalJsonNumber` impede converter para número JSON uma conta cujo total em centavos não possa ser recuperado com segurança. O mapeamento das falhas financeiras para respostas HTTP pertence às fases que implementam as rotas.

## Segurança e borda HTTP

- JWT HS256 de acesso com duração de 15 minutos.
- Refresh em cookie HttpOnly, rotação, janela de 7 dias e limite absoluto de 30 dias.
- Hash de senha PBKDF2-HMAC-SHA256 com salt aleatório; o OWNER local é provisionado somente em Development quando `DevelopmentOwner:Email` e `DevelopmentOwner:Password` estão configurados.
- `Origin` validado em refresh/logout; CORS por allowlist exata e com credenciais.
- Cookie `Secure` em produção; `SameSite` configurável, com `none` apenas em produção sob HTTPS.
- Senhas armazenadas com hash apropriado; nunca expor hash de senha ou token persistido.
- Validar entrada na borda e preservar códigos e formato de erro do contrato.
- O QR contém caminho destinado ao frontend (`/mesa/{token}`); essa rota e a imagem QR não pertencem à API.

## Operação

Configuração obrigatória: `ConnectionStrings__Default` (connection string do SQL Server) e `JWT_SECRET` (mínimo 32 bytes). Configuração adicional: `PORT`, `NODE_ENV`, `CORS_ORIGINS` e `AUTH_COOKIE_SAME_SITE`. O ambiente de desenvolvimento local deve usar SQL Server em container ou uma instância local; Docker Compose deve iniciar apenas o banco, enquanto a aplicação roda separadamente.

Os testes SQL Server usam `ConnectionStrings:Test`, apontada ao banco dedicado `CardapioTests`; a factory injeta essa conexão como `Default` no host de teste. Os testes PostgreSQL usam o banco dedicado `CardapioPostgreSqlTests` em um serviço local com armazenamento temporário. Migrations e fixtures de teste só operam nesses bancos exclusivos.

OpenAPI em desenvolvimento descreve os endpoints, respostas de erro, Bearer, cookie de refresh, tokens de participante/acompanhamento e o token QR como parâmetro de caminho. `/docs` e `/docs-json` ficam indisponíveis fora de Development. A opção `--seed-demo` cria dados locais previsíveis em transação e é recusada fora de Development; tokens QR, de participante e de acompanhamento continuam persistidos somente como SHA-256. Migrações são aplicadas no deploy antes de iniciar a versão nova.

## Observabilidade

Registrar logs estruturados com correlação de requisição e eventos operacionais relevantes, sem registrar credenciais, cookies, JWTs ou tokens opacos. Métricas do produto seguem o contrato descrito em `CARDAPIO_API_PROJECT.md`; métricas técnicas podem ser adicionadas sem alterar esse contrato.

## Fora da arquitetura atual

Frontend, geração de imagem QR, pagamentos, uploads, WebSocket, notificações, Redis e relatórios de vendas não fazem parte da réplica fiel especificada.
