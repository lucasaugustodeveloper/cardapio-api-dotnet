# Roadmap para isolar a persistência e permitir trocar o banco

## Objetivo e limites

Permitir que os casos de uso e as rotas da Cardápio API continuem iguais quando uma implementação de persistência para outro banco for selecionada. A troca deve ocorrer na composição da aplicação e na configuração do ambiente, depois que o banco escolhido tiver esquema, migrations e testes próprios. Este documento é um plano; nenhuma etapa abaixo está implementada por sua existência.

O contrato funcional continua sendo [`docs/CARDAPIO_API_PROJECT.md`](docs/CARDAPIO_API_PROJECT.md). SQL Server permanece como padrão; PostgreSQL também está selecionável por configuração durante a Fase 5. Trocar o provider não migra dados automaticamente nem significa trocar uma conexão de produção em tempo de execução.

## Situação atual e pontos de acoplamento

| Área | Estado no código | Trabalho necessário |
| --- | --- | --- |
| Identidade | `IIdentityStore` está em `Cardapio.Application`; `IdentityStore` implementa EF Core em `Cardapio.Infrastructure/Persistence`. | Preservar o contrato de login e rotação; isolar lock SQL Server e tratamento de unicidade. |
| Cardápio | `MenuService` implementa `IMenuService` e acessa `CardapioDbContext` diretamente. | Separar regras de visibilidade, preço e atualização das consultas e escritas EF. |
| Pedidos | `OrderService` implementa `IOrderService` e combina regras, consultas, transações e `ExecuteUpdateAsync`. | Preservar snapshots, mudanças condicionais de estado, relatórios e token de tracking. |
| Mesas e contas | `TableService` implementa `ITableService` e combina regras com locks `UPDLOCK`/`HOLDLOCK`, transações e atualizações em lote. | Isolar a persistência sem dividir operações que precisam ser atômicas. |
| Modelo e registro | `CardapioDbContext` contém mapeamentos e SQL específico; `AddCardapioPersistence` chama `UseSqlServer` diretamente. | Manter implementação SQL Server funcional e criar ponto de seleção de provider quando houver outro. |
| Testes | Testes HTTP usam SQL Server dedicado `CardapioTests` e vários inspecionam o contexto diretamente. | Preservar esses testes e criar uma suíte de contrato reutilizável para cada provider. |

Arquivos centrais: `src/Cardapio.Application/{Identity,Menu,Orders,Tables}`, `src/Cardapio.Infrastructure/{Persistence,Menu,Orders,Tables}`, `src/Cardapio.Api/Program.cs` e `tests/Cardapio.IntegrationTests`.

## Regras de desenho

- Interfaces dos repositórios ficam em `Cardapio.Application` e usam tipos do domínio ou modelos de leitura da aplicação. Não expõem `DbContext`, `DbSet`, `IQueryable`, `IAsyncEnumerable` dependente de contexto, SQL, `SqlException` ou tipos de um provider.
- Os serviços de aplicação coordenam validação, autorização pertinente ao caso de uso, cálculo e respostas. Repositórios executam leitura e escrita persistentes, inclusive operações condicionais e transações que o banco precisa garantir.
- Projetar métodos a partir dos casos de uso e agregados. Evitar um `IRepository<T>` genérico com `GetAll`/`Save` para tudo: ele não expressa revisão, estados esperados, isolamento ou operações em lote.
- Definir resultados de persistência sem códigos HTTP: encontrado/ausente, aplicado/conflito, unicidade violada e falha inesperada. A borda atual continua responsável pelos códigos e formatos HTTP definidos no contrato.
- Cada operação composta tem uma fronteira transacional clara. Não deixar envio da cesta, fechamento de conta ou lote dependerem de `SaveChanges` separados em repositórios sem transação comum.
- Preservar UUIDs, dinheiro em centavos, snapshots imutáveis de pedido, hashes SHA-256, constraints, unicidade, revisão de sessão e respostas 400/401/403/404/409/422 conforme a rota.
- Manter `Cardapio.Domain` e `Cardapio.Application` sem referência a EF Core ou pacotes de banco. Migrations, SQL e tradução de exceções ficam na infraestrutura do provider.

