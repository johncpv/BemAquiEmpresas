# INT-06a-1 — Definição do aplicativo: o Conecta deixa de ser fixo no código (sem mudar comportamento)

| Campo | Valor |
|---|---|
| ID | INT-06a-1 |
| Título | Todo ponto que hoje assume o Conecta passa a ler uma **definição de aplicativo** (`IAppDefinitions`); só o Conecta existe nesta story; nenhum comportamento muda |
| Tamanho | M |
| Status | Ready (revisão de arquitetura e segurança de 02/12/2026 aplicada) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §3, §4, §22 (contrato por rota) e adendos à ADR 0053 · [ADR 0053](../adr/0053-aplicativos-conectados.md) · [plano](../integracoes/api-financeira/00-plano.md) §6 · [revisão](../revisoes/2026-12-02-revisao-int-06a.md) |
| Dependências | INT-01 a INT-05 (Done) |
| Bloqueia | INT-06a-2 |
| Repositórios | ERP |
| Ordem | 1 (marco M1) |

## User story
Como **operador da plataforma BemAqui**, quero **que a base de aplicativos conectados leia tudo o que hoje é "do Conecta" de uma definição de aplicativo**, para **ligar outros aplicativos depois (INT-06a-2) sem que o Conecta perceba nenhuma mudança**.

## Por que esta story existe
A revisão de 02/12/2026 achou mais de 15 pontos do código que tratam o Conecta como fixo, e só uma parte estava na INT-06a original. Mexer nisso junto com a entrada de parceiros punha a autenticação de produção em risco numa entrega grande. A INT-06a foi dividida: **esta story só troca "Conecta fixo" por "definição do aplicativo"**, com o Conecta como única definição, e vai para produção sozinha. A INT-06a-2 acrescenta os parceiros.

## A definição do aplicativo
`IAppDefinitions` (BuildingBlocks) devolve `AppDefinition` por `client_id`. Nesta story existe uma implementação só, que monta a definição do Conecta a partir do que já existe (`Integrations:Conecta`, `ConectaWebhookOptions` e o registro da INT-05). Campos:

| Campo | Conecta |
|---|---|
| `ClientId` | o configurado (fonte única: `IAppDefinitions`; o `ConectaRegistrationRules` passa a ler daí) |
| `Name` | "Conecta" |
| `IsFirstParty` | sim |
| `RequiredModule` | `conecta` |
| `Contracts` | `integration-v1` |
| `AllowedScopes` | `ConnectedAppScopes.Conecta` |
| `RedirectUris`, `StartUrl` | os de hoje |
| `RequiresPairing` | sim |
| `WebhookUrl`, `WebhookAllowedHosts`, `DefaultEventTypes` | os de `ConectaWebhookOptions` |
| `SecretHashes` | os de hoje (variável ou registro da INT-05), com o vencimento de cada um |
| `Status` | Homologado |
| `NotificationTexts` (revogação, reautorização) e `SettingsPath` | os textos e o link de hoje |

## Critérios de aceite

### Regressão (nada muda para o Conecta)
1. **Dado** as suítes do Conecta (`Identity/ConnectedAppTests`, `Webhooks/OutboundWebhookTests`, `Webhooks/WhatsAppConectaTests`, `AppApi/IntegrationApiTests`, `AppApi/IntegrationQuoteRequestTests`, `Platform/PlatformAuthTests.Conecta`), **quando** rodam depois desta story, **então** passam **sem nenhuma asserção alterada**.
2. **Dado** o documento `integration-v1` e o `openapi.json` interno, **quando** o teste de contrato roda, **então** não há diferença.
3. **Dado** o banco, **quando** esta story sobe, **então** não há migration (nem de catálogo nem de tenant).

### Pontos fixos que passam a ler a definição
4. **Camada 1 por aplicativo.** O `ConnectedAppRequirementHandler` e o `PermissionHandler` deixam de usar a constante `conecta` e passam a exigir o `RequiredModule` do aplicativo do token, lido do `ConnectedAppGrant` (campos novos `RequiredModule`, `IsFirstParty`, `Contracts`, preenchidos na autenticação). O metadado estático `RequiresModuleMetadata("conecta")` das rotas de aplicativo vira um marcador próprio (`RequiresAppModuleMetadata`), e o `EndpointAuthorizationTests` passa a aceitá-lo.
5. **`/oauth/*` e `/connected-apps`.** A camada 1 deixa de ser `RequireModule("conecta")` no grupo: `/oauth/token` e `/oauth/revoke` conferem o módulo do aplicativo autenticado pelo `client_id`; `/oauth/connect` e o consentimento conferem o módulo do aplicativo do pedido. Para o Conecta o resultado é idêntico ao de hoje.
6. **Avisos de saída.** `OutboundSubscriptionService` (criar, `MissingEventsAsync`, hosts aceitos no `UpdateAsync`) usa URL, hosts e tipos padrão **da definição do aplicativo da conexão** (`OutboundSubscription.ClientId`). Aplicativo sem URL de avisos fica sem inscrição. O `OutboundWebhookDelivery.SkipReasonAsync` confere o módulo do aplicativo da inscrição, e não `conecta` fixo.
7. **Administração dos avisos.** `OutboundWebhooksAdmin` (`CurrentAsync`, `ListAsync`, contador de parados) filtra pelo `ClientId` do aplicativo pedido; a página do Conecta passa o do Conecta.
8. **Manutenção diária e ciclo de vida.** `ConnectedAppJobs.ReconsentAsync` avalia, **por conexão**, o módulo do aplicativo dela; textos e link das notificações (`ConnectedAppJobs`, `AppConnectionLifecycle`) vêm da definição.
9. **Conexão própria.** `AppConnectService.SelfAsync` devolve o `client_id` da conexão do token, e não o do Conecta.
10. **Origem e auditoria.** A origem "Conecta" nos pedidos de venda e de orçamento (`IntegrationOrderEndpoints`, `IntegrationQuoteEndpoints`) é decidida por `IsFirstParty`/`ClientId` da definição, e não comparando `ClientId` com o código do módulo. O nome na auditoria ("Integração {nome} (autorizada por Fulano)", `AppTokenAuthenticator`) vem de `Definition.Name`.
11. **Módulo da auditoria das conexões e inscrições.** `OutboundSubscription` e a conexão passam a ser auditadas no módulo `settings` (neutro), e não `conecta` (`WebhooksServiceCollectionExtensions`, `IdentityInfrastructure`). Quem tem `settings.view` lê a trilha, como quem administra Integrações.

