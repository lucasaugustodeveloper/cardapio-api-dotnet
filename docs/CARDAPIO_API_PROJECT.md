# Cardápio API

## Especificação para reprodução em outra stack

Este documento é uma especificação autossuficiente do comportamento implementado em 1º de dezembro de 2026. Os requisitos descritos aqui definem o que deve ser reproduzido. Recursos listados ao final como ausentes não fazem parte da implementação atual.

## 1. Propósito e escopo

Backend HTTP para um restaurante: expõe cardápio público, aceita pedidos avulsos e pedidos individuais de participantes em uma mesa identificada por token QR, permite que a equipe conduza os pedidos da aprovação à entrega e controla a conta da mesa até o fechamento. Não há pagamento online. O código gera o **token e o caminho** `/mesa/{token}` para cada mesa; a interface web e a imagem do QR Code pertencem a outro sistema.

O serviço alvo da réplica é uma API ASP.NET Core em .NET 10 com SQL Server. A implementação de referência NestJS usa PostgreSQL, mas isso não altera o contrato funcional reproduzido. Todas as rotas HTTP da API usam obrigatoriamente o prefixo `/api`; a raiz funcional é `GET /api`, o health check é `GET /api/health` e o login é `POST /api/auth/login`. A raiz retorna `{"name":"Cardápio API - .net core","version":"0.1.0","message":"Enjoy then silence..."}`. O health check retorna somente `{"status":"ok"}` e não expõe estado interno. A API usa validação de entrada, autenticação JWT, cookies de renovação, políticas por perfil, OpenAPI e limite global de 100 requisições por 60 segundos. O caminho `/mesa/{token}` é relativo ao frontend e não é uma rota da API.

## 2. Instalação e configuração local

Pré-requisitos da implementação de referência: Node.js compatível com NestJS 12, pnpm/Corepack, Docker Compose para PostgreSQL 17 e OpenSSL. Uma réplica em outra stack pode usar ferramentas equivalentes; a réplica .NET deste repositório usa SQL Server.

```bash
corepack enable
pnpm install
docker compose up -d postgres
crie um arquivo `.env` com as variáveis abaixo
openssl rand -base64 32          # coloque o resultado em JWT_SECRET no .env
pnpm exec prisma generate
pnpm exec prisma migrate deploy
pnpm run start:dev
```

Para desenvolvimento local da implementação de referência, configure PostgreSQL em `localhost:5432`, banco `cardapio`, usuário e senha `postgres`. Na réplica .NET, configure `ConnectionStrings__Default` para SQL Server e `JWT_SECRET` com **mínimo de 32 bytes**. Testes de integração da réplica .NET devem usar um banco SQL Server exclusivo, configurado separadamente (por exemplo, `ConnectionStrings__Test`), sem apontar para o banco principal; migrations e limpeza dos testes só podem executar nesse banco dedicado. Para criar dados de demonstração após aplicar as migrations da referência, execute `pnpm db:seed`. Esse seed é repetível, usa credenciais previsíveis e deve ficar restrito ao ambiente local. Arquivos `.env` contêm configuração local e não devem ser publicados.

Na réplica .NET, aplique primeiro as migrations ao banco de `ConnectionStrings__Default` e execute `dotnet run --project src/Cardapio.Api/Cardapio.Api.csproj -- --seed-demo` para criar dados demonstrativos. O comando é restrito a `Development`, repetível e transacional. Cria o OWNER `admin@example.com` / `CardapioDemo2026!`, o WAITER `garcom@example.com` / `CardapioGarcom2026!`, categoria/produto, mesa, conta/sessão, participante e pedido. Os tokens previsíveis QR `mesa-demo-token-2026`, participante `participante-demo-token-2026` e tracking `pedido-demo-token-2026` são exclusivos para desenvolvimento. O seed não aplica migrations nem é executado no startup normal.

| Variável | Função | Padrão / exigência |
| --- | --- | --- |
| `DATABASE_URL` | Conexão PostgreSQL usada pelo Prisma da implementação de referência | Obrigatória nessa implementação |
| `ConnectionStrings__Default` | Connection string do SQL Server usada pela réplica .NET | Obrigatória na réplica .NET |
| `JWT_SECRET` | Assinatura dos access tokens HS256 | Obrigatória, mínimo 32 bytes |
| `PORT` | Porta HTTP | `3035`, inteiro de 1 a 65535 |
| `NODE_ENV` | Ativa cookie `Secure` em produção | `development` local; `production` no servidor |
| `CORS_ORIGINS` | Lista de origens HTTP(S) separadas por vírgula | `http://localhost:5173` em desenvolvimento; obrigatória em produção |
| `AUTH_COOKIE_SAME_SITE` | Política do cookie de refresh | `strict`; `none` somente em produção com origens CORS HTTPS |
| `DevelopmentOwner:Email` / `DevelopmentOwner:Password` | Provisionamento repetível do OWNER local da réplica .NET | Ambas opcionais, obrigatórias em par, somente em Development; senha de 12 a 128 caracteres |

