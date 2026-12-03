# INT-06a-2 — Aplicativos parceiros no motor: catálogo, liberação por empresa, segredo por credencial e isolamento

| Campo | Valor |
|---|---|
| ID | INT-06a-2 |
| Título | O motor passa a aceitar aplicativos parceiros vindos do catálogo: módulo `partner_apps`, liberação por empresa, segredo por credencial, situação do aplicativo, escopos permitidos, contrato `partner-finance-v1` e isolamento entre aplicativos; o Conecta continua igual |
| Tamanho | M |
| Status | Done (em produção no SaaS e na Konebras em 03/12/2026, 15aa4681; revisão de segurança independente aplicada) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §1 a §6, §22 e adendos à ADR 0053 · ADR 0008 · ADR 0046 · [plano](../integracoes/api-financeira/00-plano.md) §4.1, §6 e §7 · [revisão](../revisoes/2026-12-02-revisao-int-06a.md) |
| Dependências | INT-06a-1 |
| Bloqueia | INT-06b, INT-11 e todo o contrato financeiro v1 |
| Repositórios | ERP |
| Ordem | 2 (marco M1) |

## User story
Como **operador da plataforma BemAqui**, quero **que o motor aceite aplicativos parceiros, cada um com a sua credencial, o seu módulo, os seus escopos e o seu contrato, isolados entre si**, para **ligar parceiros ao ERP sem código por parceiro e sem que um aplicativo veja ou afete o outro**.

## Contexto
Depois da INT-06a-1, tudo o que era "do Conecta" vem de `IAppDefinitions`, e o Conecta é a única definição. Esta story acrescenta a segunda fonte (o catálogo) e as regras que só existem quando há mais de um aplicativo.

## Glossário
- **Aplicativo primeira parte:** o Conecta. Definição montada da configuração e do registro da INT-05. Tem prioridade e `client_id` reservado.
- **Aplicativo parceiro:** cadastrado pela plataforma no catálogo (a tela é da INT-11). Nesta story entra por repositório falso nos testes.
- **Credencial:** par `client_id` + segredo, de **teste** ou de **produção** (não confundir com o "ambiente ERP" do registro do Conecta, INT-05).
- **Liberado para a empresa:** linha em `catalog.tenant_partner_apps`.

## Critérios de aceite

### Catálogo e definição
1. **Dado** as tabelas novas do catálogo (`catalog.partner_apps`, `catalog.partner_app_secrets`, `catalog.tenant_partner_apps`), **quando** a migration roda, **então** só o banco de catálogo muda; o esquema já tem todos os campos da ADR 0058 §3 (inclusive logo, contato técnico, situação e vencimento de cada hash), para a INT-11 não mexer de novo.
2. **Dado** o `IAppDefinitions`, **quando** procura um `client_id`, **então** resolve primeiro o Conecta (configuração); um parceiro com `client_id` reservado é ignorado e gera alerta. Parceiros vêm de uma **foto em memória** do catálogo, recarregada por `pg_notify` nas tabelas novas (mesmo `CatalogNotifySql`/`CatalogChangeListener` de hoje) e, na falta do aviso, a cada 30 s.
3. **[Segurança]** **Dado** o catálogo fora do ar, **quando** o Conecta autentica ou renova, **então** funciona normalmente; o parceiro é recusado (falha fechada).
4. **[Segurança]** **Dado** um parceiro, **quando** a definição é carregada, **então**:
   - `StartUrl` é obrigatório e em `https` (o PKCE exige que a conexão comece no aplicativo);
   - `RequiresPairing` vem da definição (padrão: não);
   - `Contracts` = `partner-finance-v1`;
   - escopos de ação reservada (`ModuleCatalog.ReservedActions`), fora do `ModuleCatalog` ou dos módulos proibidos a parceiro (`conecta`, `partner_apps`, `identity`, `settings`, `kiosk`, `shopfloor`, `pos`) **são removidos na carga** e geram alerta; a gravação (INT-11) os recusa.

