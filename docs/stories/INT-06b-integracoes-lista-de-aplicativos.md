# INT-06b — Integrações: lista de aplicativos e página por aplicativo

| Campo | Valor |
|---|---|
| ID | INT-06b |
| Título | Configurações → Integrações → Aplicativos passa a listar os aplicativos liberados para a empresa; cada aplicativo parceiro tem a sua página com conectar, consentimento com os escopos dele, eventos enviados, autorizar de novo e desconectar; a página do Conecta não muda |
| Tamanho | M |
| Status | Em revisão (implementada em 03/12/2026; Done só depois de produção) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §3 a §6 e §22 · [ADR 0053](../adr/0053-aplicativos-conectados.md) §9 e §10 · [INT-01](INT-01-aplicativos-conectados.md) CA 20 e 21 · [INT-02](INT-02-webhooks-de-saida.md) · [INT-06a-2](INT-06a2-aplicativos-parceiros-motor.md) (pendência B2) · ADR 0044 (layout) · ADR 0046 (módulo oculto) · [plano](../integracoes/api-financeira/00-plano.md) §4.1 e §7 |
| Dependências | INT-06a-2 (Done, em produção 03/12/2026, 15aa4681) |
| Bloqueia | INT-11, INT-13, INT-15 |
| Repositórios | ERP |
| Ordem | 2 (marco M1; depois da INT-06a-2, antes da INT-11) |

## User story
Como **Proprietário**, quero **ver os aplicativos disponíveis para a minha empresa e conectar cada um sabendo o que ele poderá fazer**, para **decidir com segurança quem acessa o meu financeiro e poder desligar a qualquer hora**.

## Contexto (conferido no código em 03/12/2026, main f1d0c9fe)

O que já existe e esta story **reaproveita**:

- **Rota e tela da lista.** `/app/configuracoes/integracoes/aplicativos` já existe (`ConnectedAppsPage.tsx`, "Aplicativos conectados"): uma tabela só com os aplicativos **que têm conexão**, e todo nome leva à página do Conecta. A ajuda `Ajuda/configuracoes-integracoes-aplicativos.md` também existe. Esta story **transforma** essa tela na lista de aplicativos; não cria outra.
- **Rota da página do parceiro.** `PartnerAppRules.SettingsPathOf(clientId)` já aponta as notificações do parceiro para `/app/configuracoes/integracoes/aplicativos/{clientId}`. A rota ainda **não existe** no front (a notificação hoje leva a lugar nenhum).
- **API.** `GET /api/v1/connected-apps` (`ListConnectedApps`, `settings.view`) devolve `ConnectedAppListItem(ClientId, Name, Connection)` só de quem tem conexão. `GET /connected-apps/conecta` (`GetConectaConnection`) é a página do Conecta. `POST /oauth/connect` (`StartConectaConnection`) já aceita `clientId`. `POST /connected-apps/{id}/revoke` desconecta por id da conexão. Todas no grupo com `RequiresAppModuleMetadata` (403 `module_not_released` quando nenhum módulo de aplicativo está liberado).
- **Permissão de hoje.** Conectar, conferir, autorizar e desconectar exigem **`settings.edit`**, que é ação reservada: na prática, só o Proprietário. O módulo `partner_apps` (`view`, `edit`) existe no `ModuleCatalog`, fora de todos os perfis, mas **nenhuma rota de pessoa o usa ainda**.
- **Definição.** `IAppDefinitions.All` traz o Conecta e os parceiros da foto do catálogo, **em qualquer situação** (`AppStatus`: `Homologated`, `Suspended`, `Draft`, `Testing`, `Certifying`). `PartnerAppRules.IsAvailable(app, tenant)` = Homologado **e** liberado (`ResolvedTenant.IsPartnerAppReleased`). A linha do parceiro em `identity.connected_apps` só nasce no "Conectar" (`OAuthAuthorizeService.FindAppAsync` não cria).
- **Avisos enviados.** `OutboundWebhooksAdmin` já filtra por `clientId` (`SummaryAsync`, `ListAsync`, `DetailAsync`, `ResendAsync`), mas as rotas `/outbound-webhooks/*` passam sempre o do Conecta e exigem o módulo `conecta`.
- **Consentimento.** `OAuthAuthorizePage.tsx` usa `inspection.appName` no título e no primeiro parágrafo; o resto está escrito "Conecta" à mão ("O que o Conecta poderá fazer", "Voltando ao Conecta…", link "Ir para Integrações → Conecta").

O que a versão Draft supunha e **não existe** (ajustado nesta revisão):

| Suposição do Draft | Realidade | Ajuste |
|---|---|---|
| Rota nova `GET /api/v1/settings/integrations/apps` | Já existe `GET /connected-apps`, no grupo certo | Evoluir a rota existente (aditivo) |
| "Configurações → Integrações" abre a lista | `/app/configuracoes/integracoes` redireciona para "Eventos recebidos"; as páginas são pílulas do `IntegrationsNav` | A lista é a pílula **Aplicativos**; o destino padrão não muda |
| Conectar exige `partner_apps.edit` | O código exige `settings.edit` | Parceiro exige **os dois** (CA 8) |
| Logo e descrição vêm da definição | A foto do catálogo não lê descrição nem logo (`CatalogPartnerAppStore.AppRow`) | Descrição e "tem logo" entram na foto; a imagem é lida sob demanda (CA 5) |
| Chip "Em teste" em tenant de teste | Não existe tenant de teste até a INT-12; credencial de teste é recusada | Fora daqui; só Homologado e Suspenso aparecem (CA 3) |
| Motivo da suspensão do aplicativo na tela | `partner_apps.status_reason` é texto livre da plataforma | Nunca vai ao tenant; a tela usa texto fixo (CA 14) |
| Escopos já têm texto | `finance.create`, `finance.edit`, `subscriptions.view` e `subscriptions.edit` caem no texto genérico | Textos próprios (CA 11) |
| `Ajuda/configuracoes-integracoes.md` | Não existe; a da lista é `configuracoes-integracoes-aplicativos.md` | Nomes corrigidos na seção Ajuda |
| "A volta é para a página do aplicativo" | Depois do consentimento o ERP devolve ao `redirect_uri` **do aplicativo**; quem volta ao ERP é o aplicativo | Convenção `?conectado=1` e tela que não depende dela (CA 12) |

