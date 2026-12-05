# PRD — Cardápio API

## Estado

Este PRD descreve o produto alvo da réplica .NET com base em [`CARDAPIO_API_PROJECT.md`](CARDAPIO_API_PROJECT.md). A base ASP.NET Core 10, autenticação/equipe, cardápio, pedidos avulsos com ciclo operacional, administração de mesas, tokens QR, entrada de participantes, cestas, envio QR individual, operações em lote e contas de mesa estão implementados. A FASE 9 acrescenta seed de demonstração local, exemplos HTTP e documentação de OpenAPI e deploy.

## Problema

Restaurantes precisam publicar um cardápio, receber pedidos de clientes no balcão ou por QR em mesas, encaminhar pedidos à equipe e acompanhar o consumo de cada visita até o fechamento da conta. A API deve permitir esses fluxos sem depender de pagamento online ou de uma interface web própria.

## Objetivos

- Expor catálogo público e ferramentas de administração do cardápio.
- Receber pedidos avulsos rastreáveis e pedidos individuais por participante de uma mesa.
- Dar à equipe controles com permissões claras para aprovar, preparar, entregar e cancelar pedidos.
- Manter uma conta por visita à mesa, com totais consistentes e fechamento por garçom.
- Preservar integridade financeira, segurança dos tokens e consistência sob concorrência.
- Publicar contratos HTTP/OpenAPI para integração com um frontend separado.

## Não objetivos

Frontend, imagem do QR Code, pagamentos, fotos/uploads, modificadores, traduções, tags dietéticas, WebSocket, notificações, cache Redis, recuperação de senha e relatórios de vendas.

## Usuários

- **Cliente:** consulta produtos, cria pedido avulso ou entra na sessão QR, mantém sua cesta e acompanha seu pedido.
- **Garçom (`WAITER`):** aprova e entrega pedidos, acompanha contas e fecha visitas solicitadas.
- **Cozinha (`KITCHEN`):** inicia e conclui preparo.
- **Gerente (`MANAGER`):** administra produtos, categorias, equipe e métricas.
- **Proprietário (`OWNER`):** controla a operação e tem visão administrativa integral.

## Escopo funcional

1. **Autenticação/equipe:** login, access token curto, refresh rotativo em cookie HttpOnly, logout e cadastro/listagem de equipe sem criação pública de OWNER.
2. **Cardápio:** CRUD de categorias e produtos, filtros, paginação, disponibilidade e remoção lógica.
3. **Pedidos:** criação avulsa, tracking por token, pedidos QR individuais, snapshots financeiros, cancelamento autorizado, transições e resumos.
4. **Mesas/sessões:** emissão e revogação de token QR, entrada de participantes, cestas separadas, controle de revisão e envio individual da cesta com snapshots e tracking. Operações em lote de pedidos da mesa também estão implementadas.
5. **Contas:** solicitação de fechamento, visão por participante, total não cancelado e fechamento por WAITER com total congelado.
6. **Plataforma:** SQL Server por padrão ou PostgreSQL por configuração, validação, autorização, CORS, rate limiting, OpenAPI e configuração segura. A seleção de provider exige banco preparado e não migra dados; instalações populadas usam o comando separado e o procedimento de corte da Fase 6.

As rotas, payloads, permissões, limites e transições normativas estão detalhados em `CARDAPIO_API_PROJECT.md` e prevalecem sobre resumos deste PRD.

## Requisitos não funcionais

- Até 100 requisições por 60 segundos por padrão global.
- `ConnectionStrings__Default` e `JWT_SECRET` obrigatórios; segredo JWT com pelo menos 32 bytes.
- CORS por allowlist explícita; `Origin` exigido em refresh/logout.
- Refresh em cookie HttpOnly e Secure em produção.
- Tokens opacos persistidos apenas como SHA-256.
- Dinheiro persistido em centavos; snapshots não mudam quando o produto é editado.
- Operações críticas de cesta, lote e fechamento são atômicas; conflito de revisão/estado retorna 409.
- Testes unitários e de integração cobrem regras, permissões, contratos e concorrência.

## Critérios de sucesso

- Rotas e formatos compatíveis com a especificação, todas sob o prefixo obrigatório `/api`.
- Migrações preservam relações, unicidade e invariantes do modelo.
- Fluxos completos de login, catálogo, pedido avulso, QR, pedido de participante e fechamento são reproduzíveis por chamadas HTTP.
- OpenAPI e exemplos correspondem ao comportamento real.
- Nenhum token ou hash de senha aparece em respostas/logs; snapshots e totais permanecem consistentes após alterações e concorrência.

## Premissas e riscos

- O frontend e a geração visual de QR são mantidos por outro sistema.
- A especificação descreve a implementação NestJS de referência; compatibilidade é definida pelo contrato, não pelo framework.
- As operações de mesa e conta têm maior risco de corrida; devem ser protegidas por transações, locks ou controle otimista com revisão.
- Os dados de seed são previsíveis e exclusivamente locais.
