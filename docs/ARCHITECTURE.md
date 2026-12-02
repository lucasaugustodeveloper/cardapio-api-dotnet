# Arquitetura

## Estado do documento

Este documento descreve a arquitetura alvo para a réplica .NET da especificação em [`CARDAPIO_API_PROJECT.md`](CARDAPIO_API_PROJECT.md). A FASE 0 entrega a solução em camadas, contratos `GET /api` e `GET /api/health`, e infraestrutura local de SQL Server. Os demais componentes abaixo continuam como decisões e estrutura propostas até serem implementados.

## Visão geral

Aplicação HTTP modular em ASP.NET Core 10. Todas as rotas da API usam obrigatoriamente o prefixo global `/api`. SQL Server é a fonte persistente dos dados da réplica .NET. A API publica OpenAPI e mantém os contratos, estados e regras de acesso especificados no documento de referência.

Fluxo de dependências:

```text
HTTP (Endpoints/Controllers)
        ↓
Aplicação (casos de uso, validação, autorização)
        ↓
Domínio (regras, estados, cálculos)
        ↓
Infraestrutura (SQL Server, tokens, relógio)
```

As dependências apontam para o domínio e para interfaces de aplicação. Regras de negócio não dependem de ASP.NET Core, EF Core ou detalhes de transporte.

## Módulos

- **Bootstrap/configuração:** valida variáveis, configura JSON, CORS, rate limiting (100 requisições por 60 segundos), autenticação, autorização e OpenAPI.
- **Identity:** login, JWT de acesso, refresh rotativo, logout, famílias de refresh token, usuários e políticas por perfil.
- **Menu:** categorias, produtos, disponibilidade, filtros, paginação e exclusão lógica.
- **Orders:** pedidos avulsos e de mesa, snapshots de preço, tracking, transições e resumos operacionais.
- **Tables:** mesas, token QR, sessão de visita, participantes e cestas individuais.
- **Accounts:** consulta, solicitação e fechamento de conta da visita.
- **Persistence:** mapeamentos relacionais, migrations, transações, constraints e queries.

Uma organização inicial possível em `src/` é `Api`, `Application`, `Domain` e `Infrastructure`, com testes em `tests/`. A estrutura física pode evoluir desde que os limites de dependência sejam preservados.

## Persistência e consistência

SQL Server armazena entidades com UUID (`uniqueidentifier`). Valores monetários são persistidos em centavos inteiros; os itens do pedido guardam snapshots de nome, preço, total de linha, participante e observação. Tokens QR, de participante e de acompanhamento são emitidos em texto uma única vez e persistidos como hash SHA-256.

Constraints e transações devem proteger unicidade de email e hashes, uma conta/sessão ativa por mesa e um item por participante + produto na cesta. Envio de cesta, ações em lote e fechamento de conta são atômicos. Operações concorrentes da mesma sessão/conta devem ser serializadas ou detectar revisão obsoleta e responder 409.

## Segurança e borda HTTP

- JWT HS256 de acesso com duração de 15 minutos.
- Refresh em cookie HttpOnly, rotação, janela de 7 dias e limite absoluto de 30 dias.
- `Origin` validado em refresh/logout; CORS por allowlist exata e com credenciais.
- Cookie `Secure` em produção; `SameSite` configurável, com `none` apenas em produção sob HTTPS.
- Senhas armazenadas com hash apropriado; nunca expor hash de senha ou token persistido.
- Validar entrada na borda e preservar códigos e formato de erro do contrato.
- O QR contém caminho destinado ao frontend (`/mesa/{token}`); essa rota e a imagem QR não pertencem à API.

## Operação

Configuração obrigatória: `ConnectionStrings__Default` (connection string do SQL Server) e `JWT_SECRET` (mínimo 32 bytes). Configuração adicional: `PORT`, `NODE_ENV`, `CORS_ORIGINS` e `AUTH_COOKIE_SAME_SITE`. O ambiente de desenvolvimento local deve usar SQL Server em container ou uma instância local; Docker Compose deve iniciar apenas o banco, enquanto a aplicação roda separadamente.

Os testes de integração usam um banco SQL Server dedicado, configurado separadamente (por exemplo, `ConnectionStrings__Test`). Ele não pode compartilhar o banco principal da aplicação. Migrations e rotinas que apagam ou recriam dados de teste devem operar somente nesse banco dedicado.

OpenAPI deve descrever os endpoints e contratos. A referência usa `/docs` e `/docs-json`; a réplica deve expor equivalentes estáveis e documentados. Migrações são aplicadas no deploy antes de iniciar a versão nova.

## Observabilidade

Registrar logs estruturados com correlação de requisição e eventos operacionais relevantes, sem registrar credenciais, cookies, JWTs ou tokens opacos. Métricas do produto seguem o contrato descrito em `CARDAPIO_API_PROJECT.md`; métricas técnicas podem ser adicionadas sem alterar esse contrato.

## Fora da arquitetura atual

Frontend, geração de imagem QR, pagamentos, uploads, WebSocket, notificações, Redis e relatórios de vendas não fazem parte da réplica fiel especificada.