Cada entrada em `CORS_ORIGINS` deve ser uma origem exata, sem caminho ou barra final. CORS aceita credenciais e os headers `Authorization`, `X-Order-Tracking-Token` e `X-Table-Participant-Token`. `POST /auth/refresh` e `POST /auth/logout` exigem um header `Origin` presente na lista permitida. Em produção, o cookie de refresh é `Secure`; para frontend e API em sites distintos, `SameSite=none` pode ser necessário e exige que todas as origens CORS usem HTTPS. O HTTPS pode terminar no proxy antes de chegar ao processo da API. Em domínios sob o mesmo site, `strict` é a configuração preferida pelo projeto.

O Swagger está em `GET /docs` e o documento OpenAPI em `GET /docs-json`. A réplica .NET descreve Bearer, cookie `refresh_token`, `X-Table-Participant-Token` e `X-Order-Tracking-Token` como esquemas nas operações correspondentes; o QR é um parâmetro de caminho. Refresh e logout documentam o header `Origin` obrigatório.

## 3. Comandos disponíveis

| Comando | Efeito |
| --- | --- |
| `pnpm run start` | Inicia pelo Nest CLI |
| `pnpm run start:dev` | Inicia com recarga automática |
| `pnpm run start:debug` | Inicia em modo debug com recarga |
| `pnpm run build` | Compila para `dist/` |
| `pnpm run start:prod` | Executa `dist/main` |
| `pnpm run deploy` | Executa o comando de deploy do Nest CLI |
| `pnpm db:seed` | Gera o Prisma Client e executa o seed local |
| `pnpm exec prisma generate` | Gera o cliente de acesso ao banco |
| `pnpm exec prisma migrate deploy` | Aplica as migrations existentes |
| `pnpm run lint` | Executa Oxlint com análise de tipos nos fontes e testes |
| `pnpm run format` | Formata arquivos TypeScript de aplicação e testes com Prettier |
| `pnpm test` / `pnpm run test:watch` | Testes Vitest uma vez / em observação |
| `pnpm run test:cov` | Testes com cobertura |
| `pnpm run test:e2e` | Testes de integração HTTP com configuração própria |
| `pnpm run test:debug` | Vitest com depurador |

O deploy de referência no Render instala dependências com lockfile, gera o cliente de banco, aplica migrations, compila e executa `start:prod`. Configure as variáveis de ambiente no serviço. O Docker Compose local sobe apenas PostgreSQL 17; a API é iniciada separadamente.

## 4. Componentes funcionais

Uma implementação equivalente deve conter os seguintes componentes, independentemente da linguagem ou da organização física do código:

| Componente | Responsabilidade |
| --- | --- |
| Inicialização e configuração | Validar ambiente, abrir conexão SQL Server na réplica .NET, expor HTTP, configurar CORS, validação de entrada, documentação OpenAPI e limite de requisições |
| Autenticação e autorização | Login, access tokens, refresh rotativo, logout, identificação do usuário e controle por perfil |
| Administração do cardápio | Categorias, produtos, disponibilidade, paginação e remoção lógica |
| Pedidos | Criação pública, snapshots de preço, acompanhamento, transições de estado e indicadores operacionais |
| Mesas e sessões | Credenciais QR, visitas, participantes, cestas individuais e envio de pedidos individuais |
| Contas de mesa | Solicitação e fechamento por garçom, totais e discriminação por participante |
| Persistência | Entidades relacionais, índices, unicidade, transações, locks e histórico de alterações |
| Testes e exemplos | Testes unitários e de integração para regras, permissões, concorrência e contratos HTTP; exemplos executáveis de chamadas |

## 5. Modelo de dados que outra stack deve preservar

Todos os IDs principais são UUIDs. A tabela abaixo especifica as entidades, relações e restrições necessárias.