## Critérios de aceite

### Lista (pílula "Aplicativos")
1. **Dado** o `IntegrationsNav`, **quando** o módulo `conecta` **ou** o `partner_apps` está liberado e não oculto, **então** aparece a pílula **Aplicativos** (antes "Aplicativos conectados", só com o `conecta`), na mesma rota `/app/configuracoes/integracoes/aplicativos`. As pílulas **Conecta** e **WhatsApp** continuam só com o `conecta`. A aba "Integrações" de Configurações (`modules.ts`, `requiresAny`) passa a aceitar também `partner_apps.view`.
2. **Dado** a lista, **quando** abre, **então** mostra **um cartão por aplicativo que a pessoa pode ver**, o Conecta primeiro e os parceiros em ordem de nome:
   - o **Conecta**, se o módulo `conecta` está liberado e a pessoa tem `conecta.view` ou `settings.view` (regra de hoje do `GetConectaConnection`);
   - cada **parceiro**, se o módulo `partner_apps` está liberado, a pessoa tem `partner_apps.view`, o aplicativo está liberado para o tenant e a situação dele é Homologado, **ou** Suspenso com conexão não revogada neste tenant.
   Cada cartão tem logo (ou as iniciais do nome sobre fundo de token, quando não há logo), nome, descrição curta (até 2 linhas), chip de situação, a linha de apoio do chip e, quando houver, "Último uso em dd/mm/aaaa hh:mm". O cartão inteiro é o link: o do Conecta leva a `/app/configuracoes/integracoes/conecta`; o do parceiro, à página dele.
3. **[Segurança]** **Dado** um parceiro em Rascunho, Em teste ou Em homologação, não liberado para o tenant, ou Suspenso sem conexão viva aqui, **quando** a lista responde, **então** ele **não vem na resposta** (o filtro é do servidor, não da tela). O chip "Em teste" fica para a INT-12.
4. **Dado** os chips da lista (função única `appCardState`, usada também na página do parceiro), **então**:

   | Situação | Chip (tom) | Linha de apoio |
   |---|---|---|
   | Sem conexão, ou a última foi desconectada por pessoa ou pelo aplicativo | **Não conectado** (neutro) | "Pronto para conectar." |
   | Conexão ativa | **Conectado** (ok) | "Conectado em dd/mm/aaaa por Fulano" |
   | Conexão ativa e o aplicativo pode ganhar acesso | **Conectado** (ok) | "Há acessos novos para autorizar." |
   | Conexão suspensa (`GrantorInactive` ou `ReconsentDue`) | **Precisa autorizar de novo** (alerta) | "Quem autorizou perdeu o acesso." ou "A autorização venceu em dd/mm/aaaa." |
   | Última conexão revogada por `CredentialReuse` | **Desconectado por segurança** (crítico) | "O aplicativo usou uma credencial antiga." |
   | Aplicativo Suspenso na plataforma | **Suspenso pelo BemAqui** (crítico) | "O BemAqui pausou este aplicativo. Ele não lê nem envia dados." |

   Alerta e crítico levam a faixa lateral do cartão (âmbar e vermelha), por token.
5. **[Segurança]** **Dado** o logo, **quando** o cartão ou a página o pede, **então** vem de `GET /api/v1/connected-apps/partners/{clientId}/logo`, com as mesmas guardas da página (CA 7), **só** `image/png` ou `image/jpeg` (outro tipo, inclusive SVG, responde 404 e a tela usa as iniciais), com `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; sandbox`, `Cache-Control: private, max-age=300` e `ETag`. A tela carrega pelo `apiBlobUrl` (imagem autenticada); **nunca** há URL externa em `src`. A foto do catálogo ganha só `Description` e `HasLogo`; os bytes são lidos sob demanda, com cache em memória de 5 min, e nunca entram na carga de 30 s.
6. **Dado** os estados da lista, **então**:
   - **carregando:** três cartões esqueleto;
   - **vazio:** "Nenhum aplicativo disponível para a sua empresa." e a descrição "Os aplicativos são liberados pelo BemAqui. Fale com o suporte para liberar um." (sem botão: não há ação que o tenant possa tomar);
   - **erro:** "Não foi possível carregar os aplicativos." com **Tentar de novo**;
   - **nenhum módulo de aplicativo liberado** (403 `module_not_released`): a tela padrão `ModuleNotReleased` de hoje.

### Página do aplicativo parceiro (`/app/configuracoes/integracoes/aplicativos/$clientId`)
7. **[Segurança, IDOR]** **Dado** a rota `GET /api/v1/connected-apps/partners/{clientId}` (`RequireModule(partner_apps)`, `partner_apps.view`), **quando** o `clientId`:
   - não tem definição, é o do Conecta, está fora do formato, não está liberado para **este** tenant, ou está em situação que a lista esconde (CA 3), **então** a resposta é **404 `not_found`, com o mesmo corpo em todos os casos**, e a tela mostra "Aplicativo não encontrado." com o link **Ver aplicativos**;
   - é válido, **então** devolve o `PartnerAppPage` (seção "Contrato da API").
   A mesma guarda (`PartnerAppAccess`, um lugar só) vale para o logo, o desconectar e as rotas de eventos enviados. O `clientId` da URL nunca é usado em consulta antes de passar por ela.
