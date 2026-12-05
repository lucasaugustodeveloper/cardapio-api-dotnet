# Roadmap de implementação

## Objetivo e estado

Este roadmap decompõe o produto definido em `docs/PRD.md`, `docs/ARCHITECTURE.md`, `docs/DESIGN.md`, `docs/RULES.md` e `docs/TASKS.md` em entregas pequenas, revisáveis e verificáveis. A FASE 0 estabelece o scaffold ASP.NET Core/.NET 10 em camadas, remove `/weatherforecast` e define os contratos públicos iniciais. A FASE 2 trata do domínio e da persistência, sem publicar novas rotas HTTP; os contratos de entrada/saída das rotas funcionais permanecem definidos em `docs/CARDAPIO_API_PROJECT.md` para as fases que as implementam.

Cada caixa representa um resultado independente. Uma tarefa só deve ser marcada como concluída quando seu critério estiver satisfeito. Itens de teste são tarefas explícitas; não presumir que a implementação de um endpoint incluiu validação, autorização, documentação ou cobertura de teste.

## Bloqueios de documentação a resolver primeiro

- [x] Definir `/api` como prefixo obrigatório de todas as rotas HTTP da API e alinhar os documentos principais. **Aceite:** exemplos e especificações indicam `/api`; `/mesa/{token}` permanece caminho do frontend, não rota da API.
- [x] Revisar os links entre os documentos principais. **Aceite:** todos os links relativos apontam para os arquivos existentes após a organização final.

## Fase 0 — Base de desenvolvimento

- [x] Remover o endpoint demonstrativo `GET /weatherforecast`. **Aceite:** a rota deixa de aparecer no runtime e no OpenAPI.
- [x] Definir a resposta da rota raiz `GET /api`. **Aceite:** `200 application/json` com `{"name":"Cardápio API - .net core","version":"0.1.0","message":"Enjoy then silence..."}`, documentado e coberto por verificação HTTP.
- [x] Definir endpoint de saúde `GET /api/health`. **Aceite:** `200 application/json` com somente `{"status":"ok"}`, sem configuração, segredo ou estado interno sensível.
- [x] Criar solução .NET com projetos/camadas de API, aplicação, domínio e infraestrutura. **Aceite:** API referencia aplicação/domínio via camadas; infraestrutura referencia contratos de aplicação e domínio.
- [x] Criar projeto de testes unitários. **Aceite:** executa vazio no comando documentado.
- [x] Criar projeto de testes de integração HTTP. **Aceite:** inicia host de teste e executa chamadas HTTP de ponta a ponta para raiz/health; confirma rotas removidas e OpenAPI.
- [x] Definir convenções de namespaces, pastas, nullable e tratamento assíncrono. **Aceite:** registradas em `docs/CONVENTIONS.md` e scaffold ajustado.
- [ ] Criar configuração local do SQL Server 2022. **Aceite:** Compose sobe somente o banco e persiste dados em volume local. Configuração está implementada e validada; falta confirmar inicialização do container com credencial local.
- [x] Atualizar README com os comandos reais de inicialização do banco e API. **Aceite:** instruções correspondem ao estado entregue.
- [x] Fixar e verificar dependências estáveis compatíveis com .NET 10. **Aceite:** versões fixas sem sufixo pré-release e restore/build sem alertas de vulnerabilidade conhecidos.

## Fase 1 — Configuração e fronteira HTTP