| Entidade | Campos e relações essenciais |
| --- | --- |
| `User` | Nome, email único, hash de senha, perfil `OWNER`/`MANAGER`/`WAITER`/`KITCHEN`; registra aprovações e fechamentos |
| `RefreshToken`, `RefreshTokenFamily` | Rotação, expiração, uso e revogação de sessões |
| `Category` | Nome e produtos; exclusão é impedida enquanto houver produtos vinculados |
| `Product` | Nome, descrição opcional, preço em **centavos inteiros**, disponibilidade, categoria obrigatória e `deletedAt` para remoção lógica |
| `DiningTable` | Rótulo, estado ativo e hash único do token QR; exclusão lógica desativa e revoga o token |
| `TableAccount` | Conta de uma visita; estados `OPEN`, `CLOSE_REQUESTED`, `CLOSED`; uma conta ativa por mesa; total final e garçom do fechamento |
| `TableOrderSession` | Sessão compartilhada ligada à conta e mesa; uma sessão ativa por mesa; `revision` para concorrência |
| `TableOrderParticipant` | Nome, observação, hash de token próprio, estado ativo, cesta e pedidos individuais |
| `TableOrderItem` | Produto, quantidade e observação na cesta; único por participante + produto |
| `Order` | Cliente/participante, mesa/sessão opcionais, estado, subtotal/total em centavos, hash do token de acompanhamento, responsável e horários da aprovação/preparo |
| `OrderItem` | Quantidade e **snapshots** de nome, preço, total de linha, participante e observação no momento do envio |

Preços de entrada e saída do cadastro de produtos são em reais (`price`, até duas casas, maior que zero); persistência, pedidos e contas usam inteiros `*Cents`. O limite por produto e pedido é `2.147.483.647` centavos. Totais de conta usam inteiro largo no banco e só são convertidos para número JSON se forem seguros. Alterações posteriores no produto não modificam os snapshots de pedidos existentes.

Tokens QR, de participante e de acompanhamento são aleatórios, retornados em texto somente na emissão, e persistidos como SHA-256. O caminho `/mesa/{token}` retornado ao criar/rotacionar mesa é relativo ao **frontend**; não há rota `/mesa/...` nesta API.

## 6. Contrato HTTP

Todas as rotas listadas nesta seção devem ser publicadas sob `/api`. Por exemplo, `POST /auth/login` nesta tabela corresponde a `POST /api/auth/login`. `Bearer` significa `Authorization: Bearer <accessToken>`; `participante` significa `X-Table-Participant-Token`; `acompanhamento` significa `X-Order-Tracking-Token`. Os corpos de erro seguem o formato padrão de API (`statusCode`, `message`, `error`), às vezes com `code` ou `unavailableProductIds`. Entradas inválidas retornam 400; credencial inválida, 401/404 conforme rota; perfil proibido, 403; conflito de estado/concorrência, 409; total fora da faixa, 422.

### Fundação HTTP

| Método e rota | Acesso | Entrada | Saída |
| --- | --- | --- | --- |
| `GET /` | Público | Sem body, query ou credencial obrigatórios | 200 `application/json`: `{"name":"Cardápio API - .net core","version":"0.1.0","message":"Enjoy then silence..."}` |
| `GET /health` | Público | Sem body, query ou credencial obrigatórios | 200 `application/json`: `{"status":"ok"}`; não inclui dependências, configuração ou diagnóstico interno |

O prefixo `/api` é aplicado em runtime; portanto as rotas acima são publicadas em `/api` e `/api/health`. Rotas não publicadas, inclusive `/` sem prefixo e o endpoint removido `/weatherforecast`, retornam 404. O documento OpenAPI de desenvolvimento é publicado em `/openapi/v1.json`.

### Autenticação e equipe

| Método e rota | Acesso | Entrada / resultado |
| --- | --- | --- |
| `POST /auth/login` | Público | `{email,password}` → `{accessToken,tokenType:"Bearer",expiresIn,role}` e cookie `refresh_token`; email válido e senha com 12–128 caracteres |
| `POST /auth/refresh` | Cookie + Origin permitido | Cookie `refresh_token` rotativo; retorna o mesmo formato do login; token expirado, revogado ou reutilizado → 401 |
| `POST /auth/logout` | Origin permitido | Revoga a família do refresh quando presente, limpa cookie; 204 mesmo sem cookie válido |
| `GET /team-members` | OWNER, MANAGER | Lista objetos `{id,name,email,role,isActive}` para MANAGER/WAITER/KITCHEN; sem OWNER nem hashes de senha |
| `POST /team-members` | OWNER, MANAGER | `{name,email,password,role}`; nome de 1–120 caracteres, email válido, senha de 12–128; role só MANAGER/WAITER/KITCHEN; 201 `{id,name,email,role,isActive}`; email duplicado → 409 `EMAIL_ALREADY_IN_USE` |