8. **[Segurança]** **Dado** "Conectar", "Autorizar de novo" ou "Desconectar" de um parceiro, **quando** a pessoa não tem **`settings.edit` e `partner_apps.edit`** (os dois), **então** a API responde 403 `forbidden`. No `POST /oauth/connect`, `/oauth/authorize/inspect`, `/consent` e `/deny`, a conferência de `partner_apps.edit` é do serviço, quando a definição do pedido exige o módulo `partner_apps` (a rota é a mesma do Conecta, que continua só com `settings.edit`). Na tela, quem tem `partner_apps.view` e não pode conectar vê os botões **desabilitados**, com o texto visível "Só o Proprietário pode conectar ou desconectar um aplicativo."
9. **Dado** um aplicativo não conectado, **quando** abro a página, **então** vejo, na aba **Visão geral**:
   - cabeçalho com logo, nome, descrição e o chip (CA 4);
   - **"O que o {aplicativo} pode pedir"**: os escopos permitidos dele em português, e, separado, **"Não será concedido, porque a empresa não tem o módulo ou você não tem esse acesso"** (calculado no servidor com as permissões de quem vê: `ConnectedAppScopes.Compute`), com a nota "Você confirma a lista final na hora de autorizar.";
   - o botão **Conectar** (primário). Aplicativo sem credencial de produção ou sem retorno (`IsConfigured` falso): botão desabilitado e "Este aplicativo ainda não está pronto para conectar. Fale com o suporte do BemAqui."
10. **[Segurança]** **Dado** "Conectar", **quando** confirmo o diálogo ("Conectar ao {aplicativo}" · "Você vai entrar no {aplicativo} e voltar aqui para autorizar com o código do autenticador." · verbo **Conectar**, confirmação **"Abrindo o {aplicativo}"**), **então** o fluxo é o da INT-01 sem desvio: intenção de 10 min e uso único (`startConectaConnection({ clientId })`), ida à `StartUrl`, consentimento com **2FA de novo**. Se a definição tem `RequiresPairing`, o diálogo pede o "Código de pareamento" como o do Conecta; senão, não há campo.
11. **Dado** a tela de consentimento (`/oauth/authorize`), **quando** o aplicativo é um parceiro, **então** todo texto usa o nome dele: "Autorizar o {aplicativo}", "O que o {aplicativo} poderá fazer", "O {aplicativo} não vai receber, porque você não tem esse acesso", "Você pode desconectar quando quiser, em Configurações → Integrações → {aplicativo}.", "Conectado. Voltando ao {aplicativo}…", "Voltando ao {aplicativo}…" e, no erro, o link "Ir para Integrações → {aplicativo}" leva à página dele (`settingsPath` da conferência). Sem definição conhecida (cliente desconhecido): "Autorizar aplicativo" e o link "Ir para Integrações → Aplicativos". **Para o Conecta, todos os textos e destinos ficam idênticos aos de hoje.** Os escopos `finance.create`, `finance.edit`, `subscriptions.view` e `subscriptions.edit` ganham texto próprio no `ConnectedAppScopes.Texts`:

    | Escopo | Texto |
    |---|---|
    | `finance.create` | Lançar títulos a receber, liquidações e fechamentos |
    | `finance.edit` | Cancelar títulos lançados pelo aplicativo |
    | `subscriptions.view` | Ver assinaturas |
    | `subscriptions.edit` | Informar a quantidade do mês das assinaturas |

    Um teste de unidade falha se algum escopo de `PartnerAppRules.PartnerFinanceV1Scopes` cair no texto genérico ("{ação} em {módulo}").
12. **Dado** a volta do aplicativo com `?conectado=1` na página dele (convenção igual à do Conecta; entra no guia do integrador, INT-16), **quando** a conexão já está ativa, **então** a página mostra a faixa "Conectado ao {aplicativo}. Ele já pode enviar e ler o que você autorizou." com o próximo passo **Ver eventos enviados**; **quando** ainda não está (o aplicativo ainda não trocou o código), **então** mostra "Finalizando a conexão…" e consulta de novo a cada 2 s, até 5 vezes; passou disso, "A conexão ainda não foi concluída pelo {aplicativo}. Atualize em instantes ou conecte de novo." Sem o parâmetro, a página só mostra a situação real.
13. **Dado** um aplicativo conectado, **quando** abro a página, **então** vejo: "Conectado em dd/mm/aaaa por Fulano", "Autorização vale até dd/mm/aaaa" (`ReconsentDueAt`), "Último uso em …" (quando houver), **"O que o {aplicativo} pode fazer"** (escopos concedidos), a aba **Eventos enviados** e o botão **Desconectar** (secundário, destrutivo). Há uma seção recolhida "Para desenvolvedores" só com o id da conexão, os códigos dos escopos e a data da nova autorização (sem lista de rotas: o contrato `partner-finance-v1` ainda não tem rotas; entra com a INT-16).
14. **Dado** a conexão ou o aplicativo fora do normal, **quando** abro a página, **então** o cartão de situação diz o que houve e traz **uma** ação que resolve:

    | Caso | Texto | Ação |
    |---|---|---|
    | Suspensa, quem autorizou perdeu o acesso | "{Fulano}, que autorizou, perdeu o acesso ao ERP. O {aplicativo} está parado até um Proprietário autorizar de novo. Nada foi apagado." | **Autorizar de novo** |
    | Suspensa, autorização vencida | "A autorização venceu em dd/mm/aaaa. O {aplicativo} está parado até um Proprietário autorizar de novo." | **Autorizar de novo** |
    | Desconectado por segurança | "O {aplicativo} usou uma credencial antiga e foi desconectado. Conecte de novo." | **Conectar de novo** |
    | Aplicativo suspenso pelo BemAqui | "O BemAqui pausou este aplicativo. Ele não lê nem envia dados, e os avisos ficam guardados até a volta. Fale com o suporte do BemAqui." | Só **Desconectar** (conectar e autorizar ficam desabilitados) |

    O motivo escrito pela plataforma (`status_reason`) **nunca** vai ao tenant.