- [x] Ler `ConnectionStrings__Default` da configuração SQL Server. **Aceite:** ausência, string malformada ou sem servidor interrompe startup com erro sem revelar credenciais.
- [x] Ler e validar `JWT_SECRET`. **Aceite:** ausência ou menos de 32 bytes UTF-8 interrompe startup; segredo não aparece em mensagens/logs.
- [x] Validar `PORT` como inteiro entre 1 e 65535 (padrão 3035). **Aceite:** inválido é rejeitado com mensagem de configuração segura.
- [x] Validar `NODE_ENV`/`ASPNETCORE_ENVIRONMENT`. **Aceite:** apenas Development/Test/Staging/Production são reconhecidos e conflitos são rejeitados.
- [x] Implementar parser de `CORS_ORIGINS`. **Aceite:** aceita apenas origens HTTP(S) exatas, rejeita path/barra/query/fragmento/duplicatas e exige lista em produção.
- [x] Validar `AUTH_COOKIE_SAME_SITE`. **Aceite:** aceita Strict/Lax/None; None só em produção com HTTPS indicado por `ASPNETCORE_HTTPS_PORT` ou `ASPNETCORE_URLS`.
- [x] Configurar serialização JSON camelCase. **Aceite:** contratos e envelopes expõem nomes esperados independentemente dos nomes C#.
- [x] Criar middleware de erro para validação. **Aceite:** validação retorna 400 em `{statusCode,message,error}`.
- [x] Criar mapeamento de erro para não autenticado. **Aceite:** retorna 401 no envelope documentado.
- [x] Criar mapeamento de erro para autorização negada. **Aceite:** retorna 403 no envelope documentado.
- [x] Criar mapeamento de conflito de domínio/concorrência. **Aceite:** retorna 409 e preserva `code` quando definido.
- [x] Criar mapeamento de valores fora de faixa. **Aceite:** retorna 422 no envelope documentado.
- [x] Configurar CORS com credenciais e headers permitidos `Authorization`, `Content-Type`, `X-Order-Tracking-Token` e `X-Table-Participant-Token`. **Aceite:** só origens exatas da allowlist recebem permissão CORS e headers não listados não são concedidos.
- [x] Exigir `Origin` permitido em refresh. **Aceite:** ausente ou não permitido retorna 403 `ORIGIN_NOT_ALLOWED`.
- [x] Exigir `Origin` permitido em logout. **Aceite:** ausente ou não permitido retorna 403 `ORIGIN_NOT_ALLOWED`.
- [x] Configurar limite global de 100 requisições por janela de 60 segundos. **Aceite:** a 101ª requisição recebe 429 no envelope e o limite atravessa rotas.
- [x] Configurar OpenAPI para descrever rotas, esquemas e erros. **Aceite:** `/docs-json` inclui caminhos, esquema camelCase e respostas 400/401/403/409/422/429.
- [x] Publicar a interface/documento OpenAPI nas rotas decididas no bloqueio documental. **Aceite:** `/docs` (Swagger UI) e `/docs-json` respondem em desenvolvimento; interface e documentos não são publicados fora de desenvolvimento.
- [x] Implementar logs estruturados com identificador de correlação. **Aceite:** `X-Correlation-ID` é validado/gerado, retornado e incluído no escopo de logs sem registrar conteúdo de exceções/segredos.

## Fase 2 — Persistência e domínio

- [x] Selecionar e documentar a estratégia estável de acesso a SQL Server para .NET 10. **Aceite:** dependência aprovada pelas regras e sem versão RC.
- [x] Criar conexão/escopo de persistência por requisição. **Aceite:** contexto scoped é liberado com o escopo; conexão abre sob demanda.
- [x] Definir mecanismo de migrations. **Aceite:** migrations versionadas aplicadas em banco vazio dedicado.
- [x] Criar entidade `User` com UUID, nome, email, hash de senha e perfil. **Aceite:** email tem constraint única e perfil limitado a OWNER/MANAGER/WAITER/KITCHEN.
- [x] Criar entidades `RefreshToken` e `RefreshTokenFamily`. **Aceite:** suportam expiração, rotação, uso, revogação e limite absoluto.
- [x] Criar entidade `Category`. **Aceite:** UUID e relação para produtos.
- [x] Criar entidade `Product`. **Aceite:** UUID, categoria obrigatória, disponibilidade, `deletedAt` e preço inteiro em centavos.
- [x] Criar entidade `DiningTable`. **Aceite:** rótulo, estado ativo, hash QR único e exclusão lógica.
- [x] Criar entidade `TableAccount`. **Aceite:** estados OPEN/CLOSE_REQUESTED/CLOSED, total final e usuário de fechamento.
- [x] Criar entidade `TableOrderSession`. **Aceite:** vínculo a mesa/conta, estado ativo e revisão inteira.
- [x] Criar entidade `TableOrderParticipant`. **Aceite:** nome, observação, hash de token e estado ativo.
- [x] Criar entidade `TableOrderItem`. **Aceite:** produto/quantidade/observação e constraint única participante + produto.
- [x] Criar entidade `Order`. **Aceite:** relações opcionais à mesa/sessão/participante, estado, totais, tracking hash, responsável e timestamps.
- [x] Criar entidade `OrderItem`. **Aceite:** snapshots de nome, preço, total da linha, participante e observação.
- [x] Criar constraint de no máximo uma conta ativa por mesa. **Aceite:** índice único filtrado inclui OPEN/CLOSE_REQUESTED.
- [x] Criar constraint de no máximo uma sessão ativa por mesa. **Aceite:** duplicidade é impedida por índice único filtrado.
- [x] Criar índices para consultas por email, status, mesa, conta, sessão e tokens hash. **Aceite:** migration inclui índices explícitos e nomes previsíveis.
- [x] Implementar conversão entre preço decimal de entrada/saída e centavos. **Aceite:** até duas casas, positivo, sem arredondamento silencioso.
- [ ] Implementar limites aritméticos de produto/pedido. **Aceite:** máximo 2.147.483.647 centavos é respeitado e overflow retorna 422.
- [x] Implementar representação segura para total de conta. **Aceite:** persiste em inteiro largo e rejeita conversão para número JSON que possa perder centavos.
- [x] Implementar gerador de token opaco criptograficamente aleatório. **Aceite:** tokens não são derivados de IDs nem previsíveis.
- [x] Implementar hashing SHA-256 de tokens para persistência e comparação. **Aceite:** comparação em tempo constante; texto puro não é persistido nem logado.
- [x] Implementar abstração de relógio. **Aceite:** serviços aceitam clock substituível para avaliação determinística.
- [x] Criar migration inicial com modelo e constraints aprovados. **Aceite:** aplicada em `CardapioTests` vazio e inspecionada sem tocar o banco principal.