### Contrato por rota (ADR 0058 §22)
12. Toda rota com `RequireConnectedApp()` ou `RequireConnectedAppSelf()` declara o **contrato** a que pertence (`integration-v1` agora). O `ConnectedAppRequirementHandler` recusa (403 `insufficient_scope`) o token cujo aplicativo não tem esse contrato na definição. Um teste de varredura falha se alguma rota de aplicativo ficar sem contrato.
13. Rotas que são **do Conecta** e não de um contrato de negócio (`POST /integration/whatsapp-opt-outs`, `POST /integration/customers/{id}/identity-challenges`, busca de cliente por documento ou telefone) passam a exigir também `IsFirstParty`. Para o Conecta nada muda.

### Reservas
14. A lista de ações nunca concedidas a aplicativo fica **num lugar só** (`ModuleCatalog.ReservedActions`), usada pelo `ConnectedAppScopes` e pelo `PinRules`, sem mudar o conteúdo.
15. O `client_id` do Conecta é reservado: a definição dele vem sempre da configuração, antes de qualquer outra fonte (a INT-06a-2 acrescenta o catálogo atrás).

## Regras de negócio e técnicas
- **Sem migration e sem tela.** Sem rota nova; o `POST /oauth/connect` ganha `clientId` opcional (padrão: o Conecta), o que muda só o `openapi.json` interno de forma aditiva. Regerar o Orval; a tela do Conecta não muda.
- **Nenhum `"conecta"` literal** fora da montagem da definição do Conecta, do `ModuleCatalog` e das telas/ajuda do Conecta. Teste de arquitetura conta as ocorrências permitidas.
- **Cache:** a definição do Conecta é montada da configuração e do registro da INT-05 com o mesmo cache e a mesma invalidação de hoje.
- **Deploy:** SaaS primeiro, conferir o Conecta (conexão, renovação, aviso de teste), depois a Konebras, com dump antes.

## O que muda (arquivos)
`BuildingBlocks`: `IAppDefinitions`, `AppDefinition`, `ConnectedAppEndpoints` (marcador e contrato), `OutboundSubscriptionService`, `OutboundWebhookDelivery`, `OutboundWebhooksAdmin`, `WebhooksServiceCollectionExtensions`, `ModuleCatalog.ReservedActions`, `WhatsAppEndpoints`. `Host`: `ConnectedAppAuthentication` (`ConnectedAppRequirementHandler`), `PermissionAuthorization`. `Identity`: `ConnectedAppEndpointsMap`, `OAuthAuthorizeService`, `OAuthTokenService`, `AppTokenAuthenticator`, `AppConnectService`, `ConnectedAppJobs`, `AppConnectionLifecycle`, `IdentityInfrastructure`, `PinRules`. `Parties`: `IntegrationCustomerEndpoints`. `Sales`: `IntegrationOrderEndpoints`. `Commercial`: `IntegrationQuoteEndpoints`. `Platform`: `ConectaRegistrationRules`. Testes: `EndpointAuthorizationTests` (marcador), arquitetura (literal `conecta`, contrato por rota).

## Plano de testes
- Regressão: as seis suítes do CA 1, sem asserção alterada; contrato `integration-v1`.
- Unidade: montagem da definição do Conecta; reservas únicas.
- Integração: um teste por ponto dos CA 4 a 13 que prove que o valor vem da definição (definição falsa de teste com outro `client_id`, módulo e URL, **só no teste**, sem catálogo).
- Arquitetura: rota de aplicativo sem contrato; literal `conecta` fora dos lugares permitidos.

## Fora do escopo
Catálogo, aplicativo parceiro, liberação por tenant, segredo por credencial e isolamento entre aplicativos (INT-06a-2). Telas (INT-06b).

## Change Log
- 02/12/2026: criada a partir da divisão da INT-06a, depois da revisão independente de arquitetura e segurança (achados C1–C4, A1–A3, M3–M6). Decisões do mantenedor: dividir a story; contrato por rota; auditoria das conexões no módulo `settings`; `client_id` do Conecta reservado.
- 02/12/2026: concluída. `IAppDefinitions`/`AppDefinition` com o Conecta como única definição (configuração + registro da INT-05); camada 1, contrato por rota, avisos de saída, manutenção, notificações, auditoria em `settings` e origem de pedido/orçamento leem a definição. Sem migration e sem tela nova; `integration-v1` intacto; openapi interno só ganhou `clientId` opcional em `ConnectStartInput`.
