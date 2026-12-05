# Fase 1 — Contratos de persistência

Os contratos desta fase estão em `Cardapio.Application`. `IIdentityStore` conserva o nome atual para não alterar seus consumidores antes da migração dos demais serviços. `IMenuRepository`, `IOrderRepository` e `ITableRepository` são novas fronteiras; os serviços SQL Server atuais ainda não as implementam. A ligação por injeção de dependência e a migração dos casos de uso pertencem à Fase 2.

## Resultados e limites

- `PersistenceWriteResult` distingue `Applied`, `NotFound` e `Conflict` em escritas condicionais. `Conflict` significa que uma condição de estado, revisão ou concorrência deixou de valer. Falhas inesperadas de banco propagam como erro; não são convertidas genericamente em conflito.
- A exclusão de categoria usa `MenuCategoryDeleteResult.HasProducts` para diferenciar a restrição de produto vinculado da ausência da categoria. A implementação deve reconhecer somente a constraint relevante, inclusive se houver corrida entre leitura e exclusão.
- Criação de pedido, envio de cesta e fechamento de conta têm resultados próprios para produtos indisponíveis e/ou total fora da faixa. A camada de aplicação traduz esses resultados para o contrato HTTP existente quando migrada.
- Os repositórios recebem hashes de tokens. A aplicação conserva o token emitido em memória para montar a resposta; `PersistedTable` e `PersistedTableJoin` não contêm token em texto. O repositório não deve devolver hash de token nos modelos de leitura.
- `ProductSearch`, `TableFilters`, `UserRole`, IDs, estados e intervalos de data são parâmetros tipados. Produtos de pedido e mutações do cardápio usam centavos inteiros. A aplicação calcula o período dos relatórios; o repositório aplica `from` inclusivo e `to` exclusivo.

## Cobertura da matriz da Fase 0

| Área | Métodos de leitura e escrita | Fronteira de transação / concorrência |
| --- | --- | --- |
| Identidade | `IIdentityStore`: busca por email/ID, equipe, criação de usuário, família de refresh, rotação e revogação. | Cada criação de família/token é uma unidade. Rotação consome o token anterior, cria o substituto e, em replay, revoga a família na mesma operação. Revogação da família e dos tokens ativos é uma unidade. |
| Cardápio | `IMenuRepository`: categorias, produtos, busca por `ProductSearch`, criação, alteração e exclusão lógica. | Cada escrita é uma unidade. Exclusão de categoria preserva a FK também em corrida. Busca ordena categoria por nome e produtos por nome/ID, com paginação da aplicação. |
| Pedido avulso e operação | `IOrderRepository`: leitura de produtos, criação com snapshots, tracking por hash, consulta por perfil, transições condicionais, cancelamento por participante e relatórios. | Criação verifica disponibilidade/nome/preço atuais e grava pedido e itens na mesma transação; divergência de preço/nome gera conflito, sem pedido parcial. Transições exigem estado anterior e cancelamento exige participante e estado anteriores. |
| Mesa e sessão | `ITableRepository`: resolução QR, gestão de mesas, entrada, leitura de sessão, mutação de cesta e saída. | Entrada abre/reusa conta e sessão e cria participante em uma transação. `MutateBasketWithRevisionAsync` confere revisão, incrementa uma vez e aplica inclusão, observação, remoção ou saída em uma transação. |
| Envio QR e lote | `ITableRepository`: envio de cesta e lote por mesa/conta. | Envio verifica conta/produtos, grava pedido e snapshots e remove apenas a cesta do participante em uma transação; qualquer falha faz rollback. Lote aplica todas as mudanças elegíveis ou nenhuma, inclusive em corrida. Lote vazio aplicado retorna contagem zero. |
| Conta | `ITableRepository`: leitura por participante e garçom, solicitações pendentes, solicitação e fechamento. | Solicitação verifica cestas ativas vazias e altera conta na mesma transação. Fechamento calcula e valida total, congela o valor, marca conta fechada e encerra sessões ativas em uma transação. O agregado inclui pedidos não cancelados; a lista visível inclui apenas pedidos aprovados por garçom. |

Os métodos compostos pertencem integralmente ao repositório da operação, com um contexto/transação do provider por chamada. A Fase 1 não introduz unidade de trabalho compartilhada porque nenhum caso de uso definido requer coordenar dois repositórios distintos dentro da mesma transação. Se isso mudar na Fase 2, a transação compartilhada precisará de contrato e vida útil explícitos antes de dividir uma operação composta.

## Verificação e próxima fase

`Cardapio.Application` continua referenciando apenas `Cardapio.Domain`; os novos contratos não expõem EF Core, SQL Server, `IQueryable` nem conexão/contexto. Os testes de contrato em `PersistenceRepositoryContractTests` exercitam essas fronteiras e os tipos de resultado. A Fase 2 implementará os contratos no provider SQL Server e moverá a coordenação dos casos de uso para a aplicação, mantendo os endpoints atuais.
