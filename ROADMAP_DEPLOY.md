# Roadmap de deploy no Azure

## Objetivo e estado atual

Este documento descreve os passos para publicar a Cardápio API .NET 10 no Azure e automatizar CI/CD com GitHub Actions. É um plano: o Dockerfile já está versionado, mas o repositório ainda não contém workflows em `.github/workflows/` nem infraestrutura Azure como código. O Compose existente é somente para SQL Server local; não deve ser usado como definição de produção.

## Arquitetura alvo

- **Azure App Service (Linux, container customizado):** hospeda a API ASP.NET Core. Usar imagem de container versionada pelo SHA do commit, health check em `/api/health`, HTTPS obrigatório e deployment slot para validar a versão antes do swap para produção.
- **Azure Container Registry (ACR):** armazena imagens imutáveis produzidas pelo CI.
- **Azure SQL Database:** persistência gerenciada. Produção e testes devem usar bancos/servidores separados; nunca aplicar migrations ou limpeza de testes no banco de produção.
- **Azure Key Vault:** guarda `JWT_SECRET` e credenciais temporárias necessárias. Preferir identidade gerenciada do App Service para ler segredos e, como evolução, autenticação SQL sem senha.
- **Application Insights / Log Analytics:** telemetria, disponibilidade e alertas. Logs não podem conter tokens, cookies, connection strings nem credenciais.