## Fase 0 — Levantar a linha de base

- [x] Registrar as dependências atuais entre API, aplicação e infraestrutura e localizar todos os usos de `CardapioDbContext`, SQL bruto, `ExecuteUpdateAsync`, transações e exceções SQL. Ver [`docs/FASE_0_CHANGE_DB.md`](docs/FASE_0_CHANGE_DB.md).
- [x] Montar uma matriz por operação: dados lidos/escritos, filtros e ordenação, condição de concorrência, limite transacional, resultado esperado e teste existente. Cobrir identidade, cardápio, pedido avulso, pedido de mesa, sessão, lote e conta. Ver [`docs/FASE_0_CHANGE_DB.md`](docs/FASE_0_CHANGE_DB.md).
- [x] Conferir se os testes existentes exercitam simultaneidade de refresh, entrada de participantes, `If-Match`, envio/cancelamento em lote e fechamento; registrar lacunas concretas antes de mudar a implementação. A lacuna identificada de refresh concorrente tem teste novo; concorrência/rollback de lote ainda está registrada como lacuna.
- [x] Confirmar que `ConnectionStrings:Test` aponta apenas para banco SQL Server de teste. Não executar migration, limpeza ou fixture no banco principal.
- [x] Rodar build, testes e lint atuais e registrar falhas preexistentes, sem alterar código para mascará-las. Build e 206 testes passaram; a verificação de formato reportou whitespace preexistente e não há comando de lint C# configurado. Ver [`docs/FASE_0_CHANGE_DB.md`](docs/FASE_0_CHANGE_DB.md).

**Aceite:** matriz de operações revisável e linha de base registrada. Os critérios de equivalência estão ligados aos testes e ao documento funcional.

## Fase 1 — Definir contratos de persistência

- [x] Conservar `IIdentityStore` como ponto de partida e decidir, durante a implementação, se o nome será mantido ou alinhado aos demais repositórios sem mudar comportamento.
- [x] Criar contratos de menu, pedidos e mesas/contas em `Cardapio.Application`, com métodos específicos para consultas, gravações e operações condicionais. Separar modelos de leitura quando retornar entidades rastreadas implicaria vazamento de EF.
- [x] Representar explicitamente resultados concorrentes, por exemplo `Applied`, `NotFound` e `Conflict`, nos métodos que alteram estado ou revisão. Não converter qualquer `DbUpdateException` em 409.
- [x] Descrever no contrato o que é atômico: rotação/revogação de refresh; criação de pedido e snapshots; envio de cesta e remoção dos itens; alterações em lote; solicitação e fechamento de conta.
- [x] Definir a posse da transação por operação. Para fluxos sensíveis, preferir um método de repositório que execute toda a mudança atômica; se múltiplos repositórios participarem, introduzir uma unidade de trabalho compartilhada e documentar sua vida útil.
- [x] Manter paginação, filtros, ordenação e projeções como parâmetros tipados. Não aceitar predicados EF ou `IQueryable` nos contratos.

Decisões e evidências desta fase: [`docs/FASE_1_CHANGE_DB.md`](docs/FASE_1_CHANGE_DB.md).

**Aceite:** os contratos compilam sem dependência de EF/SQL Server e permitem representar todas as operações levantadas na Fase 0, inclusive conflitos e rollback.

## Fase 2 — Migrar um fluxo por vez para os contratos

Ordem sugerida: identidade existente → cardápio → pedidos avulsos → mesas, sessões e contas. Em cada fluxo:

- [x] Colocar a orquestração e as regras do caso de uso em `Cardapio.Application`, mantendo as interfaces de serviço consumidas pelos endpoints.
- [x] Implementar o repositório SQL Server em `Cardapio.Infrastructure` usando o `CardapioDbContext` atual.
- [x] Ajustar a injeção de dependência em `src/Cardapio.Api/Program.cs` para ligar serviço de aplicação e repositório SQL Server no mesmo escopo por requisição.
- [x] Preservar formato JSON, permissões, visibilidade, status HTTP, mensagens/códigos de erro documentados e comportamento de tokens.
- [x] Executar testes unitários e HTTP do fluxo antes de iniciar o seguinte; comparar os resultados com a linha de base.

