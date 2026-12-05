# Fase 0 — Linha de base da persistência

Levantamento da implementação SQL Server antes da extração de repositórios. Os testes abaixo são evidência de comportamento atual; a linha de base não declara equivalência com um segundo provider.

## Dependências e acoplamentos

| Projeto | Referências atuais | Observação |
| --- | --- | --- |
| `Cardapio.Domain` | Nenhum projeto/pacote externo além do framework | Entidades e regras financeiras sem referência a EF Core ou SQL Server. |
| `Cardapio.Application` | `Cardapio.Domain` | Declara contratos de serviço e `IIdentityStore`; sem `DbContext`, EF Core ou tipos SQL. |
| `Cardapio.Infrastructure` | `Cardapio.Application`, `Cardapio.Domain`, EF Core SQL Server | Implementa os serviços de menu, pedido e mesa diretamente com `CardapioDbContext`; implementa `IIdentityStore`. |
| `Cardapio.Api` | `Cardapio.Application`, `Cardapio.Infrastructure` | Faz composição do provider SQL Server; endpoints dependem dos contratos de serviço. |

Detalhes SQL concentrados em `Cardapio.Infrastructure/Persistence`, exceto consultas/concorrência diretamente nos serviços de menu, pedido e mesa. `MenuService` traduz a violação de FK SQL Server 547; `IdentityStore` traduz unicidade SQL Server 2601/2627. `OrderService` e `TableService` usam `ExecuteUpdateAsync` para transições/atualizações condicionais. `IdentityStore`, `OrderService` e `TableService` abrem transações explícitas; `DevelopmentDemoSeeder` também usa transação. A composição usa `UseSqlServer` em `PersistenceServiceCollectionExtensions`.

## Matriz por operação

| Área/operação | Dados consultados e gravados; filtro/ordem | Concorrência e transação | Evidência existente |
| --- | --- | --- | --- |
| Identidade — login/equipe | Busca usuário por email; cria usuário e refresh family/token; listas membros por filtro de papel e email/nome | Escrita de membro usa constraints de unicidade; `IdentityStore` traduz conflitos SQL Server | `Login_returns_bearer_contract_and_HttpOnly_refresh_cookie`; `Team_creation_rejects_OWNER_role_and_duplicate_email_with_contract_codes`; `Team_member_listing_enforces_OWNER_and_MANAGER_role_policy` |
| Identidade — refresh/logout | Refresh busca hash do token e família, marca token usado e cria sucessor; logout revoga família e tokens ativos | `Serializable` + `UPDLOCK, ROWLOCK` durante rotação; replay revoga a família | `Refresh_rotates_cookie_and_reusing_old_token_revokes_the_entire_family`; `Logout_with_refresh_cookie_revokes_its_family`; novo `Concurrent_refreshes_with_the_same_cookie_revoke_the_rotated_family` |
| Cardápio — categorias | Lista por nome; lê produtos vinculados; cria/renomeia/remove categoria | `SaveChanges` por operação; deleção protegida por verificação e FK, sem transação explícita envolvendo leitura e escrita | `Category_crud_is_limited_to_managers_and_delete_conflicts_when_products_exist` |
| Cardápio — produtos | Filtra disponibilidade, exclusão lógica, categoria e nome sem distinção de caixa; ordena nome/UUID; pagina | `SaveChanges` por operação; sem controle de revisão | `Public_catalog_hides_unavailable_and_deleted_products_while_manager_can_filter_them`; `Product_filters_are_case_insensitive_paginated_and_reject_invalid_or_privileged_filters`; `Product_price_boundaries_round_trip_in_reais_and_updates_require_mutable_fields` |
| Pedido avulso | Lê produtos ativos/disponíveis; grava pedido, itens com snapshots e hash de tracking; tracking filtra pelo ID e valida token | Criação em transação `Serializable`; transições atualizam somente se o estado lido ainda for o esperado | `Create_order_accepts_inclusive_name_item_and_quantity_boundaries_and_freezes_product_snapshots`; `Tracking_requires_the_exact_token_and_an_order_id_alone_does_not_authorize_access`; `Order_cancellation_is_allowed_only_before_preparing_and_concurrent_transition_has_one_winner` |
| Pedido de mesa — cesta/envio individual | Resolve mesa por hash QR; lê sessão/conta/participante, itens da cesta e produtos; grava pedido com snapshots e remove os itens enviados | Operações de sessão usam transação serializável, locks `UPDLOCK, HOLDLOCK` e incremento condicional da revisão; envio composto é atômico | `Qr_entry_joins_one_session_and_participant_tokens_are_isolated_and_hashed`; `Session_basket_validates_edges_ownership_and_revision_before_mutating`; `Submit_order_rejects_unavailable_products_and_closed_account_without_clearing_basket`; `Sending_last_basket_concurrently_with_close_request_keeps_one_consistent_account_state` |
| Pedido de mesa — lote | Seleciona pedidos dentro da sessão/conta e altera estados elegíveis em lote | Envio/cancelamento usam transação serializável; atualização em lote usa `ExecuteUpdateAsync` | `Participant_order_freezes_own_basket_and_batch_routes_apply_account_scope` cobre autorização/escopo e caminhos de lote; não há teste dedicado concorrente de envio/cancelamento em lote identificado nesta auditoria |
| Sessão/participantes | Resolve sessão ativa, participante pelo hash; lê/grava cestas, observação, participação e revisão; saída limpa cesta | Entrada, mutações e saída serializam por sessão; revisão esperada é condição para atualizar | `Qr_entry_joins_one_session_and_participant_tokens_are_isolated_and_hashed`; `Session_basket_validates_edges_ownership_and_revision_before_mutating` |
| Conta | Agrega pedidos não cancelados por participante; lista apenas aprovados não cancelados; solicita fechamento; fecha e congela total | Locks `UPDLOCK, HOLDLOCK` e transação serializável para operações de conta; fechado impede nova visita até a conclusão | `Account_contract_counts_pending_orders_hides_them_until_waiter_approval_and_closes_atomically`; `Sending_last_basket_concurrently_with_close_request_keeps_one_consistent_account_state` testa disputa com envio e duas solicitações de fechamento |