## Fase 3 — Autenticação e equipe

- [x] Implementar serviço de hash/verificação de senha com algoritmo apropriado. **Aceite:** hash é salgado e nunca reversível.
- [x] Implementar provisionamento local repetível do OWNER. **Aceite:** não há endpoint público de criação de OWNER e seed não é habilitado em produção.
- [x] Validar credenciais de login. **Aceite:** senha entre 12 e 128 caracteres para provisionamento/cadastro conforme contrato.
- [x] Implementar `POST /auth/login`. **Aceite:** retorna access token, `tokenType`, `expiresIn`, role e cookie refresh.
- [x] Configurar JWT HS256 com expiração de 15 minutos. **Aceite:** claims e expiração são verificadas por middleware.
- [x] Implementar geração de refresh token e família. **Aceite:** janela deslizante de 7 dias e limite absoluto de 30 dias.
- [x] Configurar cookie refresh HttpOnly em `/api/auth`. **Aceite:** opções de Secure e SameSite obedecem ambiente/configuração.
- [x] Implementar `POST /auth/refresh`. **Aceite:** consome cookie, valida Origin, rotaciona refresh e retorna novo access token/role.
- [x] Detectar reutilização de refresh token. **Aceite:** revoga família conforme regra de segurança documentada.
- [x] Implementar `POST /auth/logout`. **Aceite:** revoga token/família presente, limpa cookie e retorna 204.
- [x] Implementar resolução de usuário autenticado a partir do JWT. **Aceite:** usuário inexistente/desativado não recebe acesso.
- [x] Implementar policies para OWNER, MANAGER, WAITER e KITCHEN. **Aceite:** cada policy tem teste de permitir e negar.
- [x] Implementar `GET /team-members`. **Aceite:** OWNER/MANAGER recebem somente MANAGER/WAITER/KITCHEN sem hashes.
- [x] Implementar `POST /team-members`. **Aceite:** OWNER/MANAGER criam não-OWNER com senha válida.
- [x] Tratar email duplicado no cadastro de equipe. **Aceite:** retorna 409 com `EMAIL_ALREADY_IN_USE`.
- [x] Testar login válido/inválido, expiração, rotação, reutilização, logout, cookie e Origin. **Aceite:** cenários cobertos por testes automatizados.
- [x] Testar matriz de acesso das rotas de equipe por perfil. **Aceite:** OWNER/MANAGER permitido; perfis restantes negados.

## Fase 4 — Categorias e produtos