### Módulo e liberação
5. **Dado** o `ModuleCatalog`, **quando** o seed roda, **então** existe `partner_apps` ("Aplicativos parceiros", área Sistema, `view` e `edit`), fora de todos os perfis, liberável por exceção manual (ADR 0046). O Proprietário o recebe como recebe todo módulo liberado (sem seed patch).
6. **[Segurança]** **Dado** um token de parceiro, **quando** chama `/api/v1/integration/*`, **então** a camada 1 confere `partner_apps`; tenant sem o módulo liberado responde 403 `module_not_released`.
7. **[Segurança]** **Dado** um parceiro não liberado para o tenant, **quando**:
   - alguém tenta "Conectar" pela tela, **então** 403 `app_not_released` (API interna, não muda o `integration-v1`);
   - o aplicativo troca código ou renova no `/oauth/token`, **então** 401 `invalid_client`, **sem criar linha** em `identity.connected_apps`;
   - o aplicativo chama a API com token antigo, **então** 401 `invalid_token` (ADR 0053 §7, sem código novo).
8. **Dado** o parceiro liberado e a primeira conexão pela tela, **quando** a intenção é criada, **então** a linha em `identity.connected_apps` nasce sob demanda (só no "Conectar").
9. **Dado** a liberação por tenant, **quando** muda, **então** vale na requisição seguinte (a liberação entra no `ResolvedTenant`, que já invalida na hora).

### Credencial e situação
10. **[Segurança]** **Dado** um parceiro, **quando** troca o código com `client_secret_basic`, **então** o segredo é conferido em tempo constante contra os hashes **daquele aplicativo e daquela credencial**, respeitando o vencimento de cada hash (sobreposição de 24 h) na hora da conferência. Segredo de outro aplicativo, do Conecta ou de credencial vencida responde 401 `invalid_client`, sem dizer o que falhou.
11. **[Segurança]** **Dado** esta story, **quando** chega uma credencial de **teste**, **então** é recusada em todo tenant (`invalid_client`) até a INT-12 criar o tenant de teste.
12. **[Segurança]** **Dado** um `client_id` desconhecido no `/oauth/token`, **quando** a troca é tentada, **então** a resposta tem o mesmo tempo e o mesmo corpo de um segredo errado (comparação contra hash falso), sem consulta ao banco por requisição; o limite de uso particiona por `client_id` **conhecido** ou "-", com teto por IP.
13. **[Segurança]** **Dado** um aplicativo em Rascunho ou Suspenso, **quando** autoriza, troca código, renova ou chama a API, **então** é recusado (`invalid_client` no OAuth, `invalid_token` na API) **em até 30 s**: a situação e a liberação são conferidas a cada requisição no `ConnectedAppRequirementHandler`, fora do cache do token. As entregas de avisos dele ficam **retidas** (`Held`) enquanto estiver suspenso.

### Escopos e contrato
14. **Dado** o consentimento, **quando** a concessão é calculada, **então** é pedidos ∩ permitidos do aplicativo ∩ permissões de quem autoriza; pedido de escopo fora dos permitidos responde `invalid_scope`.
15. **Dado** uma chamada, **quando** a permissão efetiva é calculada, **então** é concessão ∩ **permitidos atuais** do aplicativo ∩ permissões atuais do autorizador, sem as reservadas. Tirar um escopo do aplicativo vale na chamada seguinte (depois do recarregamento da foto).
16. **[Segurança]** **Dado** um parceiro, **quando** chama rota do contrato `integration-v1` ou rota exclusiva da primeira parte (INT-06a-1 CA 13), **então** 403 `insufficient_scope`. Teste de varredura: todo escopo permitido de parceiro é exigido por alguma rota do `partner-finance-v1` (nesta story o contrato ainda não tem rotas; o teste nasce e passa a valer na INT-07a).
17. **Dado** o catálogo de avisos, **quando** a inscrição de um aplicativo é criada, **então** só entram os tipos da definição dele **e** permitidos pela concessão; `whatsapp_message.requested` nunca vai para parceiro.
18. **Dado** um aviso que pertence a um recurso de um aplicativo (`OwnerAppId` na mensagem), **quando** é publicado, **então** só a inscrição desse aplicativo o recebe. O campo nasce opcional nesta story e é usado pelos avisos `receivable.*` (INT-10).

