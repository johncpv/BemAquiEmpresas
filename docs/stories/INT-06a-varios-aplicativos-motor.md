# INT-06a — Vários aplicativos conectados (motor)

| Campo | Valor |
|---|---|
| ID | INT-06a |
| Título | A base de aplicativos conectados passa a ler o aplicativo de um registro: credencial, módulo, escopos permitidos e tipos de aviso por aplicativo; módulo novo `partner_apps`; liberação do aplicativo por empresa; isolamento entre aplicativos; o Conecta continua igual |
| Tamanho | M |
| Status | Draft (aguarda a ADR 0058 aceita e a revisão de arquitetura e segurança) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §1, §3, §4, §5, §6 e adendos à ADR 0053 · [ADR 0053](../adr/0053-aplicativos-conectados.md) · ADR 0008 · ADR 0046 · [plano](../integracoes/api-financeira/00-plano.md) §4.1 e §6 |
| Dependências | INT-01, INT-02, INT-03, INT-04, INT-05 (Done) |
| Bloqueia | INT-06b, INT-11 e todo o contrato financeiro v1 |
| Repositórios | ERP |
| Ordem | 1 (marco M1) |

## User story
Como **operador da plataforma BemAqui**, quero **que a base de aplicativos conectados aceite mais de um aplicativo, cada um com a sua credencial, o seu módulo e os seus escopos**, para **ligar aplicativos parceiros ao ERP sem mudar nada no Conecta e sem escrever código por parceiro**.

## Contexto (conferido no código em 01/12/2026)
- `ConnectedAppOptions` lê uma seção só, `Integrations:Conecta`: `ClientId`, `StartUrl`, `RedirectUris`, `AllowedScopes`, `RequiredModule = "conecta"` e o hash do segredo (variável ou registro da INT-05).
- `ConnectedAppScopes.Conecta` é a única lista de escopos. `IsNeverGranted` já barra `*.approve`, `finance.pay`, as reservadas e as de 2FA.
- `ConnectedAppEndpoints.ModuleCode = "conecta"` vale para toda rota com `RequireConnectedApp()`; `OutboundWebhookDelivery.ConectaModule` e a auditoria da inscrição (`AddAuditableEntity<OutboundSubscription>("conecta")`) também são fixos.
- `identity.connected_apps` já é tabela por tenant, com `ClientId`, `Name` e `RequiredModule`; hoje só tem a linha do Conecta, criada por seeder.
- O pedido de venda e o pedido de orçamento já guardam `source_app_id`, e a idempotência já usa o claim `app` (INT-04). O isolamento por aplicativo existe nos dados, mas nunca foi exercitado com dois aplicativos.
- O catálogo de avisos (`OutboundWebhookCatalog`) filtra por escopo concedido, não por aplicativo.

## Glossário
- **Aplicativo primeira parte:** o Conecta. Configuração do ambiente e registro da INT-05.
- **Aplicativo parceiro:** aplicativo de terceiro, cadastrado pela plataforma no catálogo (a tela é da INT-11).
- **Definição do aplicativo:** o que o motor precisa saber para autenticar e autorizar: `client_id`, nome, URIs de retorno, URL de início (opcional), URL de avisos, escopos permitidos, tipos de aviso, módulo exigido, hashes de segredo aceitos, ambiente (teste ou produção) e situação.
- **Liberado para a empresa:** linha em `catalog.tenant_partner_apps`. Sem ela, o tenant não vê nem conecta o aplicativo.

## Critérios de aceite

### Regressão do Conecta
1. **Dado** um tenant com o Conecta conectado, **quando** esta story sobe, **então** a conexão continua ativa, o `bqr_` renova, os avisos saem e a tela do Conecta é a mesma (teste: fluxo completo da ATD-01 antes e depois da migration, na mesma conexão).
2. **Dado** o documento `integration-v1`, **quando** o teste de contrato roda, **então** não há diferença para `docs/integracoes/openapi-integration-v1.json`.
3. **Dado** o tenant `konebras` e os demais, **quando** a migration roda, **então** nenhum dado de tenant muda: só tabelas novas no catálogo e, no tenant, colunas aditivas com padrão.

### Registro e autenticação por aplicativo
4. **Dado** o registro de definições (`IAppDefinitions`), **quando** o motor procura um `client_id`, **então** acha o Conecta (configuração e registro de hoje) ou um aplicativo parceiro do catálogo, com cache de 30 s invalidado na mudança (mesmo atraso aceito da ADR 0053 §11).
5. **[Segurança]** **Dado** um aplicativo parceiro, **quando** troca o código no `/oauth/token` com `client_secret_basic`, **então** o segredo é conferido em tempo constante contra os hashes **daquele aplicativo e daquele ambiente**; segredo de outro aplicativo, de outro ambiente ou do Conecta responde 401 `invalid_client`, sem dizer qual parte falhou.
6. **[Segurança]** **Dado** um aplicativo em situação diferente de "Em teste", "Em homologação" ou "Homologado" (rascunho ou suspenso), **quando** tenta autorizar, trocar código ou renovar, **então** recebe 401 `invalid_client`, e as conexões dele param de autenticar em até 30 s.
7. **[Segurança]** **Dado** um aplicativo que não está liberado para o tenant, **quando** alguém tenta criar a intenção de conexão ou o aplicativo chama a API com um token antigo, **então** responde 403 `app_not_released`.
8. **Dado** o tenant sem linha do aplicativo em `identity.connected_apps`, **quando** o aplicativo é liberado e alguém abre a conexão pela primeira vez, **então** a linha nasce sob demanda, com o `client_id` e o módulo exigido.