- [x] Implementar `GET /categories` com visibilidade pública. **Aceite:** produtos indisponíveis/inativos não aparecem para público.
- [x] Implementar `GET /categories/:id`. **Aceite:** aplica a mesma regra de visibilidade e retorna formato documentado.
- [x] Implementar `POST /categories`. **Aceite:** OWNER/MANAGER criam categoria com nome não vazio.
- [x] Implementar `PUT /categories/:id`. **Aceite:** OWNER/MANAGER atualizam nome válido.
- [x] Implementar `DELETE /categories/:id`. **Aceite:** OWNER/MANAGER removem somente sem produto vinculado; caso contrário 409.
- [x] Implementar `GET /products/:id`. **Aceite:** item indisponível/removido é invisível ao público.
- [x] Implementar filtro `name` parcial case-insensitive em `GET /products`. **Aceite:** resultados ignoram caixa e correspondem a substring.
- [x] Implementar filtro `categoryId`. **Aceite:** somente produtos da categoria indicada retornam.
- [x] Implementar filtro `available`. **Aceite:** comportamento público/administrativo segue regra de perfil.
- [x] Implementar filtros `deleted=true/false`. **Aceite:** restritos a OWNER/MANAGER.
- [x] Implementar paginação `page` iniciando em 1. **Aceite:** valores inválidos recebem 400.
- [x] Implementar `limit` padrão e máximo 20. **Aceite:** metadados incluem page, limit, totalItems, hasNextPage.
- [x] Implementar `POST /products`. **Aceite:** OWNER/MANAGER criam produto válido e convertem preço corretamente.
- [x] Implementar `PUT /products/:id`. **Aceite:** exige ao menos um campo mutável e não atualiza removido.
- [x] Implementar `DELETE /products/:id`. **Aceite:** marca `deletedAt`, preserva histórico.
- [x] Garantir que pedido rejeite produto removido ou indisponível. **Aceite:** erro inclui `unavailableProductIds` quando aplicável. Implementado na FASE 5.
- [x] Testar cada rota de categoria por perfil e status. **Aceite:** contratos e permissões cobertos.
- [x] Testar filtros públicos/admin, paginação, limites financeiros e exclusão lógica. **Aceite:** casos-limite cobertos.

## Fase 5 — Pedido avulso e ciclo operacional

- [x] Validar nome de cliente do pedido avulso (1–120 caracteres). **Aceite:** limites inclusivos e inválidos retornam 400.
- [x] Validar itens do pedido avulso (1–50). **Aceite:** vazio ou excesso é rejeitado.
- [x] Validar quantidade por item (1–99). **Aceite:** zero, negativo e excesso são rejeitados.
- [x] Implementar cálculo do pedido a partir dos preços atuais em uma leitura consistente. **Aceite:** subtotal/total em centavos sem overflow.
- [x] Criar snapshots de nome e preço para cada OrderItem. **Aceite:** edição posterior do produto não altera pedido existente.
- [x] Implementar `POST /orders`. **Aceite:** público, cria status `PENDING_WAITRESS` e retorna token tracking uma única vez.
- [x] Persistir hash do tracking token. **Aceite:** banco não contém token em claro.
- [x] Implementar `GET /orders/:id/tracking`. **Aceite:** exige `X-Order-Tracking-Token`; ID isolado não autoriza.
- [x] Implementar visibilidade de `GET /orders` para WAITER. **Aceite:** retorna somente pendentes conforme contrato.
- [x] Implementar visibilidade de `GET /orders` para KITCHEN. **Aceite:** retorna enviados/preparando.
- [x] Implementar visibilidade de `GET /orders` para OWNER/MANAGER. **Aceite:** retorna todos conforme filtros definidos.
- [x] Implementar `GET /orders/:id` com a mesma matriz de perfis. **Aceite:** pedido fora da visão do perfil não vaza dados.
- [x] Implementar transição PENDING_WAITRESS → SENT_TO_KITCHEN. **Aceite:** OWNER/MANAGER/WAITER autorizados; grava aprovador/perfil/horário.
- [x] Implementar transição SENT_TO_KITCHEN → PREPARING. **Aceite:** OWNER/MANAGER/KITCHEN autorizados; grava início do preparo.
- [x] Implementar transição PREPARING → READY. **Aceite:** OWNER/MANAGER/KITCHEN autorizados; grava conclusão de preparo.
- [x] Implementar transição READY → DELIVERED. **Aceite:** somente WAITER autorizado.
- [x] Implementar cancelamento de PENDING_WAITRESS. **Aceite:** OWNER/MANAGER/WAITER ou participante dono conforme origem.
- [x] Implementar cancelamento de SENT_TO_KITCHEN. **Aceite:** OWNER/MANAGER/WAITER ou participante dono conforme origem.
- [x] Rejeitar transição de estados terminais. **Aceite:** DELIVERED/CANCELLED não podem mudar.
- [x] Fazer atualização condicional pelo estado atual. **Aceite:** atualização concorrente perdedora recebe 409 e não duplica timestamps.
- [x] Implementar `PATCH /orders/:id/status`. **Aceite:** valida destino e autorização em uma operação coerente.
- [x] Implementar `GET /orders/summary` com período padrão do dia em `America/Sao_Paulo`. **Aceite:** período e fila seguem definições do contrato.
- [x] Implementar parsing do par `from`/`to`. **Aceite:** ambos são exigidos juntos, ISO 8601 com fuso; `from` inclusivo, `to` exclusivo.
- [x] Calcular `totalOrders` incluindo cancelados criados no período. **Aceite:** métrica confere com dados controlados.
- [x] Calcular filas globais não filtradas pelo período. **Aceite:** contadores pendente/aprovação, aguardando cozinha e preparando ignoram filtro temporal.
- [x] Calcular tempos médios de aprovação, fila e preparo em milissegundos. **Aceite:** média sem amostras é null.
- [x] Implementar `GET /orders/approvals/summary`. **Aceite:** OWNER/MANAGER veem contagem por garçom e filtros opcionais válidos.
- [x] Testar todas as transições e permissões. **Aceite:** matriz de estados/perfis coberta.
- [x] Testar métricas de período, fuso, exclusividade do limite superior e valores nulos. **Aceite:** agregações conferidas contra dataset determinístico.

