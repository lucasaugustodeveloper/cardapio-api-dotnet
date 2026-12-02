# Convenções de implementação

- Target framework: .NET 10 (`net10.0`); nullable reference types e implicit usings habilitados em todos os projetos.
- Namespaces seguem os projetos: `Cardapio.Api`, `Cardapio.Application`, `Cardapio.Domain`, `Cardapio.Infrastructure` e `Cardapio.*Tests`.
- Tipos e membros públicos usam PascalCase; parâmetros e variáveis locais usam camelCase. JSON é camelCase.
- Código HTTP fica em `Cardapio.Api`; casos de uso e interfaces de portas ficam em `Cardapio.Application`; regras independentes de framework ficam em `Cardapio.Domain`; adaptadores ficam em `Cardapio.Infrastructure`.
- Referências permitidas: API → Application/Infrastructure; Infrastructure → Application/Domain; Application → Domain; Domain não referencia outros projetos.
- Operações de I/O são assíncronas e recebem `CancellationToken` quando a operação for cancelável. Evitar `.Result`, `.Wait()` e `async void`.
- Exceções não são usadas para fluxo esperado; erros HTTP serão mapeados na fronteira da API.
- Testes unitários ficam em `tests/Cardapio.UnitTests`; testes HTTP ponta a ponta ficam em `tests/Cardapio.IntegrationTests`.
