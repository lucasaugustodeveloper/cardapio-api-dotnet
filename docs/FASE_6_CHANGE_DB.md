# Fase 6 da troca de banco — dados e operação

## Implementação

`MigrationAudit.CaptureAsync` lê as 12 entidades mapeadas, produz contagem e SHA-256 por tipo, e soma centavos de pedidos, itens e contas fechadas. `Compare` informa somente tipo e campo divergente. A assinatura inclui IDs, relações, hashes persistidos, snapshots, estados e datas como propriedades escalares; não imprime registros nem hashes de tokens.

`MigrationTransfer.ExportAsync` lê as entidades em memória sem gravar arquivo. `ImportAsync` exige migrations aplicadas e destino sem linhas da aplicação, insere em ordem de dependências dentro de uma transação, resolve a autorreferência de refresh e compara o inventário antes do commit. Qualquer erro ou diferença deixa a transação sem commit. `CopyAsync` verifica novamente a origem antes do commit. O comando separado `tools/Cardapio.DataMigration` oferece `verify` e `copy --apply`. Ele exige os nomes esperados dos bancos e não mostra connection strings nem conteúdo dos registros. A aplicação HTTP não copia dados ao mudar `Persistence__Provider`.

O processo mantém o conjunto exportado inteiro na memória. Dimensione e ensaie a operação para o volume real antes de qualquer corte. Datas são normalizadas para UTC e precisão de microssegundos, que é a precisão comum aos dois providers; frações menores são truncadas de forma determinística. Nenhum banco ou dado de produção foi acessado nesta implementação.

## Mapa de dados para uma cópia futura

| Ordem | Entidade | Relações e cuidado de migração |
| --- | --- | --- |
| 1 | `User` | Preservar UUID, email, perfil, estado e hash de senha. |
| 2 | `RefreshTokenFamily` | Referência a `User`, validade absoluta e revogação. |
| 3 | `RefreshToken` | Referência à família e a outro token em `ReplacedByTokenId`; inserir a autorreferência depois dos tokens. Preservar somente o hash. |
| 4 | `Category` | Preservar UUID e datas. |
| 5 | `Product` | Referência à categoria, centavos, disponibilidade e exclusão lógica. |
| 6 | `DiningTable` | Preservar UUID, estado e somente o hash do QR. |
| 7 | `TableAccount` | Referências à mesa e ao usuário que fechou; preservar `FinalTotalCents` e datas. |
| 8 | `TableOrderSession` | Referências à mesa e à conta; preservar revisão e atividade. |
| 9 | `TableOrderParticipant` | Referência à sessão, atividade e somente o hash do token. |
| 10 | `TableOrderItem` | Referências ao participante e produto; preservar quantidade, observação e data. |
| 11 | `Order` | Referências opcionais à mesa, conta, sessão, participante e aprovador; preservar histórico de estados, totais, datas e somente o hash de tracking. |
| 12 | `OrderItem` | Referência ao pedido e referências opcionais a produto e participante. Preservar snapshots de nome, preço, pessoa, observação e total de linha mesmo quando o produto mudou ou foi excluído. |

Os UUIDs são mantidos, sem remapeamento, para preservar todas as relações e credenciais já emitidas. O destino para importação deve estar vazio e preparado com as migrations do provider escolhido. Campos monetários são inteiros em centavos, sem conversão por ponto flutuante. O valor da assinatura será diferente se qualquer campo persistido divergir, exceto frações de segundo inferiores a um microssegundo conforme a regra acima.

## Procedimento operacional

1. Registrar versões da API e das migrations de origem e destino. Aplicar **somente** as migrations do provider de destino em banco vazio, conforme o README. Conferir `__EFMigrationsHistory`, constraints e índices. O comando de cópia não executa migrations.
2. Definir janela de manutenção, impedir novas escritas na API e aguardar requisições em voo terminarem. O transferidor detecta mudanças observadas na origem, mas não substitui o congelamento de escrita. Não há sincronização contínua.
3. Fazer backup nativo da origem, restaurá-lo em ambiente isolado, verificar a restauração e registrar o ponto de recuperação. Manter a origem intacta durante o corte. O teste `Backup_copy_restores_source_history_into_a_fresh_database` ensaia a cópia lógica; a restauração do backup nativo depende da infraestrutura do operador.
4. Definir `CARDAPIO_MIGRATION_SOURCE_PROVIDER`, `CARDAPIO_MIGRATION_SOURCE_CONNECTION`, `CARDAPIO_MIGRATION_SOURCE_DATABASE` e os três equivalentes `TARGET` por meio do gerenciador de segredos. `PROVIDER` aceita `SqlServer` ou `PostgreSql`; `DATABASE` deve coincidir com o banco da connection string. Usar credenciais com acesso apenas aos bancos pretendidos. Não passar segredos na linha de comando.
5. Executar `rtk dotnet run --project tools/Cardapio.DataMigration -- copy --apply`. O destino deve estar vazio; uma falha reverte toda a importação. Em seguida executar `rtk dotnet run --project tools/Cardapio.DataMigration -- verify` e exigir código de saída zero. Conferir também schema, constraints, amostras de pedidos históricos, hashes e funcionalidade HTTP; inventários iguais não provam que operadores conhecem os tokens em texto já emitidos.
6. Apontar `Persistence__Provider` e `ConnectionStrings__Default` para o destino, iniciar a API e executar o roteiro HTTP dos dois providers. Liberar escrita só após a validação.
7. Para retornar **antes** de liberar escrita, parar a API e restaurar a configuração da origem intacta. Depois de liberar escrita no destino, bloquear novas escritas e copiar o estado atualizado para um **novo banco vazio** do provider anterior, verificar, então apontar a API para esse novo banco. Não reutilizar a origem antiga, que estará defasada. Como alternativa, restaurar o backup nativo aceitando explicitamente a perda de escritas posteriores ao ponto de recuperação. O teste `Return_copy_preserves_writes_made_after_cutover` ensaia a primeira opção.

Executar migrations, backup/restauração e cópia em produção somente com autorização específica do responsável e após ensaio no volume real. O comando não foi executado em produção neste trabalho.