Access token HS256 dura 15 minutos e identifica o usuário pelo UUID e perfil atual. Refresh tem janela deslizante de 7 dias e limite absoluto de 30 dias; reutilizar um refresh já consumido revoga sua família inteira. O cookie é HttpOnly, caminho `/api/auth` (para ser enviado às rotas publicadas com prefixo obrigatório `/api`), `Secure` em produção e `SameSite` configurável. Entradas inválidas retornam 400; credenciais inválidas, 401; perfil sem acesso, 403; email duplicado, 409 `EMAIL_ALREADY_IN_USE`. O usuário OWNER inicial é criado pelo seed ou por provisionamento externo, não por endpoint público. Na réplica .NET, configurar `DevelopmentOwner:Email` e `DevelopmentOwner:Password` provisiona esse usuário de forma repetível somente em Development.

### Cardápio

| Método e rota | Acesso | Entrada / resultado |
| --- | --- | --- |
| `GET /categories`, `GET /categories/:id` | Público; bearer opcional | Categoria com produtos; público e equipe operacional veem só produtos disponíveis e ativos |
| `POST /categories`, `PUT /categories/:id`, `DELETE /categories/:id` | OWNER, MANAGER | `{name}` não vazio; exclusão com produto vinculado → 409 |
| `GET /products` | Público; bearer opcional | Filtros `name`, `categoryId`, `available`, `deleted`, `page`, `limit`; resposta `{items,meta:{page,limit,totalItems,hasNextPage}}` |
| `GET /products/:id` | Público; bearer opcional | Produto e categoria; produto indisponível/removido é invisível ao público |
| `POST /products` | OWNER, MANAGER | `{name,description?,price,available?,categoryId}` |
| `PUT /products/:id` | OWNER, MANAGER | Pelo menos um campo mutável; não atualiza produto removido |
| `DELETE /products/:id` | OWNER, MANAGER | Marca `deletedAt`; preserva pedidos históricos |

Busca por nome é parcial e ignora caixa. Paginação começa em 1, limite padrão e máximo 20. OWNER/MANAGER podem consultar indisponíveis e usar `deleted=true/false`; omitir `deleted` mostra ambos. Outros perfis veem apenas produtos disponíveis e não removidos. Um pedido não pode ser enviado com produto indisponível/removido.

As respostas de categoria têm o formato `{id,name,products}`. Cada produto contém `{id,name,description?,price,available,deletedAt?,category:{id,name}}`; valores nulos opcionais (`description` e `deletedAt`) podem ser omitidos. `price` é número JSON em reais com no máximo duas casas. A listagem de produtos é `{items,meta:{page,limit,totalItems,hasNextPage}}`, e cada item usa o mesmo formato de produto. Criar categoria/produto retorna 201; atualizar retorna 200; excluir produto logicamente e excluir categoria sem vínculos retornam 204. Produto ou categoria inexistente retorna 404; categoria com produto vinculado retorna 409.

Nome de categoria é obrigatório e limitado a 100 caracteres. Produto exige nome de 1–120 caracteres, `categoryId` existente e preço maior que zero, com até duas casas e no máximo `21.474.836,47`; campos opcionais são `description` (até 500 caracteres) e `available` (padrão `true`). `PUT /products/:id` aceita `name`, `description` (inclusive `null` para limpar), `price`, `available` e `categoryId`, exige ao menos um campo e não atualiza produto removido. Entrada inválida retorna 400 e preço acima do máximo retorna 422.

### Pedido avulso e operação

| Método e rota | Acesso | Entrada / resultado |
| --- | --- | --- |
| `POST /orders` | Público | `{customerName,items:[{productId,quantity}]}` → pedido `PENDING_WAITRESS` e `trackingToken` |
| `GET /orders/:id/tracking` | Token de acompanhamento | Status, data, total e linhas com preços congelados |
| `POST /orders/:id/participant-cancellation` | Token do participante criador | Cancela seu pedido QR antes de `PREPARING` |
| `GET /orders`, `GET /orders/:id` | Bearer, todos os perfis | Visão por perfil: WAITER só pendentes; KITCHEN só enviados/preparando; OWNER/MANAGER todos |
| `PATCH /orders/:id/status` | Bearer, todos os perfis | `{status}` conforme matriz abaixo; atualiza **um** pedido |
| `GET /orders/summary` | OWNER, MANAGER | Fila atual e métricas do período; `from` e `to` opcionais, sempre em par |
| `GET /orders/approvals/summary` | OWNER, MANAGER | Contagem de aprovações por garçom; filtros opcionais `from`, `to` |