Para um ambiente inicial, App Service com acesso controlado ao endpoint do Azure SQL pode ser mais simples. Para produção com maior exigência de isolamento, integrar o App Service a uma VNet e usar Private Endpoint/Private Link para SQL, desabilitando acesso público ao banco. Evitar habilitar “Allow Azure services and resources to access this server” como regra permanente: essa opção amplia o acesso a serviços de outras assinaturas. Consulte [conectividade segura do Azure SQL](https://learn.microsoft.com/azure/azure-sql/database/security-best-practice?view=azuresql) e [regras de firewall do Azure SQL](https://learn.microsoft.com/azure/azure-sql/database/firewall-configure?view=azuresql).

## Fase 1 — Preparar a aplicação para container

- [x] Criar `Dockerfile` multi-stage para restaurar, compilar/publicar e executar a API em imagem .NET 10 suportada, como usuário não-root.
- [x] Garantir que o container escute em `0.0.0.0` na porta configurada pelo App Service. A imagem escuta em `8080`; configurar `PORT=8080` e `WEBSITES_PORT=8080` no App Service.
- [ ] Configurar App Service Health check para `/api/health`. O endpoint responde somente `{ "status": "ok" }` e não comprova conectividade com banco; adicionar validação operacional de dependências separadamente sem alterar o contrato público.
- [x] Não incluir `.env`, segredos, dados de seed, certificados privados ou artefatos locais na imagem.
- [ ] Manter Swagger/OpenAPI desabilitado fora de `Development`, conforme implementação atual.
- [ ] Definir `ASPNETCORE_ENVIRONMENT=Production`, `NODE_ENV=production`, `CORS_ORIGINS` com origens HTTPS exatas e `AUTH_COOKIE_SAME_SITE` conforme topologia do frontend. Usar `none` somente sob HTTPS quando frontend e API forem sites distintos.
- [ ] Validar que reverse proxy/HTTPS forwarding do App Service é reconhecido pela aplicação, especialmente para redirect HTTPS e cookie `Secure`.

## Fase 2 — Provisionar Azure

- [ ] Criar resource group por ambiente e recursos com nomes/locais consistentes.
- [ ] Criar Azure SQL Database com backups e retenção adequados; provisionar usuário/identidade da aplicação com permissões mínimas. Separar produção, staging e CI/testes.
- [ ] Criar ACR e App Service Plan + Web App for Containers. Para produção, configurar deployment slot `staging` e instância/capacidade adequada à carga.
- [ ] Ativar HTTPS only, domínio e certificado TLS, logs de aplicação e retenção, Application Insights, alertas de disponibilidade/erros e política de backup/recuperação.
- [ ] Configurar Managed Identity no App Service e conceder somente acesso necessário ao Key Vault e, quando adotado, Azure SQL.
- [ ] Configurar rede: preferir Private Endpoint para SQL em produção e restringir saída/entrada. Se o banco usar endpoint público, permitir somente origens controladas e nunca abrir para todos.
- [ ] Definir estratégia de migração reversível: migrations compatíveis com a versão anterior durante slot swap, backup/restore verificado e procedimento de rollback. Não presumir que rollback de código desfaz migration.

### Configuração da API no App Service

Definir configurações pelo App Service Configuration/Key Vault references, nunca pelo repositório:

| Chave | Uso |
| --- | --- |
| `ConnectionStrings__Default` | Connection string do Azure SQL. Preferir identidade gerenciada quando suportado pela configuração do driver; caso contrário armazenar credenciais em Key Vault. |
| `JWT_SECRET` | Valor aleatório com pelo menos 32 bytes UTF-8; armazenar em Key Vault e rotacionar com plano para invalidar/renovar sessões. |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `NODE_ENV` | `production` |
| `CORS_ORIGINS` | Lista separada por vírgula de origens exatas HTTPS do frontend, sem caminhos ou barra final. |
| `AUTH_COOKIE_SAME_SITE` | `strict` para frontend/API no mesmo site; `none` somente se forem sites distintos e ambos usarem HTTPS. |
| `PORT` | Porta interna escolhida para o container, coerente com `WEBSITES_PORT`. |

Não configurar `DevelopmentOwner:*`, não executar `--seed-demo` em Azure e não reutilizar credenciais previsíveis do README/Compose.

## Fase 3 — CI obrigatório no GitHub Actions

Criar workflows versionados em `.github/workflows/`. O workflow de CI deve rodar em `pull_request` para a branch principal e em `push` para branches relevantes. Usar permissões mínimas por job, `actions/checkout`, setup do SDK .NET 10, cache NuGet e versões fixadas/revisadas das actions.

Pipeline mínimo obrigatório:

1. Restaurar solução (`dotnet restore Cardapio.sln`).
2. Compilar em modo Release (`dotnet build Cardapio.sln -c Release --no-restore`).
3. Executar testes unitários (`dotnet test tests/Cardapio.UnitTests/Cardapio.UnitTests.csproj -c Release --no-build`).
4. Executar testes de integração com `ConnectionStrings__Test` apontando para SQL Server descartável dedicado ao job, por exemplo um serviço SQL Server em container provisionado pelo runner. Aplicar migrations somente nesse banco isolado; nunca fornecer credenciais ou rede do banco de produção ao job de PR.
5. Publicar resultados de testes e falhar o job quando build, qualquer teste ou preparação do banco falhar.
6. Em pushes elegíveis (não em PR de fork), construir imagem Docker e publicar no ACR com tags imutáveis `github.sha`; opcionalmente gerar SBOM/scan de vulnerabilidades como etapa de segurança.

Executar a verificação equivalente antes de publicar localmente:

```bash
dotnet build Cardapio.sln -c Release
dotnet test Cardapio.sln -c Release
```

Os testes de integração atuais usam a configuração `ConnectionStrings:Test` e são proibidos de usar o banco principal. Confirmar no workflow que a variável de teste aponta para instância/banco exclusivo, com nome e credenciais dedicados ao CI.

## Fase 4 — Exigir CI aprovado antes do merge

Configurar no GitHub:

- [ ] Proteger a branch principal com pull request obrigatório e bloquear push direto.
- [ ] Marcar como **Required status checks** os jobs de build, testes unitários e testes de integração (e demais verificações que forem mandatórias). Selecionar os nomes de check que aparecem após uma execução real do workflow.
- [ ] Exigir que checks sejam concluídos com sucesso e exigir aprovação de revisão conforme política do projeto; desabilitar merge administrativo que ignore as regras, se disponível.
- [ ] Habilitar resolução de conversas e impedir merge com checks pendentes/falhos.
- [ ] Garantir que PRs de forks não recebem segredos Azure nem executam etapas de publicação/deploy.

O CI aprovado é a condição de merge: uma falha ou check ausente bloqueia a integração na branch principal. GitHub documenta esse controle como required status checks e proteção da branch ([documentação](https://docs.github.com/en/pull-requests/concepts/deploying-code)).

## Fase 5 — GitHub Actions autenticado no Azure e deploy

- [ ] Registrar uma aplicação/identidade federada no Microsoft Entra ID para GitHub OIDC. Criar federated credential vinculada ao repositório e ao contexto esperado (`main` ou environment de produção); conceder apenas papéis necessários para publicar imagem no ACR e atualizar o App Service.
- [ ] Configurar no workflow `permissions: id-token: write` e `contents: read`; autenticar com `azure/login` via OIDC (`client-id`, `tenant-id`, `subscription-id`). Não usar publish profile nem segredo de service principal de longa duração. Veja [deploy de container no App Service com GitHub Actions](https://learn.microsoft.com/azure/app-service/deploy-container-github-action).
- [ ] Criar GitHub Environments separados, por exemplo `staging` e `production`, com branches permitidas e segredos/configuração específicos. Para produção, ativar required reviewers quando disponível no plano/repositório.
- [ ] Fazer deploy de staging somente após CI verde e publicação da imagem; executar smoke check em `/api/health` e um fluxo de leitura seguro.
- [ ] Aplicar migrations como etapa explícita e auditável antes de expor a nova versão. Executá-las com credencial restrita e rede autorizada, usando artifact/job versionado; não depender de várias instâncias da API aplicando migrations simultaneamente no startup.
- [ ] Validar staging; então aprovar o job `production`, atualizar o slot de staging e executar swap após health checks. Manter imagem anterior disponível para rollback.
- [ ] Impedir concorrência de deploys para o mesmo ambiente e garantir que somente a branch/tag de release autorizada alcance produção.

### Ordem dos jobs recomendada

```text
pull_request ──> CI (restore, build, unit, integration) ──> checks obrigatórios para merge
main após merge ──> CI ──> build/push imagem SHA ──> deploy staging ──> smoke checks
                                                    └──> aprovação environment production
                                                         ──> migrations ──> deploy slot ──> health ──> swap
```

O GitHub Environment pausa o job de deploy até as proteções configuradas serem satisfeitas e restringe o acesso aos segredos do ambiente; confira disponibilidade de required reviewers no plano e visibilidade do repositório ([ambientes e regras de proteção](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/manage-environments), [aprovação de deploy](https://docs.github.com/en/actions/how-tos/deploy/configure-and-manage-deployments/review-deployments)).

## Fase 6 — Verificação, operação e aceite

- [ ] Confirmar por URL pública `GET /api/health` e validar códigos HTTP, TLS, CORS e cookies de autenticação no domínio final.
- [ ] Verificar login/refresh/logout e as permissões com contas provisionadas por canal seguro; criar o OWNER inicial por procedimento operacional controlado, nunca por seed de demonstração.
- [ ] Conferir que a API não publica Swagger em produção, e que logs/telemetria não incluem segredos ou tokens.
- [ ] Configurar alertas de falha de health check, aumento de 5xx, saturação/conexões SQL, falha de deploy e expiração de certificado.
- [ ] Documentar responsáveis, janela de deploy, rollback de slot e recuperação do banco; testar restauração de backup.
- [ ] Só marcar deploy como concluído após validar CI requerido, fluxo de staging, aprovação de produção, migrations, smoke checks e rollback.

## Critério de conclusão

Deploy é considerado implantado quando a infraestrutura está provisionada, segredos ficam fora do código, CI obrigatório bloqueia merges sem build e todos os testes passando, deploy usa OIDC e imagem imutável, staging é validado, produção requer as aprovações definidas e existe procedimento verificado de rollback/recuperação.