15. **Dado** o aplicativo pode ganhar escopo ou tipo de aviso que a conexão não tem (`AppConnectionView.CanGain`, regra da INT-04), **quando** abro a página, **então** vejo o cartão informativo "O {aplicativo} pode ganhar: A · B", o texto "Autorize de novo uma vez: a conexão nova já nasce com tudo isso." e **Autorizar de novo**, com `<Dica>`.
16. **[Segurança]** **Dado** "Desconectar" (`POST /api/v1/connected-apps/partners/{clientId}/disconnect`), **quando** confirmo ("Desconectar o {aplicativo}?" · "O {aplicativo} para de enviar e de ler dados agora. O que já entrou no ERP continua." · verbo **Desconectar**, confirmação **"Desconectado"**), **então** a conexão não revogada daquele aplicativo é revogada com os tokens na mesma gravação, o aviso `app.disconnected` sai, a auditoria grava quem e quando, os Proprietários são notificados e a página passa a "Não conectado" com **Conectar de novo**. Sem conexão viva: 409 `app_connection_revoked`. Vale também com o aplicativo Suspenso (desconectar reduz acesso). Não pede 2FA de novo (regra da INT-01 CA 21). A rota antiga por id (`/connected-apps/{id}/revoke`) passa a responder **404** para conexão que não é do Conecta.

### Eventos enviados do aplicativo
17. **[Segurança]** **Dado** a aba **Eventos enviados** (`?aba=eventos-enviados`), **quando** abre, **então** mostra o resumo de saúde e o registro de entregas **só daquele aplicativo**, pelas rotas novas no grupo `/api/v1/connected-apps/partners/{clientId}/webhooks` (`RequireModule(partner_apps)`): `GET /summary`, `GET /deliveries`, `GET /deliveries/{id}` com `partner_apps.view`; `POST /deliveries/{id}/resend` com `partner_apps.edit`. Todas passam pela guarda do CA 7 e chamam o `OutboundWebhooksAdmin` com o `clientId` da guarda; **id de entrega de outro aplicativo (inclusive do Conecta) responde 404**. No resumo do parceiro, o endereço dos avisos sai reduzido ao host. Os componentes de hoje (`SentEventsTab`, painel do aviso, "Reenviar") são reaproveitados com o aplicativo como parâmetro; os textos trocam "Conecta" pelo nome.
18. **Dado** os estados da aba, **então**: sem conexão, "Conecte o {aplicativo} para ver os avisos enviados a ele." com **Conectar** (para quem pode); conectado e sem entregas, "Nenhum aviso enviado ainda. Eles aparecem aqui quando o ERP avisar o {aplicativo}."; aplicativo sem endereço de avisos, "Este aplicativo não recebe avisos do ERP."; carregando e erro no padrão. Com entrega parada, a aba abre no filtro "Parados" e o resumo oferece **Reenviar os parados** (comportamento de hoje).

### Regra B2: `client_id` nunca é reaproveitado
19. **[Segurança]** **Dado** o catálogo, **quando** a migration desta story roda (só no catálogo, sem coluna nova), **então** `catalog.partner_apps` ganha dois gatilhos:
    - `client_id` é **imutável**: `UPDATE` que o muda falha;
    - `DELETE` só passa para aplicativo em **Rascunho que nunca saiu de Rascunho** (`status = 'Draft'` e `status_changed_at IS NULL`); qualquer outro falha com a mensagem "Aplicativo parceiro não é apagado: mude a situação para Suspenso."
    Um aplicativo que já pôde conectar nunca libera o `client_id`, então uma conexão antiga de `identity.connected_apps` nunca passa a outro aplicativo. Teste de integração: apagar um Homologado falha; trocar o `client_id` falha; apagar um Rascunho nunca promovido passa. O teste `Carga_tira_escopo_…` da INT-06a-2 troca a limpeza do impostor (hoje `Remove`) por um impostor em Rascunho nunca promovido, **sem mudar asserção**.

### Regressão e padrão
20. **Dado** a página do Conecta e o consentimento do Conecta, **quando** abro, **então** rota, pareamento, textos e comportamento são os de hoje: `conecta.test.tsx` e `outbound.test.tsx` passam **sem asserção alterada** (os dados de exemplo podem ganhar campos novos).
21. **Dado** o módulo `partner_apps` não liberado, **quando** abro a rota de um aplicativo parceiro, **então** vejo a tela padrão `ModuleNotReleased` com "Aplicativos parceiros", a mensagem "Funcionalidade não liberada nessa versão do sistema." e a linha "Liga o ERP a aplicativos parceiros homologados pelo BemAqui."
22. **Dado** a busca, o menu e a ajuda, **quando** `partner_apps` está fora de todos os perfis do tenant e sem exceção, **então** nada dele aparece (módulo oculto, ADR 0046). O módulo entra em `navigation/modules.ts` com `menu: false` e `href` da lista, como o `conecta`.
23. **Dado** as rotas novas, **então** entram no `openapi.json` interno, o cliente Orval é regerado e nenhuma chamada `fetch` é escrita à mão (o logo usa o `apiBlobUrl` existente).

## Contrato da API (interno, aditivo)

| Rota | Módulo | Permissão | Resposta |
|---|---|---|---|
| `GET /connected-apps` (existente, muda) | qualquer módulo de aplicativo (`RequiresAppModuleMetadata`) | `settings.view` **ou** `conecta.view` **ou** `partner_apps.view`; cada item filtrado pela regra do CA 2 | `ConnectedAppListItem[]` |
| `GET /connected-apps/partners/{clientId}` | `partner_apps` | `partner_apps.view` | `PartnerAppPage` |
| `GET /connected-apps/partners/{clientId}/logo` | `partner_apps` | `partner_apps.view` | imagem (CA 5) |
| `POST /connected-apps/partners/{clientId}/disconnect` | `partner_apps` | `settings.edit` **e** `partner_apps.edit` | 204 |
| `GET …/partners/{clientId}/webhooks/summary` · `/deliveries` · `/deliveries/{id}` | `partner_apps` | `partner_apps.view` | os tipos de hoje do `OutboundWebhooksAdmin` |
| `POST …/partners/{clientId}/webhooks/deliveries/{id}/resend` | `partner_apps` | `partner_apps.edit` | 204 |