## Fase 6 — Mesas, tokens QR e sessão

- [x] Implementar `GET /tables/resolve/:token`. **Aceite:** só token válido de mesa ativa retorna `{label}`.
- [x] Implementar `GET /tables` para OWNER/MANAGER. **Aceite:** excluídas não aparecem; filtros active/from/to são validados.
- [x] Implementar `POST /tables`. **Aceite:** cria mesa e retorna `menuUrl` relativo `/mesa/{token}`.
- [x] Persistir somente hash do token QR. **Aceite:** token anterior não é recuperável do banco.
- [x] Implementar desativação de mesa. **Aceite:** `PATCH /tables/:id/deactivate` bloqueia resolução/entrada futura.
- [x] Implementar rotação QR. **Aceite:** `PATCH /tables/:id/qr-token` invalida token antigo e retorna novo menuUrl.
- [x] Implementar exclusão lógica de mesa. **Aceite:** `DELETE /tables/:id` desativa, revoga token e retorna 204.
- [x] Implementar entrada pública de participante por QR. **Aceite:** `POST /table-order-sessions` valida mesa/token e nome.
- [x] Criar conta OPEN e sessão na primeira entrada. **Aceite:** conta e sessão são criadas atomicamente.
- [x] Fazer entradas subsequentes juntarem a sessão ativa. **Aceite:** participantes da mesma visita recebem sessionId comum.
- [x] Emitir token individual de participante. **Aceite:** token aparece na resposta uma vez e somente hash persiste.
- [x] Implementar autenticação por `X-Table-Participant-Token`. **Aceite:** token dá acesso apenas à participação correspondente.
- [x] Implementar `GET /table-order-sessions/:sessionId`. **Aceite:** mostra participantes ativos, cestas, pedidos, revision e total de cestas.
- [x] Implementar validação de observação de item (máximo 500 caracteres). **Aceite:** acima do limite retorna 400.
- [x] Implementar validação de observação de participante (máximo 500 caracteres). **Aceite:** acima do limite retorna 400.
- [x] Implementar `POST /table-order-sessions/:sessionId/items`. **Aceite:** adiciona/atualiza item da cesta do participante autenticado.
- [x] Rejeitar produto indisponível/removido na cesta. **Aceite:** produto não é inserido nem atualizado.
- [x] Implementar unicidade de produto por participante na cesta. **Aceite:** nova adição do mesmo produto atualiza item existente.
- [x] Implementar quantidades de cesta entre 1 e 99. **Aceite:** limites inválidos são rejeitados.
- [x] Implementar `PUT /table-order-sessions/:sessionId/participants/me/observation`. **Aceite:** observação vazia limpa o campo.
- [x] Implementar `DELETE /table-order-sessions/:sessionId/items/:itemId`. **Aceite:** participante não remove item de outra pessoa.
- [x] Implementar `POST /table-order-sessions/:sessionId/leave`. **Aceite:** participante é desativado e sua cesta limpa atomicamente.
- [x] Incrementar `revision` em cada mutação da sessão. **Aceite:** leitura reflete revisão monotônica após escrita.
- [x] Exigir revisão esperada nas escritas conforme contrato. **Aceite:** revisão obsoleta retorna 409 sem modificar dados.
- [x] Serializar mutações concorrentes da mesma sessão. **Aceite:** não há perda de atualização nem revisão duplicada.
- [x] Testar token inválido/rotacionado, sessão ativa, isolamento e concorrência. **Aceite:** cenários automatizados cobrem acesso cruzado e corrida.