O pedido avulso exige nome de 1 a 120 caracteres e 1 a 50 itens, cada quantidade de 1 a 99. Cria snapshots de preço e nome, sem vinculação a mesa. `trackingToken` é necessário para consulta pública; um ID isolado não basta. Não há chave de idempotência para criação.

Contratos de pedido avulso:

- `POST /orders` recebe `{customerName,items:[{productId,quantity}]}`. Responde `201` com `{id,customerName,status,subtotalCents,totalCents,createdAt,items,trackingToken}`. Cada elemento de `items` contém `{productName,unitPriceCents,unitPrice,quantity,lineTotalCents}`; `unitPrice` é reais como número JSON. O token aparece somente nesta resposta. Nome vazio/fora do limite, lista vazia/maior que 50, quantidade fora de 1–99 ou produto inexistente retornam `400`; a resposta inclui `unavailableProductIds` para produtos inexistentes, indisponíveis ou removidos. Total acima de `2.147.483.647` centavos retorna `422`.
- `GET /orders/:id/tracking` exige `X-Order-Tracking-Token`. Responde `200` com `{status,createdAt,totalCents,items}`; as linhas repetem os snapshots financeiros e de nome. Token ausente ou inválido retorna `401`; a resposta nunca repete o token.
- `GET /orders` responde `200` com uma lista de pedidos. `GET /orders/:id` responde o mesmo objeto para um pedido visível ao perfil e `404` quando inexistente ou fora da fila visível. Nenhum desses endpoints revela o token de tracking.
- `PATCH /orders/:id/status` recebe `{status}` e responde `200` com o pedido atualizado. Campo ausente ou destino desconhecido retorna `400`, transição não autorizada pelo perfil retorna `403`, estado terminal/transição inválida ou corrida retorna `409`; ID inexistente retorna `404`.
- `GET /orders/summary` responde `{from,to,totalOrders,pendingApprovalCount,waitingForPreparationCount,preparingCount,averageApprovalTimeMs,averageQueueTimeMs,averagePreparationTimeMs}`. Médias estão em milissegundos e são `null` sem amostras. `totalOrders` inclui cancelados no período; contagens de fila são globais.
- `GET /orders/approvals/summary` responde `{from,to,totalApprovals,approvals:[{waiterId,waiterName,approvals}]}` e agrupa aprovações registradas por usuários de perfil `WAITER`.

Os resumos aceitam `from` e `to` juntos, como ISO 8601 com fuso explícito; `from` é inclusivo e `to` exclusivo. Par incompleto, data inválida, ausência de fuso ou intervalo vazio/invertido retorna `400`. Sem filtros, o período é o dia corrente em `America/Sao_Paulo`.

| Estado atual → destino | Perfis permitidos |
| --- | --- |
| `PENDING_WAITRESS` → `SENT_TO_KITCHEN` | OWNER, MANAGER, WAITER |
| `SENT_TO_KITCHEN` → `PREPARING` | OWNER, MANAGER, KITCHEN |
| `PREPARING` → `READY` | OWNER, MANAGER, KITCHEN |
| `READY` → `DELIVERED` | WAITER |
| `PENDING_WAITRESS` ou `SENT_TO_KITCHEN` → `CANCELLED` | OWNER, MANAGER, WAITER; ou participante dono do pedido QR |

Os estados `DELIVERED` e `CANCELLED` são terminais. A aprovação registra usuário, perfil e horário; início de preparo e conclusão registram horários. Atualizações condicionais pelo estado atual impedem transições concorrentes indevidas.

O resumo operacional considera por padrão o dia atual em `America/Sao_Paulo`; `from` é inclusivo e `to` exclusivo, ambos ISO 8601 com fuso explícito. Contagens da fila (`pendingApprovalCount`, `waitingForPreparationCount`, `preparingCount`) são globais e **não** filtradas pelo período. `totalOrders` conta pedidos criados no período, inclusive cancelados. As três médias em milissegundos medem espera por aprovação de garçom, fila da cozinha e preparo; retornam `null` sem amostras.

### Mesas, sessões e conta

