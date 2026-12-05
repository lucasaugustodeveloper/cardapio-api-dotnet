# Fase 3 — Detalhes do SQL Server

## Concorrência no provider

As consultas com hints permanecem em `Cardapio.Infrastructure`. Todas as operações abaixo usam uma transação `Serializable`; a proteção dura até o commit ou rollback. `UPDLOCK` reserva a intenção de escrita durante a leitura e `HOLDLOCK` mantém a proteção do predicado até o fim da transação. O índice filtrado e a atualização condicional continuam necessários como proteção final das invariantes. `ROWLOCK` é uma preferência de granularidade do SQL Server, não uma promessa de que ele nunca escalará o lock.

| Operação | Consulta protegida | Garantia e resultado concorrente |
| --- | --- | --- |
| Rotação de refresh | `RefreshTokens` por `TokenHash`, com `UPDLOCK, ROWLOCK` | Uma rotação ou detecção de reuso altera a família por vez. A segunda leitura observa `UsedAt` e revoga a família; token inexistente ou expirado não gera substituto. |
| Entrada na mesa | `DiningTables` por hash QR ativo, com `UPDLOCK, HOLDLOCK` | Serializa a abertura de conta e sessão para a mesma mesa. Os índices `IX_TableAccounts_OneActivePerTable` e `IX_TableOrderSessions_OneActivePerTable` impedem duplicação mesmo se outra escrita contornar o fluxo. |
| Envio da cesta | `TableOrderSessions` ativa por ID e `TableAccounts` por ID, ambos com `UPDLOCK, HOLDLOCK` | Mantém estáveis sessão e estado da conta enquanto os itens viram snapshots de pedido e a cesta é limpa na mesma transação. |
| Solicitação de fechamento | `TableOrderSessions` por ID, com `UPDLOCK, HOLDLOCK` | Serializa a verificação de cestas vazias e a mudança para `CLOSE_REQUESTED` contra envio concorrente na sessão. |
| Lote de pedidos | `TableAccounts` ativa por mesa, com `UPDLOCK, HOLDLOCK` | Mantém o escopo da conta fixo; cada pedido só muda se ainda tiver o estado lido. Qualquer contagem diferente de uma linha causa rollback do lote. |
| Fechamento da conta | `TableOrderSessions` ativa e `TableAccounts` ativa por mesa, com `UPDLOCK, HOLDLOCK` | Serializa o fechamento com envio e solicitação; total final e desativação da sessão são gravados juntos. |
| Edição de cesta | `UPDATE TableOrderSessions ... WHERE Revision = expectedRevision` | Exatamente uma linha atualizada consome a revisão. Zero linhas distingue sessão ausente de revisão obsoleta; a transação desfaz a revisão se a mutação posterior falhar. |

Transições de pedidos avulsos e de participante usam atualização condicionada ao estado anterior. Zero linhas vira `NotFound` ou `Conflict` após consulta; em lote, zero linhas vira `BatchConflict` e desfaz todas as mudanças da transação.

## Tradução de falhas de escrita

`SqlServerWriteErrorClassifier` centraliza os códigos SQL Server 2601/2627 para unicidade e 547 para chave estrangeira. A classificação exige também o nome exato da constraint entre aspas simples na mensagem do SQL Server. `IdentityStore.AddUserAsync` converte somente `IX_Users_Email` em email já cadastrado; uma colisão de `PK_Users` continua como falha interna. `MenuRepository.DeleteCategoryAsync` converte somente `FK_Products_Categories_CategoryId` em categoria com produtos. Outros erros do banco continuam propagados, sem serem apresentados como conflito de negócio.

Contagens de linhas e revisão são traduzidas nos repositórios, que conhecem o predicado e conseguem distinguir ausência de conflito. A aplicação recebe resultados de persistência e nunca precisa interpretar `SqlException`, `DbUpdateException` ou mensagens SQL.

## Esquema, migrations e seed

`CardapioDbContext` conserva índices filtrados, checks financeiros e de estado, colunas `uniqueidentifier`, dinheiro em `int`/`bigint`, chaves estrangeiras e deleções restritas. Os testes `SqlServerModelInvariantTests` conferem o script SQL gerado e metadados dessas invariantes. A migration inicial e o snapshot existente não foram alterados; qualquer correção de esquema posterior exige uma nova migration revisável e aprovação específica antes de aplicá-la a produção.

O seed demonstrativo continua restrito a `--seed-demo` em Development, com segunda verificação em `DevelopmentDemoSeeder.SeedAsync`. O startup normal não executa migrations. Testes de integração usam somente o SQL Server dedicado `CardapioTests`.
