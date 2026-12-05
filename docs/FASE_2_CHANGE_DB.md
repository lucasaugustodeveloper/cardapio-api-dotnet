# Fase 2 — Migração por fluxo

## Identidade

O fluxo de identidade já tinha `AuthenticationAndTeamService` em `Cardapio.Application`, `IIdentityStore` como fronteira de persistência e `IdentityStore` SQL Server em `Cardapio.Infrastructure`. A composição em `Program.cs` mantém ambos no escopo da requisição. A linha de base de refresh concorrente e os testes HTTP de autenticação permanecem como evidência desse fluxo.

## Cardápio

`MenuService` agora fica em `Cardapio.Application` e usa somente `IMenuRepository` e `IClock`. Ele prepara os nomes e descrições, converte preços em reais para centavos inteiros, fornece o horário das escritas e traduz os resultados de exclusão de categoria para o contrato de serviço existente. `MenuRepository` implementa o contrato com `CardapioDbContext` e conserva filtros, ordenação, visibilidade pública e exclusão lógica. A tradução de conflito de exclusão aceita apenas a violação da FK de produtos da categoria. `Program.cs` registra serviço e repositório como scoped. Os endpoints continuam usando `IMenuService`; o contrato HTTP não mudou.

Os testes novos em `MenuApplicationServiceTests` foram escritos antes da migração e cobrem conversão de preço, texto, limpeza de descrição, preço inválido e resultados de exclusão. A primeira execução falhou por ausência de `MenuService` na aplicação. Após a implementação, os 8 casos unitários passaram. Os 10 testes HTTP existentes de `MenuContractTests` passaram, incluindo visibilidade, busca sem distinção de caixa, paginação e exclusão lógica. Nenhum teste existente foi modificado para obter esse resultado.

## Pedidos avulsos e operação

`OrderService` agora fica em `Cardapio.Application`. Ele calcula snapshots e totais em centavos, emite o token de tracking, aplica permissões e transições de estado, traduz conflitos e resolve o período dos resumos. `OrderRepository` implementa `IOrderRepository` com o contexto SQL Server; a criação confere novamente disponibilidade, nome, preço e total dentro de uma transação serializável antes de gravar o pedido e todos os itens. Transições e cancelamento usam atualizações condicionais. O repositório consulta tracking pelo hash, sem retornar o token. A busca de participante distingue pedido avulso de token inválido para preservar os códigos 403 e 401. `Program.cs` registra serviço e repositório como scoped; os endpoints continuam consumindo `IOrderService`.

Os testes novos em `OrderApplicationServiceTests` foram escritos antes da migração. A primeira execução falhou porque `OrderService` ainda não existia na aplicação. Após a implementação, 12 casos unitários passaram. Os 14 testes HTTP existentes de `OrdersContractTests` também passaram, incluindo snapshots, tracking, permissões, transições, concorrência e resumos. A solução compilou sem erros ou warnings, e a suíte completa passou com 233 testes. A verificação de formato dos arquivos alterados passou; a verificação global ainda aponta apenas o whitespace preexistente em `AuthTeamContractTests.cs:227`. Nenhum teste existente foi alterado.

## Mesas, sessões e contas

`TableService` agora fica em `Cardapio.Application`. Ele emite os tokens QR, de participante e de tracking, passa apenas seus hashes ao repositório, prepara nomes e observações, fornece o horário das escritas e traduz os resultados de persistência para os erros existentes. `TableRepository` implementa `ITableRepository` no SQL Server com o `CardapioDbContext` atual. Entrada, revisão e mutação de cesta, envio de pedido, ações em lote, solicitação de fechamento e fechamento da conta mantêm suas fronteiras transacionais. O repositório mantém os locks SQL Server e não recebe tokens em claro. A exclusão lógica da mesa revoga o QR com um hash SHA-256 aleatório. Os endpoints continuam usando `ITableService`; `Program.cs` registra serviço e repositório como scoped.

Os seis testes novos em `TableApplicationServiceTests` foram escritos antes da migração; a primeira execução falhou pela ausência de `TableService` na aplicação. Após a implementação, os seis passaram. Os cinco testes HTTP de `TablesContractTests` e os cinco de `TableOrdersContractTests` passaram sem alteração dos testes existentes. Eles cobrem token QR, entrada concorrente, isolamento de participante, revisão `If-Match`, snapshots, envio e lote atômicos, total agregado versus pedidos visíveis e fechamento concorrente. O build completo passou em sete projetos sem erros ou warnings; a suíte completa passou com 239 testes. A verificação de formato dos arquivos alterados passou. A verificação global ainda aponta o whitespace preexistente em `AuthTeamContractTests.cs:227`.

## Resultado

Os quatro fluxos da Fase 2 usam serviços em `Cardapio.Application` e fronteiras de persistência implementadas em `Cardapio.Infrastructure`. Os endpoints dependem apenas das interfaces de serviço. A Fase 2 está concluída para SQL Server; a implementação de outro provider pertence às fases seguintes.