| Método e rota | Acesso | Entrada / resultado |
| --- | --- | --- |
| `GET /tables/resolve/:token` | Público | `{label}` se token QR aponta para mesa ativa; token desconhecido, rotacionado, desativado ou removido → 404 |
| `GET /tables` | OWNER, MANAGER | `active` opcional (`true`/`false`); `from` e `to` opcionais em ISO 8601 com fuso, exigidos juntos e com `from < to`. Filtra pelo último fechamento no intervalo `[from,to)`; retorna `[{id,label,active,createdAt,updatedAt,lastClosedAt}]`, exclui removidas; entrada inválida → 400 |
| `POST /tables` | OWNER, MANAGER | `{label}` de 1–80 caracteres não brancos → 201 `{id,label,menuUrl}`; `menuUrl` relativo `/mesa/{token}`. Token em claro aparece só nessa emissão; tabela persiste apenas hash SHA-256. Entrada inválida → 400 |
| `PATCH /tables/:id/deactivate` | OWNER, MANAGER | Desativa mesa; 204. QR deixa de resolver e novas entradas são recusadas; ID ausente/removido → 404 |
| `PATCH /tables/:id/qr-token` | OWNER, MANAGER | Revoga token anterior e retorna 200 `{id,label,menuUrl}` com token aleatório novo; ID ausente/removido → 404 |
| `DELETE /tables/:id` | OWNER, MANAGER | Exclusão lógica: desativa e revoga token; 204; ID ausente/removido → 404 |
| `POST /table-order-sessions` | Público com token QR | `{tableToken,name}` com nome de 1–120 caracteres não brancos → 201 `{sessionId,participantId,participantToken,revision}`; mesa/token inválido → 404, conta que não aceita entrada → 409. Primeira entrada cria conta `OPEN` e sessão atomicamente; entradas seguintes juntam-se à sessão ativa. Persiste somente hash SHA-256 do token individual |
| `GET /table-order-sessions/:sessionId` | Token do participante (`X-Table-Participant-Token`) | 200 `{id,tableId,accountId,revision,participants,orders,basketTotalCents}`; `participants[]` contém `{id,name,observation?,basket[]}` e cada item `{id,productId,productName,quantity,observation?,lineTotalCents}`. Inclui somente participantes ativos; token ausente → 401, token/sessão incompatível → 404 |
| `POST /table-order-sessions/:sessionId/items` | Token do participante e `If-Match: "{revision}"` | `{productId,quantity,observation?}`; quantidade 1–99 e observação até 500 caracteres. Insere/atualiza produto na **própria** cesta; retorna 200 `{session,itemId}`. Produto indisponível/removido → 409 |
| `PUT /table-order-sessions/:sessionId/participants/me/observation` | Token do participante e `If-Match: "{revision}"` | `{observation}` com até 500 caracteres; string vazia limpa e retorna a sessão atualizada |
| `DELETE /table-order-sessions/:sessionId/items/:itemId` | Token do participante e `If-Match: "{revision}"` | Remove item da própria cesta; 204; item de outra pessoa/inexistente → 404 |
| `POST /table-order-sessions/:sessionId/leave` | Token do participante e `If-Match: "{revision}"` | Desativa participante e limpa sua cesta atomicamente; 204 |
| `POST /table-order-sessions/:sessionId/orders` | Token do participante (`X-Table-Participant-Token`) | Sem body; transforma só sua cesta em pedido individual e retorna `201` com o pedido e `trackingToken` |
| `POST /table-order-sessions/:sessionId/confirm` | Token do participante (`X-Table-Participant-Token`) | Alias legado, mesmo efeito e resposta de envio, acrescentando `confirmed:true` |
| `GET /table-order-sessions/:sessionId/account` | Token do participante | Conta pública da visita, mesmo após fechamento |
| `POST /table-order-sessions/:sessionId/close-request` | Token do participante | Solicita fechamento após esvaziar todas as cestas ativas |
| `GET /tables/:tableId/orders` | OWNER, MANAGER, WAITER | `200 {orders:[...],totalCents}` com pedidos não cancelados da conta ativa, inclusive pendentes |
| `POST /tables/:tableId/orders/send-to-kitchen` | OWNER, MANAGER, WAITER | Sem body; aprova todos os pendentes da conta ativa e retorna `200 {affectedCount}` |
| `POST /tables/:tableId/orders/cancel` | OWNER, MANAGER, WAITER | Sem body; cancela pedidos `PENDING_WAITRESS`/`SENT_TO_KITCHEN` da conta ativa e retorna `200 {affectedCount}` |
| `GET /tables/account-close-requests` | WAITER | Lista contas que aguardam fechamento |
| `GET /tables/:tableId/account` | WAITER | Conta ativa e valores discriminados por pessoa |
| `POST /tables/:tableId/account/close` | WAITER | Fecha conta solicitada, congela total, libera mesa para visita futura |