- `ConnectedAppListItem` ganha, de forma aditiva: `Kind` (`first_party` ou `partner`), `Description`, `HasLogo`, `AppStatus` (`Homologated` ou `Suspended`), `Path` (o `SettingsPath` da definição). A lista passa a trazer também quem **não** tem conexão (`Connection` nulo).
- `PartnerAppPage`: `ClientId`, `Name`, `Description`, `HasLogo`, `AppStatus`, `Configured`, `RequiresPairing`, `AllowedScopes` e `NotHeld` (`AppScopeView[]`), `Connection` (`AppConnectionView?`, com `CanGain`).
- `AuthorizeInspection` ganha `SettingsPath` (nulo quando não há definição) e passa a levar `AppName` também nos resultados `redirect` e `error` em que a definição é conhecida.
- `AppDefinition` ganha `Description` e `HasLogo` (vazio e falso para o Conecta); `PartnerAppRecord` e `CatalogPartnerAppStore.AppRow` ganham os dois (`a.Logo != null`, sem ler os bytes).
- Os textos que hoje citam "Conecta" fixo no servidor passam a usar o nome da definição, com resultado idêntico para o Conecta: `AppConnectService.Texts` ("O {nome} usou uma credencial antiga…") e `OAuthAuthorizeService.IntentUsedMessage` ("…Comece de novo em Integrações → {nome}.").

## Regras de negócio e técnicas
- **A tela vive em Configurações:** as rotas do front continuam com `gated(settings, …)`, como as demais páginas de Integrações. Quem vê um parceiro precisa do módulo `settings` no grupo **e** de `partner_apps.view`.
- **A linha do parceiro não nasce ao listar nem ao abrir a página** (INT-06a-2 CA 8): só `FindAppAsync`.
- **Nunca aparece na tela nem na resposta:** hash ou segredo do aplicativo, segredo dos avisos, `RedirectUris`, `StartUrl`, caminho do endereço de avisos, contato técnico do parceiro, `status_reason` da plataforma, valor da intenção, e qualquer dado de outro tenant ou de outro aplicativo.
- **Nome de parceiro não entra em `src/` nem em `Ajuda/`** (teste `PartnerNameRulesTests`): ajuda, testes e dados de exemplo usam "o aplicativo" ou um nome neutro ("Aplicativo Exemplo").
- **Sem cor literal;** chips e faixas pelos tokens de estado. Datas em `America/Sao_Paulo`, números com `tabular-nums`.
- **Auditoria:** consentimento concedido e recusado, conexão criada e desconexão já são auditados pelo motor; o desconectar por `clientId` usa o mesmo `AppConnectionLifecycle`. Nada novo a ligar, só conferir no teste do CA 16.
- **Migration só no catálogo** (CA 19), não destrutiva. Dump do catálogo antes do deploy. Nenhuma migration de tenant.
- **Registro da decisão:** ao implementar, adendo curto na ADR 0058 (§3: `client_id` imutável e aplicativo nunca apagado; §4: parceiro exige `settings.edit` e `partner_apps.edit`), depois do OK do PO às decisões abaixo.

## Telas e estados

**Lista (Aplicativos).** `PageHeading` "Aplicativos" · "Os aplicativos que podem usar o ERP em nome da empresa. Você decide quem conecta e pode desconectar quando quiser." Grade de cartões (1 coluna no celular, 2 no tablet, 3 no desktop). Estados no CA 6.

**Página do aplicativo.** Trilha "Configurações › Integrações › Aplicativos › {aplicativo}". Cabeçalho com logo, nome, descrição e chip. `UrlTabs` com **Visão geral** (`visao-geral`, padrão) e **Eventos enviados** (`eventos-enviados`). As abas "Mapa de contas" (INT-13) e "Saúde" (INT-15) entram depois. Estados: carregando (esqueleto do cabeçalho e de dois cartões), erro ("Não foi possível carregar o aplicativo." com **Tentar de novo**), não encontrado (CA 7), módulo não liberado (CA 21). Não há "vazio" na Visão geral: sem conexão, a tela é o convite a conectar (CA 9).

**Consentimento.** A tela `/oauth/authorize` existente (`AuthLayout`, sem menu nem botão de ajuda), com o nome do aplicativo (CA 11). Sem logo nesta story (a tela é anterior à sessão do shell e a rota do logo exige a guarda do CA 7; avaliar na INT-16).

**Botões e confirmações (texto exato).**

| Ação | Botão | Título do diálogo | Confirmação |
|---|---|---|---|
| Conectar | **Conectar** | Conectar ao {aplicativo} | Abrindo o {aplicativo} |
| Conectar depois de desconectado | **Conectar de novo** | Conectar ao {aplicativo} | Abrindo o {aplicativo} |
| Autorizar de novo | **Autorizar de novo** | (sem diálogo: leva ao aplicativo) | no consentimento: "Conectado. Voltando ao {aplicativo}…" |
| Desconectar | **Desconectar** | Desconectar o {aplicativo}? | Desconectado |
| Reenviar aviso | **Reenviar** | Reenviar o aviso "{tipo}"? | Reenviado |