No cardápio, validar busca sem distinção de caixa, exclusão lógica e visibilidade pública. Em pedidos, validar snapshots, tracking e atualização condicionada ao estado anterior. Em mesas/contas, validar revisão `If-Match`, isolamento de participante, total da conta e a diferença entre pedidos somados e pedidos visíveis.

**Aceite:** endpoints não conhecem repositórios concretos; casos de uso não conhecem `CardapioDbContext`; testes existentes continuam passando após cada migração de fluxo.

Fase concluída por fluxo: identidade já usava `IIdentityStore`; cardápio usa `IMenuRepository`; pedidos avulsos e operação usam `IOrderRepository`; mesas, sessões e contas usam `ITableRepository`. Os serviços de aplicação e repositórios SQL Server são registrados no mesmo escopo. Evidências em [`docs/FASE_2_CHANGE_DB.md`](docs/FASE_2_CHANGE_DB.md).

## Fase 3 — Conter os detalhes do SQL Server

- [x] Manter no provider SQL Server as consultas com `UPDLOCK`, `HOLDLOCK` e `ROWLOCK`, e documentar a garantia de concorrência de cada uma.
- [x] Concentrar a tradução de erros de unicidade e concorrência (`SqlException`, contagem de linhas afetadas, conflito de revisão) na infraestrutura, preservando a distinção entre erro esperado e falha interna.
- [x] Manter no mapeamento SQL Server índices filtrados, checks, tipos de coluna, chaves e deleções restritas. Não mover SQL de constraint para o domínio.
- [x] Preservar migrations SQL Server já aplicadas; correções futuras usam novas migrations revisáveis.
- [x] Manter seed de desenvolvimento restrito ao provider/ambiente apropriado, sem executar migrations no startup normal.

**Aceite:** busca no código de aplicação não encontra SQL, tipos EF ou exceções do provider; as invariantes continuam protegidas também no banco SQL Server.

Evidências e garantias: [`docs/FASE_3_CHANGE_DB.md`](docs/FASE_3_CHANGE_DB.md). Os testes novos foram escritos antes da mudança de produção; a suíte completa passou com 249 testes. O teste de integração usou somente `CardapioTests`. A migration inicial e o snapshot não foram alterados.

## Fase 4 — Preparar a escolha de provider

- [x] Definir um identificador explícito de provider na configuração, com SQL Server como valor padrão enquanto for o único implementado. Validar valor desconhecido com falha de startup sem revelar connection string.
- [x] Fazer o registro de serviços escolher o conjunto completo do provider: contexto, repositórios, mapeamentos, tratamento de erros e migrations. Evitar misturar repositórios de bancos diferentes no mesmo processo.
- [x] Definir projetos/pastas separados para providers quando o segundo for adicionado; cada um mantém suas próprias migrations e snapshot de modelo.
- [x] Definir procedimento de deployment: selecionar provider, preparar banco vazio ou migrado, aplicar somente suas migrations, verificar schema e só então iniciar a API.
- [x] Atualizar configuração de exemplo e documentação apenas quando a seleção existir de fato; não versionar `.env` nem segredos.

**Aceite:** a composição identifica claramente o provider e falha cedo em configuração inválida. A instalação SQL Server existente continua funcionando sem alteração no contrato HTTP.

Implementação e evidências: [`docs/FASE_4_CHANGE_DB.md`](docs/FASE_4_CHANGE_DB.md). Na Fase 4, `SqlServer` era o único provider implementado; PostgreSQL foi escolhido na Fase 5.

## Fase 5 — Implementar e provar o segundo banco

Esta fase depende da escolha explícita do banco de destino. Uma interface de repositório não garante equivalência entre bancos.

