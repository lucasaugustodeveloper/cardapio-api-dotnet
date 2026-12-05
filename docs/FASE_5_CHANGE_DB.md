# Fase 5 da troca de banco — PostgreSQL

O provider `PostgreSql` usa `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.3, contexto EF, quatro repositórios, classificação de erros, migration e snapshot próprios. `SqlServer` continua sendo o padrão. A seleção é feita por `Persistence:Provider` no startup, sem alteração nas rotas nem nos casos de uso.

## Matriz compartilhada

Cada teste abaixo é parametrizado com `SqlServer` e `PostgreSql` e usa o mesmo corpo e as mesmas asserções para ambos.

| Requisito | Evidência |
| --- | --- |
| Cardápio público, pedido avulso, snapshots e acompanhamento | `Public_menu_order_and_tracking_contract_is_identical` |
| Gestão de cardápio, autorização e visibilidade pública | `Menu_management_and_public_visibility_contract_is_identical` |
| Login, refresh rotativo e rejeição de replay | `Login_refresh_and_replay_contract_is_identical` |
| Participante, cesta, revisão e solicitação de fechamento | `Participant_basket_and_close_request_contract_is_identical` |
| Lote de garçom e fechamento de conta | `Waiter_batch_and_account_close_contract_is_identical` |
| Transição condicional de pedido, total e visibilidade de conta | `Conditional_order_status_and_account_visibility_match` |
| Rollback após falha forçada na segunda atualização do lote | `Forced_second_batch_update_rolls_back_both_orders` |
| Lotes paralelos sem dupla aplicação | `Parallel_batches_apply_each_order_once` |
| Refresh paralelo do mesmo token e revogação da família | `Parallel_refresh_replay_revokes_the_whole_family` |
| Mutações paralelas da cesta com uma única revisão aceita | `Parallel_basket_mutations_apply_one_revision` |

Os testes de integração específicos de PostgreSQL verificam mapeamento, constraints, índices, identidade, cardápio, pedidos, mesas, transações e concorrência. Os testes existentes de SQL Server foram preservados. As suítes compartilhadas cobrem a equivalência das operações acima; não afirmam que todo caso individual da suíte histórica de SQL Server tenha uma cópia PostgreSQL.

## Banco e verificação

Os testes PostgreSQL usam apenas o banco dedicado `CardapioPostgreSqlTests` no serviço local da porta `127.0.0.1:5433`. A fixture aplica migrations e limpa dados de teste nesse banco. O banco SQL Server de integração continua sendo `CardapioTests`. Nenhuma migration foi aplicada a banco principal ou de produção.

- `rtk dotnet build Cardapio.sln --no-restore -m:1 --no-incremental`: oito projetos, zero erros e warnings.
- `rtk dotnet test Cardapio.sln --no-build --no-restore -m:1`: 309 testes passaram em dois projetos.
- `rtk dotnet format Cardapio.sln --verify-no-changes --no-restore --include tests/Cardapio.IntegrationTests/ProviderHttpContractTests.cs tests/Cardapio.IntegrationTests/ProviderPersistenceContractTests.cs`: sem diagnósticos.
- `rtk git diff --check`: sem erros de whitespace.

A troca de provider não transfere dados entre bancos. Migração de dados e procedimento de corte pertencem à Fase 6.
