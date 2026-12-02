# Cardápio API (.NET)

Projeto ASP.NET Core em .NET 10, atualmente no estágio inicial de scaffold. A especificação funcional completa está em [`CARDAPIO_API_PROJECT.md`](CARDAPIO_API_PROJECT.md); ela descreve o comportamento da implementação de referência em NestJS e serve como guia para a réplica em .NET. Os recursos descritos nela ainda não estão implementados neste projeto.

## Requisitos

- .NET SDK 10.0 ou superior

## Executar localmente

```bash
dotnet restore
dotnet run
```

O endereço local é informado pelo comando `dotnet run` e também pode ser ajustado em `Properties/launchSettings.json`.

Para compilar:

```bash
dotnet build
```

## Estado atual

O scaffold registra o gerador OpenAPI do ASP.NET Core e expõe:

- `GET /weatherforecast`: retorna cinco previsões de exemplo;
- `/openapi/v1.json`: documento OpenAPI, mapeado somente no ambiente `Development`.

O projeto ainda não possui os endpoints de autenticação, cardápio, pedidos, mesas ou contas descritos na especificação. Também não possui persistência SQL Server, migrations, seed, testes ou configuração de JWT implementados.

## Exemplo de chamada

Com a aplicação em execução, use o endereço exibido pelo `dotnet run`:

```bash
curl http://localhost:5062/weatherforecast
```

O arquivo [`cardapio-api-dotnet.http`](cardapio-api-dotnet.http) contém uma chamada de exemplo para IDEs compatíveis com `.http`.

## Dependências principais

- `Microsoft.AspNetCore.OpenApi` 10.0.10
- `Microsoft.OpenApi` 2.13.1
