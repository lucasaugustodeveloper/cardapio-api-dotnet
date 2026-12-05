# Plano de trabalho

O checklist acompanha a réplica .NET da especificação em [`CARDAPIO_API_PROJECT.md`](CARDAPIO_API_PROJECT.md). As caixas são marcadas após implementação e verificação. Fundação HTTP, autenticação, cardápio, pedidos, mesas, contas e os entregáveis de seed/documentação da FASE 9 estão implementados; equivalência e release continuam pendentes.

## 1. Fundação

- [x] Remover o endpoint de exemplo `/weatherforecast` e definir endpoint raiz/health conforme decisão do contrato.
- [x] Organizar solução em API, aplicação, domínio e infraestrutura.
- [x] Validar configuração obrigatória (`ConnectionStrings__Default`, `JWT_SECRET`) e parâmetros (`PORT`, CORS, ambiente e SameSite).
- [x] Configurar SQL Server, persistência, migrations e ciclo de vida de conexão.
- [x] Configurar validação de entrada e fronteira HTTP (formatos de erro, CORS, rate limiting e OpenAPI com Swagger UI em `/docs` e JSON em `/docs-json`).
- [x] Criar ambiente local reproduzível com SQL Server e instruções atualizadas.
- [x] Configurar banco SQL Server exclusivo para testes de integração, separado do banco principal. **Aceite:** `ConnectionStrings:Test` aponta para `CardapioTests`; a factory de integração usa essa conexão e a migration foi aplicada somente nele.

## 2. Modelo e autenticação

- [x] Modelar entidades, UUIDs, índices, constraints e relações especificados.
- [x] Implementar hashing e verificação de senha e provisionamento local de OWNER.
- [x] Implementar login e access JWT HS256 de 15 minutos.
- [x] Implementar refresh rotativo, família, janela de 7 dias, limite absoluto de 30 dias e revogação.
- [x] Implementar logout, cookie HttpOnly e validação de Origin.
- [x] Implementar cadastro/listagem de equipe e policies para OWNER, MANAGER, WAITER e KITCHEN.
- [x] Testar autenticação, rotação, revogação, cookies e permissões.

## 3. Cardápio

- [x] Implementar CRUD de categorias com conflito quando houver produtos vinculados.
- [x] Implementar produtos, preços em centavos, disponibilidade e remoção lógica.
- [x] Implementar filtros públicos/administrativos, busca e paginação.
- [x] Testar limites financeiros, visibilidade e comportamento de produto removido/indisponível.

## 4. Pedidos

- [x] Implementar criação pública de pedido avulso com snapshots e token de tracking.
- [x] Implementar consulta de tracking por token e cancelamento autorizado de pedido QR.
- [x] Implementar listagem por perfil e transições com responsável e timestamps.
- [x] Implementar resumo operacional e resumo de aprovações com regras de período e fuso.
- [x] Testar transições inválidas, concorrência de estado, snapshots e agregações.

## 5. Mesas, sessões e cestas

- [x] Implementar gestão lógica de mesas, emissão/rotação/revogação de token e resolução QR.
- [x] Implementar conta/sessão ativa por mesa e entrada concorrente de múltiplos participantes.
- [x] Implementar token próprio do participante e isolamento de suas operações.
- [x] Implementar cesta, observações, limites e incremento de `revision` com `If-Match`.
- [x] Implementar envio individual da cesta, limpeza atômica e alias legado `/confirm`.
- [x] Implementar saída do participante limpando a cesta e cancelamento do pedido QR pelo participante antes de PREPARING.
- [x] Testar concorrência de revisão, isolamento, atomicidade da saída e do envio QR.

## 6. Contas e operações em lote

- [x] Implementar listagem de pedidos da conta e envio/cancelamento em lote transacional.
- [x] Implementar consulta pública e de garçom com totais por participante.
- [x] Implementar solicitação de fechamento bloqueando novos envios.
- [x] Implementar fechamento por WAITER, total congelado e liberação para visita seguinte.
- [x] Testar totais, visibilidade dos pedidos, homônimos, fechamento concorrente e atomicidade.

## 7. Entrega

- [x] Iniciar a Fase 6 da troca de banco com auditoria de leitura de contagens, assinaturas e totais nos dois providers; documentar mapa de dados e roteiro preliminar de corte.
- [x] Implementar e ensaiar exportação/importação, comparação operacional e retorno de uma instalação populada entre providers em bancos temporários de teste; corte real depende de backup restaurado e autorização específica.

- [ ] Comparar rotas e schemas gerados com a especificação e OpenAPI da referência.
- [ ] Completar testes unitários, integração HTTP e concorrência.
- [x] Criar seed repetível com dados demonstrativos, restrito a desenvolvimento.
- [x] Atualizar README e exemplos HTTP para refletir capacidades realmente implementadas.
- [x] Documentar deploy, aplicação de migrations e variáveis de produção.
- [ ] Executar build, testes e revisão de dependências antes da primeira versão funcional.