**Propositivo.**
- A lista ordena e sinaliza o que pede ação: cartão com alerta ou crítico vem com faixa lateral e a linha de apoio diz o que fazer.
- A página mostra **antes** de conectar o que será e o que não será concedido para quem está vendo (CA 9), em vez de só no consentimento.
- Toda situação fora do normal traz uma ação só, a que resolve (CA 14).
- Concluído o conectar, a tela oferece o próximo passo (CA 12). Quando a INT-13 entrar, o próximo passo passa a ser "Configurar o mapa de contas".
- A notificação do aplicativo (vencimento, suspensão, credencial antiga) já leva direto à página dele, que passa a existir.
- O sistema sugere e a pessoa decide: conectar sempre passa pelo consentimento com 2FA; desconectar sempre pede confirmação.

## Ajuda
- `Ajuda/configuracoes-integracoes-aplicativos.md` (existe; reescrever): título "Aplicativos", a lista em cartões, o que cada chip quer dizer, quem vê o quê, por que um aplicativo não aparece. `modulo: settings` (a lista serve o `conecta` e o `partner_apps`; conferir no leitor da ajuda que isso não a expõe a quem não tem nenhum dos dois, senão manter `conecta` e duplicar a entrada para `partner_apps`). Tirar a frase "Por enquanto, o Conecta é o único aplicativo".
- `Ajuda/configuracoes-integracoes-aplicativo.md` (nova): `rota: /app/configuracoes/integracoes/aplicativos/$clientId`, `aba:` vazia, `padrao: true`, `modulo: partner_apps`. Conectar, o que o aplicativo pode pedir e fazer, autorizar de novo, desconectar, situações e o que fazer em cada uma.
- `Ajuda/configuracoes-integracoes-aplicativo-eventos.md` (nova): mesma rota, `aba: eventos-enviados`, `padrao: false`, `modulo: partner_apps`. O registro de avisos, as situações da entrega e "Reenviar".
- `<Dica>` em: "O que o {aplicativo} pode pedir" ("O aplicativo só faz o que você também pode fazer no ERP. Se a sua permissão mudar, o que ele pode fazer muda junto, na hora."), "Autorizar de novo" ("Cria uma conexão nova com os acessos de hoje. O que o aplicativo já lançou continua com ele."), chip "Precisa autorizar de novo" e chip "Suspenso pelo BemAqui".
- A ajuda do Conecta e a de "Avisos enviados ao Conecta" não mudam. O teste de cobertura da ajuda passa com a rota nova.

## Benchmark (piso de mercado)
Sem pesquisa nova: é o que se conhece das plataformas (não conferido nas telas atuais).

| Referência | Como mostra aplicativos | Piso que isso define |
|---|---|---|
| **Conta Azul** | Consentimento OAuth com a lista de permissões; em Configurações, os aplicativos autorizados, com revogar | Ver o que foi autorizado e revogar sozinho |
| **Bling** | Central de extensões em cartões (logo, nome, descrição); ao instalar, mostra os escopos; "minhas instalações" com desinstalar | Catálogo em cartões, escopos antes de aceitar, lista do que está instalado |
| **Omie** | Lista de aplicativos com chave e segredo por aplicativo; sem consentimento por escopo | Um registro por aplicativo, que pode ser desligado |
| **QuickBooks Online** | "Meus aplicativos" com situação e **Desconectar** | Situação visível e desconexão num clique com confirmação |

**Cumprimos o piso:** cartões com logo, nome, descrição e situação; escopos em português antes de conectar e no consentimento; desconectar sem falar com o suporte; quem conectou e quando; último uso.
**Acima:** 2FA no consentimento; o que não será concedido já explicado antes; "pode ganhar" com reautorização; registro de avisos por aplicativo com reenvio; suspensão explicada com a ação.
**Abaixo, de propósito:** loja com busca, categorias e avaliações; instalar aplicativo sem a plataforma liberar (API-01).

## O que muda (arquivos)

**BuildingBlocks**
- `Integration/AppDefinitions.cs`: `AppDefinition.Description`, `HasLogo`.
- `Integration/PartnerApps.cs`: `PartnerAppRecord` e `PartnerAppRules.Load` com os dois campos; contrato novo `IPartnerAppLogos` (lê o logo por `clientId`, sob demanda).
- `Modules/ConnectedAppScopes.cs`: quatro textos (CA 11).
- `Webhooks/OutboundWebhooksAdmin.cs` (`OutboundWebhookEndpoints`): grupo novo por aplicativo parceiro (CA 17); resumo com o endereço reduzido ao host para parceiro.

**Identity**
- `Application/ConnectedApps/AppConnectService.cs`: `ListAsync` com todos os visíveis e o filtro por permissão; `PartnerPageAsync`; `DisconnectPartnerAsync`; `Texts` com o nome da definição; `RevokeAsync` por id só para o Conecta.
- `Application/ConnectedApps/PartnerAppAccess.cs` (novo): a guarda única do CA 7.
- `Application/ConnectedApps/ConnectedAppModels.cs`: `ConnectedAppListItem` (campos novos), `PartnerAppPage`, `AuthorizeInspection.SettingsPath`.
- `Application/ConnectedApps/OAuthAuthorizeService.cs`: `partner_apps.edit` para parceiro em `StartAsync`, `InspectAsync`, `ConsentAsync` e `DenyAsync`; `AppName` e `SettingsPath` nos resultados; `IntentUsedMessage` pelo nome.
- `Endpoints/ConnectedAppEndpointsMap.cs`: permissão da lista, rotas do parceiro (página, logo, desconectar).

**Platform**
- `Application/PartnerApps/PartnerAppStore.cs`: `AppRow` com `Description` e `HasLogo`.
- `Infrastructure/PartnerApps/`: implementação do `IPartnerAppLogos` (consulta projetada + cache de 5 min).
- `Infrastructure/Catalog/CatalogNotifySql.cs` e migration nova do catálogo: os dois gatilhos do CA 19.