### Isolamento entre aplicativos
19. **[Segurança]** **Dado** dois aplicativos no mesmo tenant, **quando** usam a mesma `Idempotency-Key`, **então** cada um tem a sua: a chave de aplicativo parceiro é gravada com o prefixo do `client_id` (sem migration); a do Conecta fica igual à de hoje. B nunca recebe 409 por chave de A.
20. **[Segurança]** **Dado** dois aplicativos, **quando** um reenvia com o `externalId` que o outro usou (pedido de venda e pedido de orçamento), **então** cria o seu próprio recurso e nunca recebe o do outro; na leitura por id, o `externalId` de recurso de outro aplicativo sai nulo.
21. **[Segurança]** **Dado** um token de um aplicativo, **quando** usado em `/integration/connection` ou na leitura da inscrição, **então** só vê a conexão e a inscrição dele.
22. **Dado** os tetos diários de busca de cliente (`IntegrationLookupGuard`) e de pedidos de orçamento (`QuoteRequestService`), **quando** dois aplicativos chamam, **então** cada um tem o seu teto, e o teto atual do tenant vira teto global. Um parceiro esgotar o dele não para o Conecta.
23. **Dado** o limite `app-api`, **quando** dois aplicativos chamam, **então** conta por conexão e a métrica leva o `client_id` (regressão; já é assim).

