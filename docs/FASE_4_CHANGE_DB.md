# Fase 4 da troca de banco — seleção do provider

`Persistence:Provider` aceita `SqlServer`; se omitido, também seleciona SQL Server. Um valor desconhecido lança `ApiConfigurationException` durante a leitura de configuração, antes da criação do host, sem incluir o valor recebido ou a connection string na mensagem.

`AddCardapioPersistence` reúne o `CardapioDbContext`, os quatro repositórios SQL Server e a configuração da assembly de migrations. Os mapeamentos continuam no contexto e a tradução de erros SQL Server continua nos repositórios e em `SqlServerWriteErrorClassifier`. A API passa apenas o identificador e a conexão para esse registro, sem escolher repositórios individualmente.

O SQL Server atual permanece em `src/Cardapio.Infrastructure`. Quando houver outro banco, criar `src/Cardapio.Infrastructure.<Provider>` como projeto separado, com contexto, repositórios, classificação de erros, migrations e snapshot próprios. O novo identificador só deve ser aceito após registrar o conjunto completo e verificar a suíte de contrato em banco de testes dedicado. Um processo seleciona somente um conjunto.

O procedimento de deploy está no `README.md`: selecionar o provider, preparar o banco, aplicar apenas as migrations correspondentes, verificar histórico e schema e iniciar a API. A seleção de provider não move dados. Não houve migration, alteração de schema nem acesso ao banco principal nesta fase.

## Verificação

- Os oito casos de `PersistenceProviderSelectionTests` foram escritos antes do código de produção e passaram.
- `rtk dotnet build Cardapio.sln --no-restore -m:1 --no-incremental`: sete projetos, zero erros e warnings.
- `rtk dotnet test Cardapio.sln --no-build --no-restore -m:1`: 257 testes passaram.
- `rtk dotnet format Cardapio.sln --verify-no-changes --no-restore --include ...` passou para todos os arquivos C# alterados. A verificação de formato da solução inteira ainda aponta whitespace preexistente em `tests/Cardapio.IntegrationTests/AuthTeamContractTests.cs:227`; esse teste não foi alterado.
