# Regras do projeto

1. Se não conseguir ou não souber, pare e me avise. Não mexa no que já está funcionando só para uma parte rodar.
2. Rode os testes e lint antes de dizer que terminou. Se falhar, me mostre o erro.
3. Mude só o necessário para a tarefa. Quer refatorar algo? Pergunte antes.
4. Siga as pastas, os nomes e as bibliotecas que o projeto já usa. Dependência nova, só perguntando antes.
5. Config local e arquivos de ambiente (.env, .env.local) nunca entram no commit. Mudanças de config no diff: me avide antes. Migration, schema e dados de produção: Só com o meu Ok.
6. Nunca utiliza nenhuma bilbioteca que esteja em RC.
7. Nunca troque as extensões do projeto.

## Documentação do projeto

Antes de implementar uma feature, consulte os documentos pertinentes em `docs/`:
- `docs/CARDAPIO_API_PROJECT.md`: contrato funcional e rotas.
- `docs/RULES.md`: regras obrigatórias de implementação.
- `docs/ARCHITECTURE.md` e `docs/DESIGN.md`: arquitetura e decisões de design.
- `docs/PRD.md`: objetivos e escopo do produto.
- `docs/TASKS.md`: plano de trabalho e estado das tarefas.

Estas regras orientam a implementação .NET da especificação em [`CARDAPIO_API_PROJECT.md`](CARDAPIO_API_PROJECT.md). A base HTTP da FASE 0 foi entregue; não interpretar requisitos futuros como comportamento já disponível.

## Fonte da verdade

- `CARDAPIO_API_PROJECT.md` define o contrato funcional, os campos, limites, rotas, permissões e critérios de equivalência.
- `ARCHITECTURE.md`, `DESIGN.md`, `PRD.md` e `TASKS.md` resumem decisões e plano; em caso de divergência funcional, corrigir os documentos derivados.
- Não alterar silenciosamente formatos, status HTTP, regras de visibilidade ou transições.

## Implementação

- Usar .NET 10 e manter os limites entre HTTP, aplicação, domínio e infraestrutura.
- Publicar todas as rotas HTTP da API sob o prefixo obrigatório `/api`.
- Validar entrada na borda e retornar erros consistentes com o contrato.
- Exigir autorização por perfil em cada caso de uso protegido; UUID não é credencial.
- Usar transações e constraints para invariantes que envolvam múltiplas entidades.
- Testes de integração devem usar um banco SQL Server dedicado, separado do banco principal. Migrations, limpeza e fixtures de teste não podem apontar para o banco principal.
- Preservar snapshots em pedidos e dinheiro em centavos inteiros.
- Fazer alterações de estado condicionadas ao estado atual e detectar revisão de sessão obsoleta.

## Segurança e dados

- Nunca armazenar token QR, de participante ou tracking em texto puro; persistir SHA-256 e revelar token apenas ao emitir/rotacionar.
- Nunca retornar ou registrar senha, hash de senha, JWT, refresh token, cookie ou token opaco.
- Segredos vêm de configuração de ambiente/secret store; `.env` local não deve ser versionado.
- Validar `Origin` para refresh/logout e configurar CORS com origens exatas.
- Cookie de refresh é HttpOnly; `Secure` em produção; `SameSite=none` somente com HTTPS.
- Seed com credenciais previsíveis só pode ser usado em desenvolvimento local.

## Compatibilidade

- Mudança de contrato requer atualização de OpenAPI, exemplos e testes correspondentes.
- Preservar códigos: 400 para entrada inválida, 401 para autenticação inválida, 403 para perfil proibido, 409 para conflito e 422 para valor fora de faixa, conforme a rota.
- Consultas de conta devem respeitar a diferença documentada entre total agregado e pedidos visíveis.
- O caminho `/mesa/{token}` é do frontend, não criar endpoint homônimo na API.
- Não implementar recursos listados como ausentes sem uma mudança explícita de escopo.

## Qualidade

- Cobrir regras de domínio, autorização, concorrência e persistência com testes unitários e de integração.
- Manter migrations revisáveis e aditivas sempre que possível; não editar migration já aplicada para corrigir estado de produção.
- Não documentar endpoint ou capacidade como pronta antes de estar implementada e verificada.