- [x] Selecionar provider estável compatível com .NET/EF Core usados no projeto e aprovar a dependência antes de adicioná-la, conforme `docs/RULES.md`.
- [x] Implementar repositórios, mapeamentos, constraints, índices e migrations específicos. Revisar tipos de UUID, data/hora, inteiros, comparação textual e collation.
- [x] Substituir os locks SQL Server por mecanismo equivalente do banco escolhido: bloqueio de linha, transação serializável, comparação de revisão ou atualização condicional, conforme a operação. Validar o comportamento sob concorrência real.
- [x] Traduzir erros específicos do novo provider para os mesmos resultados de persistência, sem expor detalhes do banco ao HTTP.
- [x] Provisionar banco de integração exclusivo desse provider, separado de qualquer banco principal. Aplicar migrations e fixtures somente nele.
- [x] Rodar a mesma suíte de contrato HTTP e persistência nos dois providers, incluindo falhas forçadas para provar rollback e testes paralelos para provar ausência de atualizações parciais.

**Aceite:** cada provider passa os mesmos cenários funcionais, financeiros, de segurança e concorrência; a seleção entre eles não exige alterar endpoints nem casos de uso.

PostgreSQL usa `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.3, projeto e migration próprios, os quatro repositórios e seleção por `Persistence:Provider=PostgreSql`. As suítes compartilhadas HTTP e de persistência executam os mesmos cenários funcionais, financeiros, de segurança, rollback e concorrência nos dois providers. A matriz e os resultados estão em [`docs/FASE_5_CHANGE_DB.md`](docs/FASE_5_CHANGE_DB.md).

## Fase 6 — Migração de dados e operação, se necessária

Implementação: `MigrationAudit` compara contagens, assinaturas por entidade e totais em centavos; `MigrationTransfer` copia em memória para um destino vazio, em transação, e verifica antes do commit. O comando separado oferece `copy --apply` e `verify`. O mapa, o procedimento de corte e o retorno estão em [`docs/FASE_6_CHANGE_DB.md`](docs/FASE_6_CHANGE_DB.md). Testes em bancos temporários dedicados ensaiam os dois sentidos, rollback de falha, backup lógico/restauração e retorno após novas escritas.

- [x] Tratar migração de dados como projeto separado: mapear IDs, relações, hashes, pedidos históricos, snapshots, datas e centavos; definir exportação/importação e validação de contagens e totais.
- [x] Planejar janela de corte, escrita congelada, backup verificado e retorno ao banco anterior. Não supor que mudar a configuração copia dados. O ensaio automatizado usa bancos temporários; a verificação do backup nativo real pertence à operação do ambiente.
- [x] Rever `docs/ARCHITECTURE.md`, `docs/DESIGN.md`, `docs/PRD.md`, `docs/TASKS.md`, README e roteiro de deploy para refletir providers realmente suportados e o procedimento de migrations.
- [x] Atualizar `docs/CARDAPIO_API_PROJECT.md`, OpenAPI e exemplos somente se o contrato observável mudar; qualquer mudança de contrato exige testes correspondentes. Nenhum contrato HTTP mudou nesta fase.
- [x] Executar build, lint, testes unitários e integração para cada provider antes de declarar a etapa concluída. Build com nove projetos, verificação de formato dos arquivos alterados e 326 testes passaram; a suíte compartilhada inclui ambos os providers.

**Aceite final:** uma instalação com banco já preparado pode escolher um dos providers suportados por configuração e preservar rotas, payloads, autorização, erros, totais, tokens e comportamento concorrente. A mudança de banco em produção tem procedimento de dados e rollback verificado.

A implementação e o ensaio em bancos dedicados desta fase estão concluídos. O corte em uma instalação real depende da janela, restauração de backup nativo testada no ambiente de operação e autorização específica para migrations, schema e dados de produção.

## Dependências e aprovações do projeto

O pedido deste roadmap autoriza criar o plano. A implementação das fases será uma refatoração e deverá ser combinada antes de alterar o código, conforme `docs/RULES.md`. Uma nova dependência precisa de aprovação prévia. Migration, schema e dados de produção só podem ser alterados com o OK específico do responsável. Nenhuma dessas ações é necessária para criar este documento.
