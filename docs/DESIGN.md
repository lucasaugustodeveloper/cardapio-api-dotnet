# Design

## Princípios

1. Reproduzir o contrato observável definido em [`CARDAPIO_API_PROJECT.md`](CARDAPIO_API_PROJECT.md), mesmo quando a implementação interna em .NET for diferente da referência NestJS.
2. Separar pedidos avulsos de pedidos individuais enviados por participantes de uma mesa.
3. Tratar a conta como uma visita à mesa; fechar a conta não significa registrar pagamento.
4. Tornar permissões, transições de estado e condições de concorrência explícitas.
5. Preferir operações atômicas e restrições no banco para invariantes que não podem depender apenas da aplicação.

SQL Server é o provider padrão; PostgreSQL pode ser escolhido no startup com banco previamente preparado. A seleção não transfere dados. Para instalações populadas, o [roteiro de migração](FASE_6_CHANGE_DB.md) exige preservar UUIDs, hashes persistidos, snapshots e centavos e comparar inventários antes de liberar escrita no destino.
O transferidor de dados é um comando separado, exige destino vazio e grava em transação. Datas são comparadas em UTC com precisão de microssegundos para refletir o limite comum de SQL Server e PostgreSQL.

## Contratos e convenções

- Rotas com prefixo `/api`.
- IDs UUID; JSON em camelCase; erros compatíveis com o formato padrão da referência (`statusCode`, `message`, `error`, podendo incluir `code`).
- Preços de entrada/saída de produto em reais com até duas casas. Persistir e calcular pedidos em centavos inteiros. Rejeitar quantias acima de `2.147.483.647` centavos quando aplicável; total de conta deve usar tipo largo e só virar número JSON quando seguro.
- Paginação de produtos começa em 1, padrão e máximo de 20.
- Busca de produto por nome parcial e sem distinção de caixa.
- Datas dos resumos usam ISO 8601 com fuso explícito; padrão de período diário usa `America/Sao_Paulo`; `from` inclusivo e `to` exclusivo.

## Perfis

| Perfil | Responsabilidade principal |
| --- | --- |
| `OWNER` | Administração integral e visão gerencial |
| `MANAGER` | Administração do cardápio/equipe e visão gerencial |
| `WAITER` | Aprovação e entrega de pedidos, operação e fechamento de contas |
| `KITCHEN` | Preparo e atualização dos estados de cozinha |

O OWNER inicial é provisionado pelo seed ou por processo externo. Não há cadastro público de OWNER.

## Máquina de estados de pedido

```text
PENDING_WAITRESS → SENT_TO_KITCHEN → PREPARING → READY → DELIVERED
        └────────────────┐
                         ↓
                     CANCELLED
```

`CANCELLED` pode ser alcançado de `PENDING_WAITRESS` ou `SENT_TO_KITCHEN`; é terminal. `DELIVERED` também é terminal. A autorização para cada transição está na especificação funcional. Atualizações condicionais ao estado atual impedem transições concorrentes inválidas.

## Fluxos principais

### Pedido avulso

Cliente envia nome e itens → API verifica disponibilidade e cria snapshots → pedido fica `PENDING_WAITRESS` → resposta inclui token opaco de acompanhamento → cliente consulta tracking pelo token.

### Pedido em mesa

QR resolve mesa → primeiro participante abre conta e sessão; demais participantes entram na mesma sessão → cada participante edita somente sua cesta → cada envio transforma apenas aquela cesta em pedido individual e a limpa → equipe aprova/prepara/entrega cada pedido.

### Fechamento de conta

Participante solicita fechamento com todas as cestas ativas vazias → conta fica `CLOSE_REQUESTED` e bloqueia novos envios → WAITER consulta totais e discriminação por pessoa → WAITER fecha a conta e o total é congelado. Nenhum pagamento é processado.

## Visibilidade e privacidade

- Catálogo público mostra somente produtos ativos e disponíveis; OWNER/MANAGER podem consultar indisponíveis e removidos conforme filtros documentados.
- Token de acompanhamento, token de participante e token QR são credenciais bearer próprias, em headers ou path conforme a rota; não confiar em UUID isolado como autorização.
- Escritas de sessão usam `If-Match: "{revision}"`; entrada, edição, remoção e saída são serializadas na transação e incrementam a revisão uma vez. Ausência de revisão válida retorna 400; revisão obsoleta retorna 409.
- A conta soma pedidos não cancelados, inclusive pendentes. A lista `orders[]` de conta mostra somente pedidos aprovados por WAITER e não cancelados; essa diferença deve ser explicada na documentação da API.
- Totais por pessoa usam ID de participante, não nome, para evitar juntar pessoas homônimas.

## Decisões de interface

Validação retorna 400; não autenticado retorna 401; sem permissão retorna 403; conflitos de estado/concorrência retornam 409; valores fora da faixa retornam 422. Respostas de remoção/logout usam 204 onde indicado na especificação.

OpenAPI deve incluir autenticação, headers de tokens, cookies, parâmetros, exemplos e respostas de erro. Os exemplos executáveis e o documento OpenAPI devem acompanhar alterações de contrato.