## Banco de integração

A `ApiTestWebApplicationFactory` injeta `ConnectionStrings:Test` como conexão `Default` do host de teste. A configuração local observada aponta para `localhost`, catálogo `CardapioTests`; nenhum segredo foi exibido. O startup da aplicação não executa migrations. Nenhuma migration, limpeza ou fixture foi executada nesta auditoria.

## Cobertura concorrente e lacunas

- Refresh: havia teste sequencial de rotação/replay; a lacuna foi coberta por `Concurrent_refreshes_with_the_same_cookie_revoke_the_rotated_family` em arquivo novo.
- Entrada de participantes: disputa simultânea para abrir/entrar na sessão e revisão final conferida em `Qr_entry_joins_one_session_and_participant_tokens_are_isolated_and_hashed`.
- `If-Match`: duas escritas com a mesma revisão; uma aceita e outra conflita em `Session_basket_validates_edges_ownership_and_revision_before_mutating`.
- Envio/cancelamento em lote: escopo e regras existentes cobertos no teste de lote, porém a disputa concorrente e rollback individual de cada ação de lote não têm caso dedicado encontrado.
- Fechamento: duas requisições concorrentes de fechamento e disputa entre envio da última cesta/solicitação de fechamento são cobertas no teste de conta.

## Execução da linha de base

`ConnectionStrings:Test` está configurada para `CardapioTests`, em `localhost`, com login `sa`. Após a criação do banco, a tentativa encontrou schema ausente (`Invalid object name 'Users'`). A migration inicial `20261202200632_InitialDomainModel` foi aplicada exclusivamente a `CardapioTests`, com a conexão de teste validada antes da execução; nenhum outro catálogo foi migrado. Em seguida, `rtk dotnet test tests/Cardapio.IntegrationTests/Cardapio.IntegrationTests.csproj --no-restore --filter FullyQualifiedName~RefreshConcurrencyBaselineTests` passou: 1 teste aprovado. Nenhum banco principal foi acessado. A tentativa de aplicação da migration dentro do sandbox foi bloqueada pelo acesso TCP a localhost (`SocketException: Permission denied`); a execução aprovada fora do sandbox aplicou o schema.

Resultados finais: `rtk dotnet build Cardapio.sln --no-restore -m:1` passou em 7 projetos, sem erros ou warnings. `rtk dotnet test Cardapio.sln --no-restore -m:1` passou com 206 testes em 2 projetos. `rtk dotnet format Cardapio.sln --verify-no-changes --no-restore` encontrou um problema de whitespace preexistente em `tests/Cardapio.IntegrationTests/AuthTeamContractTests.cs:227`; esse arquivo e os testes atuais não foram alterados. A verificação direcionada do arquivo novo (`dotnet format ... --include tests/Cardapio.IntegrationTests/RefreshConcurrencyBaselineTests.cs`) terminou sem diagnóstico. Não há comando de lint C# documentado no repositório; a falha de formato e a ausência de lint foram registradas como baseline, sem mascará-las.