**Web (`src/Web/src`)**
- `router.tsx`: rota `configuracoes/integracoes/aplicativos/$clientId` (`gated('settings', PartnerAppPage)`, `validateSearch` de `aba` e `conectado`).
- `navigation/modules.ts`: entrada `partner_apps` (`menu: false`); `requiresAny` da aba Integrações.
- `pages/settings/integrations/ConnectedAppsPage.tsx`: vira a lista em cartões.
- `pages/settings/integrations/PartnerAppPage.tsx`, `partner-app.ts` (`appCardState`, textos, `PARTNER_APPS_MODULE`), `AppLogo.tsx` (novos).
- `pages/settings/integrations/OutboundWebhooks.tsx` e `outbound.ts`: o aplicativo como parâmetro (sem ele, o Conecta de hoje).
- `pages/settings/integrations/IntegrationsNav.tsx`: pílula "Aplicativos" (CA 1).
- `auth/OAuthAuthorizePage.tsx`: textos pelo nome e link pelo `settingsPath` (CA 11).
- `openapi.json` e `api/generated` regerados.

**Ajuda:** os três arquivos da seção Ajuda.

**Docs:** adendo na ADR 0058; Change Log desta story; backlog.

**Não muda:** `ConectaPage.tsx`, `conecta.ts` (só ganha uso de fora), `WhatsAppPage.tsx`, o contrato `integration-v1`, qualquer tabela de tenant.

## Plano de testes
Sem repetir teste de padrão: as três camadas por rota, as rotas anônimas, a cobertura da ajuda e a arquitetura já são varridas (`EndpointAuthorizationTests`, cobertura da ajuda, `Architecture.Tests`, `PartnerNameRulesTests`).

**Integração (Testcontainers; rodar `--filter-class "*PartnerApp*"` e `"*ConnectedApp*"`):**
- Lista por permissão e por liberação (CA 2 e 3): só `conecta.view` vê só o Conecta; só `partner_apps.view` vê só os parceiros; Rascunho, não liberado e Suspenso sem conexão não vêm; Suspenso com conexão vem com `AppStatus = Suspended`; listar não cria linha em `identity.connected_apps`.
- IDOR (CA 7 e 17): `clientId` inexistente, do Conecta, de parceiro não liberado e de parceiro em Rascunho respondem 404 com corpo igual na página, no logo, no desconectar e nas entregas; entrega do aplicativo A pedida pela página de B responde 404.
- Quem conecta (CA 8): com `settings.edit` e sem `partner_apps.edit`, `oauth/connect` de parceiro responde 403; o do Conecta continua 200.
- Desconectar (CA 16): revoga, publica `app.disconnected`, audita e notifica; segunda chamada 409; funciona com o aplicativo Suspenso; a rota por id responde 404 para conexão de parceiro.
- Logo (CA 5): PNG sai com os cabeçalhos; SVG e aplicativo sem logo respondem 404; a consulta da foto continua sem ler os bytes (o teste de SQL de hoje).
- Gatilhos (CA 19): os três casos.
- Resposta sem segredo: a página e a lista não trazem `RedirectUris`, `StartUrl`, hash nem contato técnico (asserção sobre o JSON).

**Unidade:**
- Todo escopo de `PartnerFinanceV1Scopes` tem texto próprio (CA 11).
- `AppConnectService.Texts` com nome de parceiro e com o Conecta (o do Conecta idêntico ao de hoje).

**Vitest:**
- `appCardState`: as seis linhas da tabela do CA 4.
- Lista: carregando, vazio, erro, cartão do Conecta com link para a página dele, cartão de parceiro com link para a dele.
- Página: não conectado (escopos e "não será concedido"), conectado, suspensa, suspenso pelo BemAqui, "pode ganhar", botão desabilitado com o motivo, não encontrado, módulo não liberado, volta com `?conectado=1` (ativa e ainda não ativa).
- Consentimento com aplicativo parceiro: textos pelo nome e link do erro (CA 11).
- Regressão: `conecta.test.tsx` e `outbound.test.tsx` sem asserção alterada (CA 20).

**Sem E2E** (por feature: fica na INT-99). Sem teste de carga.

## Decisões tomadas sem o PO
Em cada uma foi escolhida a opção mais segura. O PO pode rever antes da implementação; nenhuma muda o desenho.

| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| D1 | Quem conecta e desconecta um parceiro: `partner_apps.edit` (story e backlog) ou `settings.edit` (código)? | **Os dois.** | `settings.edit` é reservada (Proprietário) e já protege o consentimento; `partner_apps.edit` mantém as três camadas do módulo. Exigir os dois nunca abre mais do que cada regra sozinha |
| D2 | Quem só tem `settings.view` vê os aplicativos parceiros? | **Não.** Parceiro exige `partner_apps.view`. | Menor privilégio; o Proprietário tem tudo de todo jeito |
| D3 | B2 (`client_id` reaproveitado) fica aqui ou na INT-11? | **Aqui, no banco do catálogo** (CA 19), e a INT-11 herda a regra na tela (sem "Excluir"; só Rascunho nunca promovido pode ser descartado). | A regra vale antes de existir tela de cadastro e não depende do código de quem grava. A alternativa (id do `partner_app` na conexão) pede migration em todo tenant e mexe na autenticação |
| D4 | Mostrar ao tenant o motivo que a plataforma escreveu ao suspender? | **Não.** Texto fixo. | O campo é livre e pode ter informação interna ou de outro cliente |
| D5 | Aplicativo Suspenso aparece para quem nunca conectou? | **Não.** Só para quem tem conexão viva. | Não há o que fazer com ele e a situação é assunto da plataforma |
| D6 | Logo em SVG | **Não servido** nesta story (iniciais no lugar). | SVG servido do domínio do ERP é risco de script; a INT-11 define a sanitização no envio |
| D7 | "Enviar teste" e "Trocar segredo" dos avisos na página do parceiro | **Fora** desta story (ficam para a INT-15). Entram lista, detalhe e "Reenviar". | Mantém o tamanho M; trocar segredo de parceiro pede combinar com o guia do integrador |
| D8 | Para onde "Configurações → Integrações" leva | **Não muda** (continua em "Eventos recebidos"). | Mudar o destino afeta todas as integrações; cabe numa revisão de navegação própria |
| D9 | Chip "Em teste" | **Fora**, vai para a INT-12. | Não existe tenant de teste; aplicativo fora de Homologado e Suspenso não é listado |
| D10 | Rótulo da pílula | **"Aplicativos"** (era "Aplicativos conectados"). | A lista passa a mostrar também os não conectados |