### Módulo e escopos por aplicativo
9. **Dado** o `ModuleCatalog`, **quando** o seed roda, **então** existe o módulo `partner_apps` ("Aplicativos parceiros", área Sistema, ações `view` e `edit`), fora de todos os perfis, liberável por exceção manual; o Proprietário o recebe por seed patch.
10. **[Segurança]** **Dado** um token de aplicativo parceiro, **quando** chama uma rota `/api/v1/integration/*`, **então** a camada 1 confere o **módulo do aplicativo** (`partner_apps`), e não `conecta`; tenant sem o módulo liberado responde 403 `module_not_released`. Para o Conecta, o módulo continua `conecta`.
11. **[Segurança]** **Dado** a definição de um aplicativo, **quando** os escopos permitidos incluem ação fora do `ModuleCatalog` ou ação nunca concedida (`*.approve`, `finance.pay`, reservadas, 2FA), **então** a definição é recusada na gravação e, se já estiver no banco, o escopo é ignorado na concessão (falha fechada).
12. **Dado** o consentimento, **quando** a concessão é calculada, **então** é pedidos ∩ **permitidos do aplicativo** ∩ permissões efetivas de quem autoriza; a cada chamada, concessão ∩ permissões atuais do autorizador (ADR 0053 §6, sem mudança de regra).
13. **Dado** o catálogo de avisos, **quando** a inscrição de um aplicativo é criada, **então** só entram os tipos que estão na definição do aplicativo **e** que a concessão permite; o aviso `whatsapp_message.requested` nunca vai para aplicativo parceiro.

### Isolamento entre aplicativos
14. **[Segurança]** **Dado** dois aplicativos conectados no mesmo tenant, **quando** um usa um `externalId` ou uma `Idempotency-Key` igual à do outro, **então** cada um vê só o seu recurso; a leitura do recurso do outro responde 404 igual ao de inexistente (teste com pedido de venda e pedido de orçamento, que já têm `source_app_id`).
15. **[Segurança]** **Dado** um token de um aplicativo, **quando** é usado em `/integration/connection` ou na leitura da inscrição, **então** só enxerga a conexão e a inscrição dele.
16. **Dado** o limite de uso, **quando** dois aplicativos chamam, **então** a política `app-api` conta por conexão, como hoje; a métrica `integration_rate_limited` leva o `client_id`.

### Produto genérico
17. **Dado** o repositório, **quando** o teste de varredura de arquitetura roda, **então** falha se algum nome de parceiro da lista de nomes proibidos aparecer em `src/` (código, migration, seed, texto de tela ou ajuda). A lista fica no próprio teste.
18. **Dado** a auditoria, **quando** um aplicativo escreve, **então** a origem é "Integração {nome do aplicativo} (autorizada por Fulano)", com o nome vindo da definição.

## Regras de negócio e técnicas
- **Nada de tela nesta story.** Para testar sem a INT-11, as definições de aplicativo parceiro entram por um repositório falso nos testes de integração.
- **O Conecta não migra para o catálogo.** Ele continua vindo da configuração e do registro da INT-05, por trás da mesma interface `IAppDefinitions`.
- **Segredo por aplicativo e por ambiente.** O motor só confere hash; gerar e trocar é da INT-11.
- **Ambiente:** a definição diz se a credencial é de teste ou de produção. O bloqueio "teste só em tenant de teste" é da INT-12; aqui o campo já existe e nasce "produção" para o Conecta.
- **Migrations aditivas:** `catalog.partner_apps`, `catalog.partner_app_secrets` e `catalog.tenant_partner_apps` (catálogo); nenhuma coluna removida em `identity.connected_apps`.
- **Constantes que deixam de ser fixas:** `ConnectedAppEndpoints.ModuleCode`, `OutboundWebhookDelivery.ConectaModule` e o módulo da auditoria da inscrição passam a vir do aplicativo.

## O que muda
`BuildingBlocks`: `IAppDefinitions`, módulo `partner_apps` no `ModuleCatalog`, `ConnectedAppEndpoints` e `PermissionHandler` lendo o módulo do aplicativo, catálogo de avisos filtrando por aplicativo. `Identity.Application`: `OAuthAuthorizeService`, `OAuthTokenService`, `AppTokenAuthenticator` e `AppConnectService` sem `ConnectedAppOptions` fixo. `Platform`: entidades e migration do catálogo, leitura com cache. `Architecture.Tests`: varredura de nome de parceiro.

## Telas e estados
Nenhuma tela nova. A página do Conecta não muda.

## Plano de testes
- Unidade: concessão com escopos permitidos por aplicativo; recusa de escopo nunca concedido na definição; escolha do módulo por aplicativo.
- Integração (Testcontainers): dois aplicativos no mesmo tenant (isolamento de `externalId`, idempotência, conexão e inscrição); segredo trocado entre aplicativos; aplicativo suspenso; aplicativo não liberado; fluxo completo do Conecta antes e depois da migration.
- Contrato: `integration-v1` sem diferença.
- Não escrever `Tres_camadas_*`: a varredura do `EndpointAuthorizationTests` cobre; ajustar só o fato "esquema `App` exige o módulo do aplicativo".

## Fora do escopo
- Tela de Integrações com lista (INT-06b).
- Cadastro, credencial e liberação pela plataforma (INT-11).
- Sandbox (INT-12).
- Qualquer rota financeira nova.

## Pontos em aberto
- Nome do módulo `partner_apps` e rótulo "Aplicativos parceiros": decisão do mantenedor, o PO pode rever.
- O aplicativo parceiro pode ter `StartUrl` (login do lado dele antes do consentimento, como o Conecta) ou a conexão vai direto ao consentimento? Proposta: opcional na definição.

## Change Log
- 01/12/2026: criada (Draft), a partir da ADR 0058.
