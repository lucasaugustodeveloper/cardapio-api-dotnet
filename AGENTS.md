# Instruções do projeto

## Contexto obrigatório

Antes de implementar uma feature, consulte os documentos relevantes:

- [`CARDAPIO_API_PROJECT.md`](docs/CARDAPIO_API_PROJECT.md): contrato funcional completo, rotas, payloads, permissões, limites e critérios de equivalência. É a fonte de verdade para comportamento.
- [`docs/RULES.md`](docs/RULES.md): regras de implementação, segurança e compatibilidade.
- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) e [`docs/DESIGN.md`](docs/DESIGN.md): arquitetura alvo, fluxos e decisões de design.
- [`docs/PRD.md`](docs/PRD.md): objetivos, usuários, escopo e critérios de sucesso.
- [`docs/TASKS.md`](docs/TASKS.md): plano de implementação e estado das tarefas.

Leia primeiro o documento funcional e as regras; consulte os demais conforme a feature. Os documentos descrevem principalmente o estado alvo. O repositório ainda é um scaffold .NET: não trate um requisito documentado como capacidade implementada sem verificar o código.

## Regras essenciais

- Projeto ASP.NET Core em .NET 10. Todas as rotas HTTP da API devem usar o prefixo obrigatório `/api`.
- A réplica deve manter rotas, formatos, permissões, códigos de erro e regras de visibilidade descritos em `CARDAPIO_API_PROJECT.md`.
- Mantenha separação entre HTTP, aplicação, domínio e infraestrutura; regras de negócio não devem depender de detalhes do framework ou do banco.
- Persistência alvo: SQL Server. Use UUIDs, migrations, constraints e transações para preservar invariantes.
- Testes de integração devem usar um banco SQL Server dedicado e separado do banco principal; nunca executar migrations, limpeza ou dados de teste no banco principal.
- Dinheiro persistido e calculado em centavos inteiros; pedidos guardam snapshots que não mudam com edições posteriores do produto.
- Tokens QR, de participante e de acompanhamento devem ser aleatórios, armazenados apenas como SHA-256 e revelados somente ao emitir/rotacionar.
- Proteja rotas por perfil. Um ID UUID sozinho não autentica nem autoriza acesso.
- Refresh usa cookie HttpOnly, rotação e validação de `Origin`; CORS usa allowlist explícita. Nunca exponha ou registre segredos, cookies, JWTs, hashes de senha ou tokens.
- Preserve atomicidade de envio de cesta, operações em lote e fechamento de conta; detecte conflitos de estado/revisão conforme o contrato.
- Mudanças de contrato exigem atualizar OpenAPI, exemplos e documentação. Não descreva capacidades como prontas antes de implementá-las.
- Recursos listados como ausentes na especificação ficam fora do escopo até solicitação explícita.

## Configuração e comandos

- `ConnectionStrings__Default` e `JWT_SECRET` são obrigatórios para a aplicação funcional; `JWT_SECRET` deve ter no mínimo 32 bytes.
- Use `.env` somente localmente e nunca o versione. Seed com credenciais previsíveis é apenas para desenvolvimento.
- Siga [`/home/lucas/.codex/RTK.md`](/home/lucas/.codex/RTK.md): sempre prefixe comandos de shell com `rtk` (por exemplo, `rtk dotnet build`).

## Manutenção da documentação

Ao alterar comportamento, atualize `CARDAPIO_API_PROJECT.md` se o contrato mudou e mantenha coerentes os documentos derivados em `docs/`. Marque itens em `docs/TASKS.md` somente após implementação e verificação correspondentes.