## Fora do escopo
- Cadastro do aplicativo, credencial, liberação por empresa e envio do logo (INT-11). Até lá, parceiro só existe por repositório de teste.
- Tenant de teste, credencial de teste e chip "Em teste" (INT-12).
- Mapa de contas (INT-13) e saúde, "Enviar teste" e "Trocar segredo" por aplicativo (INT-15).
- Lista de rotas do `partner-finance-v1` em "Para desenvolvedores" e logo no consentimento (INT-16).
- Mudar a página do Conecta, a rota dela ou o destino de "Configurações → Integrações".
- Revogar as conexões quando a plataforma retira a liberação de uma empresa: hoje o token para de valer (401) e o aplicativo some da lista; se a liberação voltar, a conexão antiga volta ativa. Decidir na INT-11 (recomendação: retirar a liberação revoga a conexão).
- E2E (INT-99).

## Change Log
- 01/12/2026: criada (Draft), a partir da ADR 0058.
- 03/12/2026: **Ready.** Conferida com o código que a INT-06a-2 entregou e revisada em UX e segurança.
  - **Conferência com o código:** a lista reaproveita a rota e a tela "Aplicativos conectados" que já existem e a rota `GET /connected-apps` (não há rota `settings/integrations/apps`); a página do parceiro fica na rota que `PartnerAppRules.SettingsPathOf` já usa; descrição e logo passam a vir do catálogo (não vinham na foto); os textos fixos "Conecta" do consentimento e do servidor passam a usar o nome da definição; nomes dos arquivos de ajuda corrigidos; chip "Em teste" retirado (não há tenant de teste).
  - **UX:** chips e linha de apoio fechados numa tabela; textos exatos de botões, diálogos e estados; "o que não será concedido" já na página; volta com `?conectado=1` com espera; uma ação por situação; ajuda por aba.
  - **Segurança:** guarda única por `clientId` com 404 igual (página, logo, desconectar, entregas); parceiro exige `settings.edit` e `partner_apps.edit`; lista filtrada no servidor; logo só PNG ou JPEG com cabeçalhos; motivo da plataforma nunca exposto; **B2 resolvido aqui** por gatilhos no catálogo (CA 19).
  - **Escopo:** "Enviar teste" e "Trocar segredo" por aplicativo foram para a INT-15; passa a bloquear também a INT-11 (que herda a regra do CA 19).
- 03/12/2026: **Implementada (Em revisão).** Desvios e decisões da implementação:
  - O nome e a tela do aplicativo (`AppName`, `SettingsPath`) só vão ao consentimento e aos erros quando o aplicativo é conhecido **e liberado** à empresa; do contrário o texto fica neutro ("Autorizar aplicativo", "Ir para Integrações → Aplicativos"), para o nome de um parceiro não vazar a quem não o vê.
  - A página do parceiro ganhou `ReceivesEvents` (só o booleano; nunca o endereço de avisos) para a aba "Eventos enviados" dizer "Este aplicativo não recebe avisos do ERP.".
  - `AllowedScopes` da página é o que seria concedido a quem vê; `NotHeld` é o resto (módulo da empresa ou acesso de quem vê), calculados no servidor.
  - A ajuda da lista usa `modulo: settings` (o leitor da ajuda exige módulo do catálogo liberado e a permissão `modulo.*`; a lista também serve ao Conecta). As duas ajudas da página do parceiro usam `modulo: partner_apps`.
  - Logo servido por rota autenticada: só PNG e JPEG com a assinatura do arquivo conferida, teto de 1 MB, cache de 5 min.
  - O teste de SQL `Carga_da_foto_nao_le_o_logo` (INT-06a-2) foi adaptado: a foto agora lê `logo IS NOT NULL` (só o booleano) e o teste exige que o resto do SQL não leia o logo. O `Carga_tira_escopo_…` não mudou de asserção; o impostor dele nasce em Rascunho (única situação em que o gatilho de exclusão permite apagar).
  - O gatilho exige `RequiresTenantRelease`; as definições de teste sem liberação por empresa não aparecem na lista.
  - Migration de catálogo `20261203120000_PartnerAppsClientIdGuards`: só gatilhos (aditiva), sem tabela nem coluna nova.
- 03/12/2026: **Revisão de segurança independente.** M1: o banco passa a gravar `status_changed_at` a cada mudança de situação (gatilho BEFORE UPDATE), recusa que volte a nulo e recusa `TRUNCATE` em `catalog.partner_apps` (mesma migration, ainda não publicada). M2: a permissão `partner_apps.edit` só é conferida depois da disponibilidade; aplicativo desconhecido, em Rascunho ou não liberado responde igual (403 `app_not_released`) em `oauth/connect`, `inspect`, `consent` e `deny` (o desconhecido deixou de responder `invalid_client`). B1: a página valida o `clientId` da URL (`^[a-z0-9][a-z0-9._-]{2,39}$`) antes de consultar. B2: o consentimento do Conecta (sem `client_id` ou `conecta`) mantém os textos de antes (CA 20). B3: testes de 404 igual para Em teste, Em certificação e liberado só a outra empresa, e do teto de 1 MiB do logo. **B4 — limite de taxa nas rotas `/connected-apps/partners/*` fica para a INT-11.**
