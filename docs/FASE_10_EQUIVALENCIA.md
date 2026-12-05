# Fase 10 — matriz de equivalência

Fonte de verdade: [CARDAPIO_API_PROJECT.md](CARDAPIO_API_PROJECT.md), seção 6. Todos os caminhos abaixo têm prefixo `/api`; `/docs` e `/docs-json` são endpoints de documentação. O inventário exato de 47 pares método/caminho está fixado em `PhaseTenRouteContractTests.Openapi_paths_and_methods_match_the_approved_api_inventory`.

| Grupo | Entrada a conferir | Saída a conferir | Casos de borda e status |
| --- | --- | --- | --- |
| Fundação | `GET /`, `GET /health`, sem parâmetros | 200, campos exatos e casing camelCase | Sem prefixo, `/mesa/{token}` e rota removida: 404; health sem diagnóstico interno |
| Autenticação | Login `{email,password}`; refresh com cookie e `Origin`; logout com `Origin` | Login/refresh: 200 `{accessToken,tokenType,expiresIn,role}` e cookie HttpOnly; logout: 204 sem corpo | Email/senha inválidos: 400; credenciais/refresh inválidos: 401; Origin ausente/fora da lista: 403; reutilização de refresh revoga família |
| Equipe | `GET`, `POST /team-members`; criação `{name,email,password,role}` | Lista 200; criação 201 `{id,name,email,role,isActive}` sem hash | Bearer ausente: 401; perfil proibido: 403; limites de nome/senha e role: 400; email duplicado: 409 |
| Cardápio | Categorias `{name}`; produtos `{name,description?,price,available?,categoryId}`; filtros de listagem | 200/201 com schema e preço em reais; remoção 204; listagem `{items,meta}` | Limites, paginação e campos opcionais: 400; preço acima do máximo: 422; ausente/invisível: 404; categoria com produto: 409; visibilidade por perfil |
| Pedido avulso | Criação `{customerName,items:[{productId,quantity}]}`; status `{status}`; filtros `from,to` | Criação 201 com snapshots e trackingToken só na emissão; tracking 200 sem token; listas/resumos 200; status 200 | Itens 0/51, quantidade 0/100, datas sem fuso/invertidas: 400; token ausente: 401; perfil/transição proibida: 403; ID/invisível: 404; corrida/estado terminal: 409; total acima de int32: 422 |
| Mesa | Criação `{label}`; filtros `active,from,to`; rotação sem corpo | Criação 201 e rotação 200 com `menuUrl`; consulta 200; desativação/remoção 204 | Label vazio/81, filtros incompletos: 400; Bearer ausente: 401; perfil proibido: 403; QR inválido/rotacionado/desativado: 404 |
| Sessão | Entrada `{tableToken,name}`; mutações com token e `If-Match: "revision"`; item `{productId,quantity,observation?}` | Entrada 201 com token individual só na emissão; leitura/mutação 200 com `revision`; remoção/saída 204 | Token ausente: 401; sessão/token/item de outro participante: 404; revisão ausente/formato errado: 400; revisão antiga, conta fechando, produto indisponível: 409; quantidade 0/100, observação 501: 400 |
| Pedido da sessão | Envio e alias `confirm` sem body; token individual | 201 com snapshots e trackingToken; `confirm` inclui `confirmed:true` | Cesta vazia/produto indisponível/conta fechando: 409; token ausente: 401; participante incompatível: 404; total acima de int32: 422; falha não esvazia cesta |
| Conta e lotes | Leitura/fechamento por participante ou WAITER; lotes sem body | 200 com total em centavos, visibilidade correta e `affectedCount`; fechamento congela total | Bearer/token ausente: 401; perfil proibido: 403; conta ausente: 404; cesta não vazia, estado inválido e corridas: 409; total JSON fora de faixa: 422; rollback completo |

## Execução pendente

- Criar matriz por operação de permissões OWNER, MANAGER, WAITER, KITCHEN, anônimo e portador de token opaco, com casos permitido e proibido.
- Conferir schemas OpenAPI e payloads reais de cada rota, inclusive campos opcionais, `null`, limites, status 204/400/401/403/404/409/422 e envelopes de erro.
- Verificar sigilo em respostas e logs com marcadores sintéticos, snapshots financeiros, concorrência e migrations em SQL Server de testes dedicado.
- Auditar dependências, executar build/testes/lint e revisar documentação de release antes de marcar os demais critérios do roadmap.
