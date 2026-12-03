# Revisão de arquitetura e segurança da INT-06a (02/12/2026)

Revisão independente, só de leitura, da story INT-06a, da ADR 0058 e do plano da API financeira (§4.1, §6 e §7) contra o código da `main` (`399f28e7`). Feita antes de codar, como pede o plano (§7, "Revisão de segurança antes de codar a INT-06a").

**Veredito:** a direção (um registro `IAppDefinitions` com o Conecta vindo da configuração) estava certa, mas a story cobria menos da metade dos pontos que tratam o Conecta como fixo, tinha quatro furos de isolamento e três critérios em conflito com o código. **Resultado:** a INT-06a foi dividida em [INT-06a-1](../stories/INT-06a1-definicao-do-aplicativo.md) (refatoração sem mudar comportamento) e [INT-06a-2](../stories/INT-06a2-aplicativos-parceiros-motor.md) (parceiros), e a ADR 0058 ganhou o §22 (contrato por rota).

## Achados e destino

| # | Gravidade | Achado | Onde no código | Destino |
|---|---|---|---|---|
| C1 | Crítico | A inscrição de avisos de qualquer conexão usa a URL, os hosts e os tipos do Conecta | `OutboundSubscriptionService.cs:85-101`, `:143`, `:230` | 06a-1 CA 6 |
| C2 | Crítico | A manutenção diária revoga qualquer conexão pelo módulo `conecta`; textos e link fixos | `ConnectedAppJobs.cs:24-38`, `:47`, `:57-58`, `:67`; `AppConnectionLifecycle.cs` | 06a-1 CA 8 |
| C3 | Crítico | `/oauth/*` e `/connected-apps` exigem `conecta` fixo; `/oauth/connect` não recebe `client_id` e exige pareamento | `ConnectedAppEndpointsMap.cs:21-24`, `:39`; `OAuthAuthorizeService.cs:46-64` | 06a-1 CA 5; 06a-2 CA 4 |
| C4 | Crítico | Rotas da própria conexão e escopos compartilhados dão a um parceiro poderes do Conecta: opt-out de WhatsApp sem escopo, código de identidade com `parties.view`, busca por documento e telefone | `WhatsAppEndpoints.cs:66-68`; `IntegrationCustomerEndpoints.cs:81-83` | ADR §22; 06a-1 CA 12-13; 06a-2 CA 4, 16 |
| A1 | Alto | Camada 1 fixa em dois handlers; o metadado da rota é estático | `ConnectedAppAuthentication.cs:79-81`; `ConnectedAppEndpoints.cs:54`; `PermissionAuthorization.cs:70-75`; `EndpointAuthorizationTests.cs:316-340` | 06a-1 CA 4 |
| A2 | Alto | A administração dos avisos mostra a inscrição mais recente de qualquer aplicativo | `OutboundWebhooksAdmin.cs:85-86`, `:111-118` | 06a-1 CA 7 |
| A3 | Alto | O envio confere `conecta` e não a situação do aplicativo; o publicador não olha o dono do recurso | `OutboundWebhookDelivery.cs:37`, `:136`; `OutboundSubscriptionService.cs:337-340` | 06a-1 CA 6; 06a-2 CA 13, 18 |
| A4 | Alto | Idempotência com chave primária só em `key`: B recebe 409 pela chave de A; leitura por id devolve o `externalId` do outro | `BemAquiDbContext.cs:149`; `IdempotencyFilter.cs:46`, `:89-91`; `IntegrationOrderEndpoints.cs:63-79`, `:211` | 06a-2 CA 19-20 |
| A5 | Alto | Tetos de busca e de pedidos de orçamento por tenant: um aplicativo derruba o outro | `IntegrationLookupGuard.cs:99`, `:117`; `QuoteRequestService.cs:251` | 06a-2 CA 22 |
| A6 | Alto | `app_not_released` mudaria o `integration-v1`, em conflito com "sem diferença" | `IntegrationApi.cs:62-72`; `IntegrationOpenApi.cs:30` | 06a-2 CA 7 (`invalid_token` na API) |
| A7 | Alto | Dois caches de 30 s somados; situação presa ao cache do token | `AppConnectionCache.cs:14` | 06a-2 CA 2, 9, 13 |
| A8 | Alto | O `/oauth/token` não confere a liberação e cria linha no tenant | `OAuthTokenService.cs:55-60`; `OAuthAuthorizeService.cs:250-256` | 06a-2 CA 7-8 |
| M1 | Médio | Enumeração e tempo no `/oauth/token`; partição do limite por `client_id` não autenticado | `OAuthTokenService.cs:54-57`; `AuthRateLimiting.cs:201-203`, `:257-270` | 06a-2 CA 12 |
| M2 | Médio | A chamada não considera os escopos permitidos atuais do aplicativo | `PermissionService.cs:51-54`; `ConnectedAppScopes.cs:78` | 06a-2 CA 14-15 |
| M3 | Médio | Lista de ações nunca concedidas duplicada | `ConnectedAppScopes.cs:19-20`; `PinRules.cs:70` | 06a-1 CA 14 |
| M4 | Médio | O módulo da auditoria é por tipo de entidade e não pode "vir do aplicativo" | `AuditableEntityRegistry.cs:77-80`; `WebhooksServiceCollectionExtensions.cs:47`; `IdentityInfrastructure.cs:152` | 06a-1 CA 11 (`settings`) |
| M5 | Médio | Nome na auditoria, conexão própria e origem decididos pelo Conecta | `AppTokenAuthenticator.cs:70`; `AppConnectService.cs:70`; `IntegrationOrderEndpoints.cs:202`; `IntegrationQuoteEndpoints.cs:58` | 06a-1 CA 9-10 |
| M6 | Médio | `client_id` do Conecta não reservado | índice único de `identity.connected_apps` | 06a-1 CA 15; 06a-2 CA 2 |
| M7 | Médio | Catálogo fora do ar não pode derrubar o Conecta | — | 06a-2 CA 3 |
| M8 | Médio | "Ambiente" com dois sentidos; sem tenant de teste até a INT-12 | — | 06a-2 glossário e CA 11 |
| M9 | Médio | Lista de nomes de parceiros num repositório público | — | 06a-2 CA 24 (hash) |
| M10 | Médio | Critério "antes e depois da migration" não testável | — | 06a-1 CA 1-3 |
| B1–B4 | Baixo | Seed patch redundante; métrica já leva o `client_id`; duas fontes do `ClientId` do Conecta; alerta do `/oauth/token` sem o aplicativo | `PermissionService.cs:44-45`; `IntegrationApi.cs:171-176`; `ConectaRegistrationRules.cs:22`; `OAuthTokenService.cs:75` | 06a-2 CA 5, 23; 06a-1 tabela da definição |

## Decisões do mantenedor (o PO pode rever)
1. Dividir a INT-06a em 06a-1 (sem mudar comportamento, deploy próprio) e 06a-2 (parceiros).
2. **Contrato por rota** (ADR 0058 §22): rota de aplicativo declara o contrato; parceiro só chama `partner-finance-v1`; rotas exclusivas do Conecta exigem primeira parte; módulos proibidos a parceiro.
3. Idempotência isolada por prefixo do `client_id` do parceiro, sem migration da tabela de idempotência; a chave do Conecta não muda.
4. Token de aplicativo não liberado ou suspenso responde 401 `invalid_token` na API; `app_not_released` só na API interna do "Conectar".
5. `StartUrl` obrigatório (`https`) para parceiro; "exige pareamento" na definição.
6. Auditoria de conexões e inscrições no módulo `settings`.
7. Nomes de parceiros no teste de varredura guardados como SHA-256.
8. Credencial de teste recusada em todo tenant até a INT-12.