Contratos de conta:

- `GET /table-order-sessions/:sessionId/account` exige `X-Table-Participant-Token` e responde `200 {accountId,status,totalCents,orders}`. `status` é `OPEN`, `CLOSE_REQUESTED` ou `CLOSED`; `totalCents` soma pedidos não cancelados da visita, inclusive pedidos pendentes; `orders` contém somente pedidos não cancelados aprovados por um usuário de perfil `WAITER`, no formato completo de pedido e snapshots usado por `GET /tables/:tableId/orders`. A conta continua consultável com o token de participante depois do fechamento. Token ausente retorna `401`; token/sessão incompatível retorna `404`; total que não possa ser representado com segurança em JSON retorna `422`.
- `POST /table-order-sessions/:sessionId/close-request` não recebe body e usa o mesmo token. Responde `200` com a visão pública da conta após a solicitação. Se qualquer cesta de participante ativo ainda tiver itens, retorna `409`; estado já fechado retorna `409`. A primeira solicitação muda para `CLOSE_REQUESTED`; solicitações repetidas nesse estado são idempotentes. Novos envios retornam `409`.
- `GET /tables/account-close-requests` é exclusivo de `WAITER` e responde `200` com uma lista de `{tableId,accountId,tableLabel,requestedAt,totalCents}`. Outros perfis recebem `403`.
- `GET /tables/:tableId/account` é exclusivo de `WAITER` e responde `200 {accountId,status,totalCents,orders,totalsByPerson}`. `totalsByPerson` contém `{participantId,participantName,totalCents}` para cada participante que tenha pedido não cancelado, agrupado por ID; inclui pedidos pendentes no total individual, embora `orders` só mostre pedidos aprovados por WAITER. Mesa sem conta ativa retorna `404`.
- `POST /tables/:tableId/account/close` é exclusivo de `WAITER`, não recebe body e responde `200` com a visão de garçom da conta fechada. Exige `CLOSE_REQUESTED`; conta em `OPEN` retorna `409` e mesa sem conta ativa retorna `404`. Congela em `FinalTotalCents` o total dos pedidos não cancelados e encerra a sessão ativa na mesma transação. A mesa pode então iniciar outra visita, preservando a conta anterior e sua consulta pública.

O primeiro participante que entra por QR cria uma conta `OPEN` e uma sessão ativa; outros entram na mesma sessão. Cada participante tem token próprio e só altera sua cesta. A sessão mostra as cestas dos participantes ativos, mas **cada envio gera um pedido separado**; ninguém precisa confirmar a cesta dos demais. Quantidade por item: 1 a 99; observação por item e por participante: até 500 caracteres. Toda alteração na sessão, inclusive entrada de participante, incrementa `revision`. Escritas levam a revisão lida no cabeçalho `If-Match` como ETag forte entre aspas (por exemplo, `If-Match: "3"`); ausência/formato inválido retorna 400 e revisão antiga/conflito concorrente retorna 409 sem aplicar alteração parcial.

O envio individual não recebe body nem `If-Match`; exige `X-Table-Participant-Token` válido para a sessão. Responde `201` com `{id,customerName,status,subtotalCents,totalCents,createdAt,items,trackingToken}`; o estado inicial é `PENDING_WAITRESS`. Cada item da resposta inclui snapshots `{participantId,participantName,productName,unitPriceCents,unitPrice,quantity,observation,lineTotalCents}`; `unitPrice` é reais como número JSON. O tracking token em claro aparece somente nessa resposta e seu SHA-256 é persistido. Envio sem token retorna 401; sessão/participante inválido retorna 404; cesta vazia, conta que não está `OPEN` ou produto que ficou indisponível/removido retorna 409; total acima de `2.147.483.647` centavos retorna 422. O pedido e a remoção dos itens da cesta ocorrem na mesma transação; falha mantém a cesta e não cria pedido. O alias `/confirm` responde o mesmo objeto com `confirmed:true`.

`GET /tables/:tableId/orders` retorna `{orders,totalCents}`; cada pedido usa os mesmos campos e snapshots, mas nunca contém token de tracking. Mesa sem conta ativa retorna 404. As duas operações em lote não recebem body e respondem `{affectedCount}`; lote sem itens elegíveis responde `200` com zero. Em envio para cozinha, cada pedido recebe estado `SENT_TO_KITCHEN` e auditoria de usuário/perfil/horário. Cancelamento em lote só considera `PENDING_WAITRESS` e `SENT_TO_KITCHEN`. OWNER, MANAGER e WAITER podem listar e executar lotes; demais perfis recebem 403. Cada lote usa uma transação: se um item mudar ou uma atualização falhar, toda a operação é revertida e retorna conflito (ou erro interno em falha inesperada).