### Produto genérico
24. **Dado** o repositório, **quando** o teste de arquitetura roda, **então** falha se o nome de um parceiro aparecer em `src/` (C#, migrations, seed, `src/Web` e `Ajuda`). A lista guarda **só o SHA-256** dos nomes normalizados (o repositório é público e não pode divulgar parcerias); o teste compara o hash de cada palavra.
25. **Dado** a auditoria, **quando** um parceiro escreve, **então** a origem é "Integração {nome do aplicativo} (autorizada por Fulano)", com o nome da definição.

### Pendências da revisão do código da INT-06a-1 (02/12/2026)
26. **[Segurança, bloqueante]** **Dado** uma linha em `identity.connected_apps` cujo `client_id` não tem definição (parceiro retirado, catálogo fora do ar, definição que falhou ao carregar), **quando** um token dela chega, **então** responde 401 `invalid_token` e **nunca** recebe `IsFirstParty` nem `integration-v1`. O fallback da INT-06a-1 (`AppTokenAuthenticator`, `ConnectedAppJobs`, `AppConnectionLifecycle.DefinitionAsync`) é removido; as suítes legadas passam a registrar as definições `teste-*` num `IAppDefinitions` de teste (muda a montagem, não as asserções). Teste: simular a falha da definição de um parceiro com token válido e provar o 401.
27. **[Segurança]** **Dado** a administração dos avisos por id (`OutboundWebhooksAdmin.DetailAsync`, `ResendAsync`, `PUT /subscriptions/{id}`, `/test`, `/secret/rotate`), **quando** chamada pela página de um aplicativo, **então** só age sobre inscrição e entrega daquele `ClientId`; id de outro aplicativo responde 404.
28. **Dado** um tenant em que nenhum aplicativo definido tem o módulo liberado, **quando** chega um `/oauth/token` ou `/oauth/revoke`, **então** responde 403 `module_not_released` **antes** de autenticar o cliente (não conta falha de autenticação nem cria linha), como antes da INT-06a-1.

## Regras de negócio e técnicas
- **Sem tela.** Parceiros entram por repositório falso nos testes de integração; o cadastro é da INT-11.
- **Migration só no catálogo.** Nenhuma coluna nova em tenant. Dump do catálogo antes do deploy.
- **Ambiente da credencial:** o campo existe; a regra "teste só em tenant de teste" é da INT-12 (até lá, CA 11).

## Plano de testes
- Integração (Testcontainers): dois aplicativos no mesmo tenant (idempotência, `externalId`, conexão, inscrição, tetos); segredo trocado entre aplicativos; credencial vencida e de teste; aplicativo suspenso (API, OAuth e avisos retidos); não liberado (token não cria linha); catálogo fora do ar com o Conecta funcionando; `client_id` desconhecido; escopo proibido removido na carga; parceiro barrado em rota `integration-v1` e em rota de primeira parte.
- Unidade: concessão e permissão efetiva; resolução com prioridade do Conecta.
- Regressão: as suítes do Conecta da INT-06a-1, sem asserção alterada.

## Fora do escopo
Telas (INT-06b), cadastro e geração de segredo (INT-11), sandbox (INT-12), rotas financeiras.

## Change Log
- 01/12/2026: criada como INT-06a (Draft), a partir da ADR 0058.
- 02/12/2026: dividida depois da revisão independente; esta parte ficou com os parceiros. Aplicados os achados C3, C4, A3–A8, M1, M2, M6–M9. Decisões do mantenedor: idempotência por prefixo do aplicativo (sem migration); token de aplicativo não liberado ou suspenso responde `invalid_token` (sem código novo no `integration-v1`); `StartUrl` obrigatório para parceiro; credencial de teste recusada até a INT-12; nomes proibidos guardados como hash.
- 02/12/2026: CA 26 a 28 acrescentados pela revisão independente do código da INT-06a-1 (fallback sem definição, administração dos avisos por id, módulo antes de autenticar no `/oauth/token`).
- 03/12/2026: implementada (branch `feat/int-06a-2-parceiros-motor`). Migration só no catálogo (`PartnerApps`: 3 tabelas e os gatilhos de NOTIFY). Decisões menores, pela opção mais segura:
  - **CA 13:** situação e liberação conferidas no `AppTokenAuthenticator` a cada requisição (fora do cache de 30 s do token), e não no `ConnectedAppRequirementHandler`: mesmo efeito (401 `invalid_token`, sem código novo) e vale também nas checagens dentro dos serviços. A liberação por empresa só se aplica a definição do catálogo (`RequiresTenantRelease`); o Conecta segue só a situação.
  - **CA 13 (avisos):** entrega de aplicativo indisponível (suspenso, rascunho ou sem liberação) fica `Held`; a varredura de 5 min a devolve à fila quando o aplicativo volta e a inscrição está ativa.
  - **CA 15:** a interseção com os escopos permitidos atuais vale para aplicativo fora da primeira parte; a concessão do Conecta não muda.
  - **CA 19:** chave gravada do aplicativo fora da primeira parte = 16 primeiros bytes do SHA-256 de `{client_id}:{chave}` (a coluna é `uuid`); a do Conecta e a de pessoa ficam como vieram.
  - **CA 12:** hash falso aleatório por processo para `client_id` desconhecido; a partição do limite é o `client_id` conhecido ou "-"; novo teto por IP e tenant no `/oauth/token` e `/oauth/revoke` (`Integrations:AppRateLimit:TokenPerIpPerMinute`, 120, vale o maior entre ele e o `TokenPerMinute`).
  - **CA 22:** novo `Integrations:PartnerLookupDailyCap` (500 por aplicativo parceiro); o `LookupDailyCap` (2.000) vira o teto global do tenant e o da primeira parte. O pedido de orçamento já tinha teto por aplicativo (sem mudança).
  - **CA 26:** sem definição, o token responde 401; a manutenção diária pula a conexão; a revogação usa uma definição neutra só para o texto (nome da linha, sem primeira parte, sem contrato). A métrica virou `integration_app_definition_missing` (EventId 6101). As suítes legadas registram `teste-*` e `outro-*` num `IAppDefinitions` de teste (`LegacyTestAppDefinitions`), sem mudar asserção. Em `AppDefinitionTests` (não está entre as suítes do Conecta), o teste do fallback passou a provar o 401 e o do envio de alfa dispara o teste pelo serviço, porque a página do Conecta agora responde 404 na inscrição de outro aplicativo (CA 27).
  - **CA 27:** os métodos por id ganharam o `clientId` (opcional no serviço); as rotas de hoje, da página do Conecta, passam o do Conecta.
  - **Carga (CA 4):** `client_id` no formato `^[a-z0-9][a-z0-9._-]{2,39}$` (o tamanho de `identity.connected_apps.client_id`); retorno fora de `https` sai; sem tipo de aviso válido, a inscrição nasce só com `app.disconnected`. O que a carga corrige vira alerta `partner_app_definition` (uma vez por mudança) e log. Catálogo fora do ar: foto vazia (falha fechada).
  - **CA 16:** o teste de varredura está em `PartnerAppTests` (lê as rotas do host) e passa vazio até a INT-07a.
  - **CA 24:** a lista guarda dois hashes (o nome e o nome com as palavras juntas); a varredura parte também o CamelCase.
  - O módulo `partner_apps` não entrou no menu do front (sem tela até a INT-06b).
- 03/12/2026: correções da revisão de segurança independente do código (cada uma com teste que falharia antes):
  - **M1:** falha ao ler o catálogo mantém a última foto boa por até 2 min (`Integrations:PartnerApps:StaleGrace`) e só depois esvazia; situação, escopos e liberação só mudam com carga bem-sucedida. Entrega de `client_id` fora do Conecta e sem definição fica `Held` (nunca pulada de vez); a varredura a devolve quando a definição volta Homologada. Substitui a nota "Catálogo fora do ar: foto vazia" acima.
  - **M2:** o alerta da carga roda depois de publicar a foto, em try/catch próprio que engole tudo (sai de novo na próxima carga); a recarga nunca lança e quem chama só recebe o cancelamento do próprio token; o `PartnerAppRefresher` não cai e a recarga pelo NOTIFY (sem await) observa a exceção.
  - **M3:** `Held` só para aplicativo suspenso; sem liberação no tenant (ou outra situação fora de Homologado) a entrega é pulada, como módulo desligado, e a liberação de volta não reenvia o passado. Substitui a nota "CA 13 (avisos)" acima.
  - **M4 (parcial):** a varredura de nomes compara também os pares de palavras vizinhas (com espaço e junto, entre palavras e entre as partes do CamelCase). **Pendente com o John:** SHA-256 sem sal é reversível por dicionário (nome de empresa é adivinhável); a alternativa é HMAC com chave em secret do CI ou a lista fora do repositório. O mecanismo de hash não mudou.
  - **B1:** a partição do limite do `/oauth/token` e `/oauth/revoke` é o hash do `client_id` informado, exista ou não (mais o teto por IP e tenant); `client_id` inexistente não tem diferença observável. Substitui a nota "CA 12" acima quanto à partição.
  - **B3:** na carga, escopos do parceiro restritos a `PartnerFinanceV1Scopes` e tipos de aviso aos de escopo desse contrato (ou sem escopo).
  - **B4:** o `PartnerAppRefresher` também invalida o cache do resolvedor de tenant a cada 30 s (liberação em até 30 s mesmo sem NOTIFY).
  - **B5:** recargas agrupadas (no máximo uma rodando e uma pendente); a consulta da foto é projetada e não lê o logo nem o contato técnico.
  - **B6:** a carga confere `WebhookUrl` e cada host da lista com o `OutboundUrlGuard` (sem rede privada); aplicativo inválido é ignorado e entra no alerta.
  - **Testes que faltavam:** CA 13 (retida por suspensão e solta pela varredura), CA 20 (`externalId` de pedido de outro aplicativo sai nulo; o pedido de orçamento com o mesmo `externalId` cria o de cada aplicativo e a resposta não traz o id externo), CA 28 (403 `module_not_released` no `/oauth/token` e no `/oauth/revoke` antes de autenticar, sem contar falha nem criar linha).
  - **Pendências registradas:**
    - B2: `client_id` reaproveitado herda as conexões da linha antiga em `identity.connected_apps`. Regra a cumprir na INT-06b: `partner_apps` nunca é apagado, só muda de situação (ou gravar o id do `partner_app` na conexão).
    - B7: a soma dos tetos dos parceiros pode passar do teto global do tenant; revisar na INT-07a.
    - CA 16: o teste de varredura do `partner-finance-v1` passa vazio até a INT-07a criar as rotas.
    - CA 18: os publicadores ainda não preenchem `OwnerAppId`; entra com os avisos `receivable.*` na INT-10.