## Fase 7 — Envio de pedido QR e operações de mesa

- [x] Implementar envio de cesta por participante. **Aceite:** cria um pedido individual apenas com os itens daquela cesta.
- [x] Criar snapshots no envio de cesta. **Aceite:** nome/preço/participante/observação ficam congelados no pedido.
- [x] Limpar a cesta enviada na mesma transação da criação do pedido. **Aceite:** falha em qualquer etapa não deixa pedido/cesta parcialmente alterados.
- [x] Retornar tracking token no envio. **Aceite:** texto só retorna na resposta e hash é persistido.
- [x] Implementar `POST /table-order-sessions/:sessionId/orders`. **Aceite:** exige token próprio e rejeita sessão/conta bloqueada.
- [x] Implementar alias legado `/table-order-sessions/:sessionId/confirm`. **Aceite:** mesmo efeito de envio e resposta acrescenta `confirmed:true`.
- [x] Implementar cancelamento pelo participante criador. **Aceite:** cancela antes de PREPARING; depois disso retorna conflito/negação conforme contrato.
- [x] Implementar `GET /tables/:tableId/orders`. **Aceite:** OWNER/MANAGER/WAITER veem pedidos não cancelados da conta ativa, inclusive pendentes, com total correspondente.
- [x] Implementar envio para cozinha em lote. **Aceite:** aprova todos pendentes da conta em transação e registra auditoria individual.
- [x] Implementar cancelamento em lote. **Aceite:** cancela todos PENDING_WAITRESS/SENT_TO_KITCHEN da conta em transação.
- [x] Impedir lote parcialmente aplicado em conflito concorrente. **Aceite:** uma corrida aborta toda a transação.
- [x] Implementar autorização de lote para OWNER/MANAGER/WAITER. **Aceite:** outros perfis recebem 403.
- [x] Testar lote vazio, lote concorrente, falha intermediária e contagem de afetados. **Aceite:** não há atualização parcial.

## Fase 8 — Conta da mesa

- [x] Calcular total da conta sobre pedidos não cancelados, incluindo pendentes. **Aceite:** total contém pedidos não cancelados independentemente da aprovação.
- [x] Filtrar `orders[]` de conta para pedidos aprovados por WAITER e não cancelados. **Aceite:** pedidos ainda não aprovados não aparecem nessa lista.
- [x] Implementar `GET /table-order-sessions/:sessionId/account`. **Aceite:** participante pode consultar conta inclusive após fechamento.
- [x] Implementar pedido de fechamento do participante. **Aceite:** `POST .../close-request` exige todas as cestas ativas vazias.
- [x] Alterar conta para CLOSE_REQUESTED. **Aceite:** estado persiste e novos envios são bloqueados.
- [x] Implementar `GET /tables/account-close-requests` para WAITER. **Aceite:** lista somente contas aguardando fechamento.
- [x] Implementar `GET /tables/:tableId/account` para WAITER. **Aceite:** inclui total, pedidos visíveis e totais por pessoa.
- [x] Calcular `totalsByPerson` por participantId. **Aceite:** pessoas homônimas permanecem separadas.
- [x] Implementar fechamento por WAITER. **Aceite:** `POST /tables/:tableId/account/close` só fecha CLOSE_REQUESTED.
- [x] Congelar total final ao fechar. **Aceite:** total não muda depois do estado CLOSED.
- [x] Liberar mesa para nova visita após fechar. **Aceite:** nova entrada inicia conta/sessão independentes e histórico anterior permanece consultável.
- [x] Serializar pedido de fechamento, envio e fechamento final por conta. **Aceite:** operações concorrentes não permitem envio depois do fechamento nem total incorreto.
- [x] Testar fechamento com cesta ativa não vazia, total maior que soma visível, homônimos e nova visita. **Aceite:** todos os casos têm resultado definido.

## Fase 9 — Seed, exemplos, documentação e deploy