A conta soma todos os pedidos da visita que não foram cancelados, inclusive os ainda pendentes. Nas respostas de conta (`/account` público e do garçom), `orders[]` exibe **somente pedidos aprovados por usuário com perfil WAITER** e não cancelados; o total pode, portanto, superar a soma dos itens visíveis. `totalsByPerson` na visão do garçom usa o ID do participante para separar pessoas com o mesmo nome. O pedido de fechamento exige todas as cestas ativas vazias, passa a conta para `CLOSE_REQUESTED` e bloqueia novos envios. Apenas WAITER fecha; o total final é congelado, sem registrar pagamento. As operações em lote são transacionais: uma mudança concorrente impede atualização parcial.

## 7. Exemplos de uso local

Após executar o seed de demonstração, o usuário local é `admin@example.com` / `CardapioDemo2026!`, o token QR é `mesa-demo-token-2026`, o token do participante é `participante-demo-token-2026` e o token do pedido de exemplo é `pedido-demo-token-2026`. Use essas credenciais somente em desenvolvimento. Um seed equivalente pode criar os mesmos dados ou dados com identificadores diferentes, desde que permita executar os fluxos abaixo.

```bash
# Confirmar que a API está disponível
curl http://localhost:3035/api

# Obter access token; guardar accessToken retornado para as rotas administrativas
curl -X POST http://localhost:3035/api/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"email":"admin@example.com","password":"CardapioDemo2026!"}'

# Consultar cardápio público paginado
curl 'http://localhost:3035/api/products?name=suco&available=true&page=1&limit=10'

# Identificar mesa pelo QR
curl http://localhost:3035/api/tables/resolve/mesa-demo-token-2026

# Entrar na sessão; guardar sessionId e participantToken retornados
curl -X POST http://localhost:3035/api/table-order-sessions \
  -H 'Content-Type: application/json' \
  -d '{"tableToken":"mesa-demo-token-2026","name":"João"}'

# Acompanhar o pedido demonstrativo por token, sem login
curl http://localhost:3035/api/orders/80000000-0000-4000-8000-000000000001/tracking \
  -H 'X-Order-Tracking-Token: pedido-demo-token-2026'
```

Para enviar uma cesta criada na sessão: `POST /table-order-sessions/{sessionId}/items` com o header de participante e `{productId,quantity}`, seguido de `POST /table-order-sessions/{sessionId}/orders` com o mesmo header. Para aprovar o pedido: `PATCH /orders/{orderId}/status` com Bearer de WAITER e `{ "status": "SENT_TO_KITCHEN" }`. Refresh e logout usam o cookie HttpOnly `refresh_token`; clientes HTTP devem manter um cookie jar entre chamadas.

## 8. Critérios de equivalência para outra stack

1. Reproduzir schema, relações, unicidade, snapshots financeiros e histórico de migrations; dinheiro persistido em centavos.
2. Expor os mesmos caminhos, métodos, formatos de entrada/saída, códigos de erro e visibilidade por perfil. Gerar OpenAPI a partir da implementação e comparar com `/docs-json`.
3. Aplicar a matriz de estados de pedido e a distinção entre pedido avulso, cesta de sessão, pedido individual e conta da visita.
4. Preservar tokens opacos com hash SHA-256 no banco, JWT curto, refresh rotativo em cookie HttpOnly, checagem de Origin e CORS por allowlist.
5. Garantir atomicidade em envio de cesta, ações em lote e fechamento; serializar operações da mesma mesa/conta e detectar revisão de sessão desatualizada.
6. Reproduzir filtros públicos/administrativos, paginação, regra de pedidos visíveis na conta, total por pessoa e métricas com fuso `America/Sao_Paulo`.
7. Validar por testes unitários e de integração para cada regra, contrato HTTP, fluxo de autenticação, permissões e concorrência descritos neste documento. Manter exemplos executáveis para os fluxos de login, cardápio, pedido, mesa e fechamento de conta.

Funcionalidades descritas em documentos de planejamento mas **ausentes da implementação**: frontend, imagem de QR Code, fotos e uploads, modificadores, traduções, tags dietéticas, pagamentos, WebSocket, notificações, cache Redis, recuperação de senha e relatório de vendas. Não são requisitos para uma réplica fiel desta API.
