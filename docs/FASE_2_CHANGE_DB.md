# Fase 2 — Migração por fluxo

## Identidade

O fluxo de identidade já tinha `AuthenticationAndTeamService` em `Cardapio.Application`, `IIdentityStore` como fronteira de persistência e `IdentityStore` SQL Server em `Cardapio.Infrastructure`. A composição em `Program.cs` mantém ambos no escopo da requisição. A linha de base de refresh concorrente e os testes HTTP de autenticação permanecem como evidência desse fluxo.

## Cardápio

`MenuService` agora fica em `Cardapio.Application` e usa somente `IMenuRepository` e `IClock`. Ele prepara os nomes e descrições, converte preços em reais para centavos inteiros, fornece o horário das escritas e traduz os resultados de exclusão de categoria para o contrato de serviço existente. `MenuRepository` implementa o contrato com `CardapioDbContext` e conserva filtros, ordenação, visibilidade pública e exclusão lógica. A tradução de conflito de exclusão aceita apenas a violação da FK de produtos da categoria. `Program.cs` registra serviço e repositório como scoped. Os endpoints continuam usando `IMenuService`; o contrato HTTP não mudou.

Os testes novos em `MenuApplicationServiceTests` foram escritos antes da migração e cobrem conversão de preço, texto, limpeza de descrição, preço inválido e resultados de exclusão. A primeira execução falhou por ausência de `MenuService` na aplicação. Após a implementação, os 8 casos unitários passaram. Os 10 testes HTTP existentes de `MenuContractTests` passaram, incluindo visibilidade, busca sem distinção de caixa, paginação e exclusão lógica. Nenhum teste existente foi modificado para obter esse resultado.

## Pendente

Pedidos avulsos e mesas, sessões e contas ainda usam seus serviços de infraestrutura diretamente. A Fase 2 não está concluída. As caixas do roadmap permanecem abertas até migração e verificação desses fluxos.