- [x] Implementar seed repetível para ambiente local. **Aceite:** execuções repetidas não duplicam entidades necessárias.
- [x] Criar usuário demonstrativo e credenciais locais especificadas. **Aceite:** seed é recusado em produção e README alerta sobre credenciais previsíveis.
- [x] Criar dados demonstrativos de categoria/produto/mesa/sessão/pedido. **Aceite:** exemplos HTTP podem executar fluxos sem IDs manuais não documentados.
- [x] Atualizar arquivo `.http` com chamada raiz/health. **Aceite:** chamada funciona com endereço de desenvolvimento.
- [x] Adicionar exemplo HTTP de login com cookie jar. **Aceite:** refresh/logout reutilizam cookie corretamente.
- [x] Adicionar exemplo HTTP de consulta de catálogo. **Aceite:** demonstra paginação e filtros.
- [x] Adicionar exemplo HTTP de fluxo de pedido avulso e tracking. **Aceite:** token de tracking é usado no header correto.
- [x] Adicionar exemplo HTTP de fluxo QR, cesta e pedido individual. **Aceite:** usa token QR e token do participante nos pontos corretos.
- [x] Adicionar exemplo HTTP de solicitação e fechamento de conta. **Aceite:** demonstra perfil WAITER e estados necessários.
- [x] Atualizar OpenAPI com esquemas de segurança Bearer, cookies e headers de tokens. **Aceite:** consumidores conseguem identificar credenciais por endpoint.
- [x] Atualizar documentação de instalação e variáveis. **Aceite:** todos os nomes, defaults e validações correspondem à aplicação.
- [x] Documentar aplicação de migrations no deploy. **Aceite:** deploy aplica migrations antes de iniciar código novo.
- [x] Documentar deploy de produção e configuração CORS/cookies. **Aceite:** instruções cobrem HTTPS, Secure e SameSite.
- [x] Atualizar `README.md` para remover afirmações de scaffold quando os recursos forem entregues. **Aceite:** README lista somente capacidades existentes.
- [x] Atualizar `docs/TASKS.md` de acordo com funcionalidades entregues. **Aceite:** sem divergência entre checklist macro e roadmap.

## Fase 10 — Verificação de equivalência e release

- [x] Exportar inventário de rotas HTTP implementadas. **Aceite:** método e caminho de cada endpoint podem ser comparados ao contrato. Inventário de 47 operações em `PhaseTenRouteContractTests` via `/docs-json`.
- [x] Comparar todos os caminhos, métodos e prefixos com a especificação aprovada. **Aceite:** nenhuma rota ausente ou inesperada sem decisão registrada. `Openapi_paths_and_methods_match_the_approved_api_inventory` e `Paths_outside_the_api_contract_return_not_found` passaram.
- [ ] Comparar schemas de request/response com a especificação aprovada. **Aceite:** campos obrigatórios/opcionais, limites e casing conferem.
- [ ] Comparar códigos HTTP e envelopes de erro. **Aceite:** casos 204/400/401/403/404/409/422 estão cobertos conforme rota.
- [ ] Verificar matriz de autorização completa. **Aceite:** toda rota protegida tem caso permitido e proibido por perfil.
- [ ] Verificar proteção de segredos em respostas e logs. **Aceite:** varredura dos logs/testes não encontra credenciais ou tokens em claro.
- [ ] Verificar invariantes financeiras. **Aceite:** snapshots persistem e soma em centavos bate com fixtures.
- [ ] Verificar concorrência de sessão, lote e conta em SQL Server real. **Aceite:** testes concorrentes confirmam atomicidade e conflitos esperados.
- [ ] Verificar migrations em banco vazio. **Aceite:** banco final contém schema, constraints e índices esperados.
- [ ] Verificar upgrade de banco com migration anterior representativa. **Aceite:** dados existentes permanecem íntegros.
- [ ] Executar build, testes e lint conforme regras do projeto. **Aceite:** comandos terminam sem falhas; falhas ficam registradas para correção.
- [ ] Auditar dependências por vulnerabilidades e versões pré-release. **Aceite:** nenhuma dependência RC e nenhum alerta conhecido sem resolução documentada.
- [ ] Revisar documentação de release e limitações. **Aceite:** recursos fora de escopo permanecem explicitamente fora da entrega.

## Fora do roadmap

Não implementar sem mudança de escopo: frontend, imagem de QR Code, pagamentos, fotos/uploads, modificadores, traduções, tags dietéticas, WebSocket, notificações, Redis, recuperação de senha e relatórios de vendas.
