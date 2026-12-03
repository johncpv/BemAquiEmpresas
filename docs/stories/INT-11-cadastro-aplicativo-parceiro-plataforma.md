# INT-11 — Cadastro de aplicativo parceiro na plataforma

| Campo | Valor |
|---|---|
| ID | INT-11 |
| Título | Plataforma → Aplicativos parceiros: o super admin cadastra o aplicativo, define retornos, avisos e escopos, conduz a situação (Rascunho, Em teste, Em homologação, Homologado, Suspenso), gera e troca a credencial de teste e de produção e libera o aplicativo para cada empresa |
| Tamanho | M |
| Status | Rascunho (aguardando revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §2, §3, §4, §6, §22 e adendo da INT-06b (§3 e §4) · [ADR 0053](../adr/0053-aplicativos-conectados.md) · ADR 0008 · ADR 0009 · ADR 0046 · [FND-13](FND-13-autenticacao-super-admin.md) · [FND-03b](FND-03b-tela-super-admin-tenants.md) · [INT-06a-2](INT-06a2-aplicativos-parceiros-motor.md) (CA 1, 4, 10, 11 e 13; correções M1 e B4) · [INT-06b](INT-06b-integracoes-lista-de-aplicativos.md) (CA 19, D3, D6, pendência B4 e "Fora do escopo") · [plano](../integracoes/api-financeira/00-plano.md) §4.1 e §7 |
| Dependências | INT-06a-2 (Done, 15aa4681) e INT-06b (Done, 5379e341) |
| Bloqueia | INT-12 (sandbox), INT-15, INT-16, INT-17 |
| Repositórios | ERP |
| Ordem | 3 (marco M1; depois da INT-06b, antes da INT-12) |

## User story
Como **operador da plataforma BemAqui (super admin)**, quero **cadastrar um aplicativo parceiro e controlar a credencial, os escopos, a situação e quais empresas o enxergam**, para **abrir a API só a quem foi homologado e poder cortar o acesso na hora**.

## Contexto (conferido no código em 03/12/2026, main 0cf6b89b)

O que já existe e esta story **reaproveita, sem refazer**:

- **Tabelas do catálogo, completas.** `catalog.partner_apps`, `catalog.partner_app_secrets` e `catalog.tenant_partner_apps` (migration `20261203030305_PartnerApps`), com todos os campos da ADR 0058 §3: nome (100), descrição (500), logo (`bytea`) e tipo, contato técnico (nome, e-mail, telefone), `redirect_uris`, `start_url` (500), `requires_pairing`, `webhook_url` (500), `webhook_allowed_hosts`, `allowed_scopes`, `event_types`, `status` com `status_reason` (300), `status_changed_at` e `status_changed_by_admin_id`; no segredo, `environment`, `secret_hash` (único), `expires_at`, `revoked_at` e quem criou e revogou; na liberação, `tenant_id`, `partner_app_id` (par único), `released_at` e quem liberou. **Esta story não cria migration.**
- **Gatilhos do catálogo.** `pg_notify` nas três tabelas (`CatalogNotifySql.InstallPartnerApps`); `client_id` imutável, exclusão só de Rascunho que nunca saiu de Rascunho (`status_changed_at` nulo), `status_changed_at` gravado pelo banco a cada mudança de situação e `TRUNCATE` recusado (`InstallPartnerAppGuards`, INT-06b CA 19).
- **Regras de carga.** `PartnerAppRules` (`Load`, `IsScopeAllowed`, `IsEventAllowed`, `IsPartnerEventScope`, `WebhookProblem`, `ClientIdPattern`, `ForbiddenModules`, `PartnerFinanceV1Scopes`): o que a carga **remove ou ignora**, a gravação desta story **recusa**, pelas mesmas funções.
- **Foto em memória.** `CatalogPartnerAppCatalog` (`IPartnerAppCatalog`): recarrega no `NOTIFY` (segundos), a cada 30 s (`PartnerAppRefresher`, que também invalida o cache do resolvedor de tenant) e na subida. Se a leitura do catálogo falha, a última foto boa vale por até **2 min** (`Integrations:PartnerApps:StaleGrace`) e depois esvazia (falha fechada).
- **Autenticação.** `OAuthTokenService.AuthenticateClientAsync` confere o segredo em tempo constante contra `PartnerAppRules.AcceptedSecrets` (só hashes de **produção**, dentro do vencimento) e exige `PartnerAppRules.IsAvailable` (Homologado **e** liberado para o tenant). `AppTokenAuthenticator.Bind` relê a definição **a cada requisição**, fora do cache do token.
- **Liberação.** `ResolvedTenant.ReleasedPartnerApps` vem do `CatalogTenantResolver`; mudar `tenant_partner_apps` invalida o cache pelo `NOTIFY`.
- **Plataforma.** Tudo sob `/api/v1/platform` só existe no host da plataforma: em host de tenant o `TenantResolutionMiddleware` responde 404 antes de qualquer autenticação (`PlatformHostOptions.PlatformPaths`), e fora da lista de redes (`Platform:AllowedNetworks`) também. As rotas usam a sessão do super admin (`PlatformSessionAuthenticationHandler.Policy`, cookie) e o filtro `PlatformAuthEndpoints.RequireSameOriginOnPost` (origem igual e cabeçalho de CSRF em tudo que não é `GET`).
- **2FA de novo na plataforma.** `PlatformAuthService.VerifyStepUpAsync(adminId, totpCode, action, ip)`: o código TOTP vai **no corpo da ação**, vale uma vez (`TotpLastStep`), 5 erros bloqueiam o super admin por 15 min e cada tentativa é auditada com o nome da ação. É o que `ConectaRegistrationService` usa em "Registrar" e "Revogar".
- **Auditoria do catálogo.** `db.AuditEntries` com `Origin = "Plataforma"`, gravada de forma explícita pelo serviço (padrão de `ConectaRegistrationService.Audit`). O `SecretHash` já é `[ProtectedSecret]`.
- **Front.** `/plataforma/*` com `PlatformLayout` (menu Tenants, Conecta, Jobs), `PlatformCard`, `TenantDetailPage` com abas por `?aba=`, e ajuda com `modulo: plataforma`.

O que o pedido e o backlog supunham e **não é assim** (ajustado aqui):

| Suposição | Realidade | Ajuste |
|---|---|---|
| "2FA de novo" pelo filtro `RequireRecentTwoFactor` | Esse filtro é do **tenant** (claim `otp_at` do JWT). A plataforma usa sessão por cookie, sem JWT | Usar `VerifyStepUpAsync`, com o código no corpo de cada ação sensível (CA 14) |
| "Suspensão em até 30 s" é limitada pelo cache de 2 min | Os 2 min só valem quando a **leitura do catálogo falha**. Com o catálogo no ar, a foto troca no `NOTIFY` ou em até 30 s | CA 19 fecha o caminho normal e documenta o pior caso |
| "Última chamada" está no catálogo | `LastUsedAt` fica em `identity.app_connections`, no banco de **cada tenant** | Leitura sob demanda nas empresas liberadas, com cache (CA 3 e T4) |
| "Credencial de teste só libera para tenant de teste" já pode ser cumprida | Não existe tenant de teste até a INT-12, e `AcceptedSecrets` recusa credencial de teste | A regra nasce numa função só, com "empresa de teste = nenhuma" até a INT-12 (CA 16) |
| O logo pode ser SVG sanitizado (comentário em `PartnerApp.Logo`) | A INT-06b só serve PNG e JPEG | Só PNG e JPEG no envio (CA 8); o comentário é corrigido |
| A URL de avisos é lida da definição a cada envio | A inscrição grava a URL **ao conectar** (`OutboundSubscription.Create`); a entrega usa `subscription.Url` | Trocar a URL não muda conexão existente (CA 7 e ponto aberto O2) |

## Glossário
- **Super admin:** administrador da plataforma (`catalog.platform_admins`, FND-13). Não é usuário de tenant.
- **Credencial:** `client_id` + segredo, de **teste** ou de **produção**. O `client_id` é o mesmo nos dois ambientes; o segredo é um por ambiente.
- **Segredo vivo:** hash sem `revoked_at` e com `expires_at` nulo ou no futuro.
- **Liberado para a empresa:** linha em `catalog.tenant_partner_apps`.
- **Campo de segurança:** `redirect_uris`, `start_url`, `webhook_url`, `allowed_scopes`, `event_types`, `requires_pairing` e o **nome** (o nome aparece no consentimento do Proprietário).

## Critérios de aceite

### Lista
1. **Dado** o super admin com sessão no host da plataforma, **quando** abre **Plataforma → Aplicativos parceiros** (`/plataforma/aplicativos-parceiros`, item novo no menu do `PlatformLayout`, entre "Tenants" e "Conecta"), **então** vê uma tabela com: nome (com o logo ou as iniciais), `client_id`, chip de situação, **empresas liberadas** (quantidade) e **última chamada**. Ordem: Suspenso e Em homologação primeiro (pedem ação), depois por nome. Busca por nome ou `client_id` e filtro por situação, os dois no servidor.
2. **Dado** os chips de situação (função única `partnerAppStatus`, usada na lista e no detalhe), **então**:

   | Situação (`status`) | Chip (tom) |
   |---|---|
   | `Draft` | **Rascunho** (neutro) |
   | `Testing` | **Em teste** (informativo) |
   | `Certifying` | **Em homologação** (alerta) |
   | `Homologated` | **Homologado** (ok) |
   | `Suspended` | **Suspenso** (crítico, com faixa lateral vermelha na linha) |

3. **Dado** a coluna "última chamada", **quando** a lista carrega, **então** o valor vem do maior `LastUsedAt` das conexões do aplicativo nas empresas liberadas, lido sob demanda (T4), com cache de 5 min; aplicativo sem empresa liberada mostra "—"; se a leitura de alguma empresa falhar, mostra o que conseguiu com `<Dica texto="Não foi possível ler todas as empresas agora." />`. A lista nunca falha por causa dessa coluna.
4. **Dado** os estados da lista, **então**: **carregando** (linhas esqueleto); **vazio** ("Nenhum aplicativo parceiro cadastrado." · "Cadastre o aplicativo de um parceiro para ele poder conectar às empresas." · botão **Novo aplicativo**); **vazio do filtro** ("Nenhum aplicativo com esse filtro." · **Limpar filtro**); **erro** ("Não foi possível carregar os aplicativos." · **Tentar de novo**).

### Novo aplicativo e cadastro
5. **Dado** "Novo aplicativo", **quando** informo **nome**, **`client_id`**, **descrição**, **contato técnico** (nome e e-mail obrigatórios, telefone opcional), **início da conexão** (`start_url`), **URIs de retorno**, **URL de avisos** (opcional), **exige código de pareamento** (não, por padrão), **escopos permitidos** e **tipos de aviso**, **então** o aplicativo nasce em **Rascunho**, sem credencial e sem empresa liberada, e a tela abre o detalhe com o próximo passo **Liberar para teste**. O `client_id` vem **sugerido** a partir do nome (minúsculas, sem acento, com hífen) e pode ser trocado **só nesta tela**: depois de criado, aparece somente leitura, com `<Dica texto="O identificador não muda depois de criado. O parceiro o usa em toda chamada." />`.
6. **[Segurança]** **Dado** a gravação (criar ou alterar), **quando** qualquer regra abaixo falha, **então** a API responde **422** com a mensagem do campo em português e **nada é gravado**. As regras são conferidas **no servidor**, pela função nova `PartnerAppRules.Validate` (mesmas funções da carga; a tela só antecipa a mensagem):

   | Campo | Regra |
   |---|---|
   | `client_id` | `^[a-z0-9][a-z0-9._-]{2,39}$`; único; diferente do `client_id` do Conecta; não começa por `conecta`, `bemaqui`, `teste-` nem `outro-` |
   | Nome | 2 a 100 caracteres, sem caractere de controle; **único** sem diferenciar maiúsculas, acentos e espaços; não pode ser nem conter "Conecta" ou "BemAqui" (o nome aparece no consentimento) |
   | Descrição | até 500 caracteres, texto puro |
   | Contato técnico | nome até 120; e-mail válido até 320; telefone até 32 |
   | Início da conexão | obrigatório, URL absoluta `https`, sem usuário e senha na URL, até 500 |
   | URIs de retorno | de 1 a 10; cada uma absoluta, `https`, sem fragmento (`#`), sem curinga (`*`), sem usuário e senha, até 500; sem repetição. São comparadas caractere a caractere no consentimento |
   | URL de avisos | vazia, ou `https` aprovada pelo `OutboundUrlGuard` sem rede privada (`PartnerAppRules.WebhookProblem`). O servidor grava `webhook_allowed_hosts` com **só o host dessa URL**; a tela não pede a lista |
   | Escopos permitidos | pelo menos um; todos passam em `PartnerAppRules.IsScopeAllowed` (do contrato `partner-finance-v1`, do `ModuleCatalog`, nunca concedidos de fora e fora dos módulos proibidos). **Escopo recusado derruba a gravação inteira**, com o código do escopo na mensagem: "O escopo {código} não pode ser dado a aplicativo parceiro." |
   | Tipos de aviso | cada um do `OutboundWebhookCatalog`, permitido a parceiro (`IsEventAllowed` e `IsPartnerEventScope`) **e** com o escopo dele entre os permitidos do aplicativo; sem URL de avisos, a lista tem de estar vazia |

   A tela monta os escopos e os tipos de aviso a partir de `GET /platform/partner-apps/options` (só o que é permitido a parceiro, com o texto em português de `ConnectedAppScopes.Texts`), em caixas de marcar agrupadas por módulo: um escopo proibido **não aparece na tela** e **é recusado na API** se vier à mão.
7. **[Segurança]** **Dado** um aplicativo **fora de Rascunho**, **quando** altero qualquer campo, **então** a gravação exige o **2FA de novo** (CA 14) e a auditoria grava o antes e o depois de cada campo. Em Rascunho, alterar não pede 2FA. Efeitos de cada troca, ditos na própria tela antes de salvar:
   - **tirar um escopo** vale na chamada seguinte de toda conexão (INT-06a-2 CA 15);
   - **acrescentar um escopo** não muda conexão existente: o Proprietário vê "pode ganhar" e autoriza de novo (INT-06b CA 15);
   - **trocar a URL de avisos** só vale para conexão nova; as existentes continuam no endereço antigo até autorizar de novo (ponto aberto O2). A tela avisa: "As empresas já conectadas continuam enviando para o endereço antigo até autorizarem de novo.";
   - **tirar uma URI de retorno** recusa, a partir daí, o consentimento que a use.
8. **[Segurança]** **Dado** o envio do logo (`PUT /platform/partner-apps/{clientId}/logo`, `multipart/form-data`), **quando** o arquivo não é **PNG ou JPEG** de até **1 MiB** e até **1024 × 1024 px**, **então** responde 422 "Envie um PNG ou JPEG de até 1 MB e 1024 × 1024 px." O tipo é decidido pela **assinatura do arquivo** (os primeiros bytes) e pelas dimensões lidas do cabeçalho (IHDR do PNG, SOF do JPEG), nunca pelo `Content-Type` nem pela extensão; o `logo_content_type` gravado é o detectado. **SVG, GIF e WebP são recusados.** Há "Remover logo". A pré-visualização na plataforma vem de `GET …/logo`, com os mesmos cabeçalhos da INT-06b CA 5 (`nosniff`, `Content-Security-Policy: default-src 'none'; sandbox`, `Cache-Control: private, no-store`).
9. **Dado** um Rascunho que **nunca saiu de Rascunho**, **quando** clico **Descartar rascunho** e confirmo, **então** a linha é apagada (o gatilho do catálogo permite só esse caso) e a auditoria guarda o registro. Em qualquer outra situação **não existe botão de excluir** e a rota responde 409 `partner_app_not_deletable` ("Aplicativo parceiro não é apagado. Suspenda o aplicativo."). Não há tela nem rota para trocar o `client_id`.

### Situação
10. **Dado** o cartão **Situação** do detalhe, **então** ele mostra a situação atual, desde quando, quem mudou, o motivo (quando houver) e **um** botão primário, o do próximo passo. As mudanças permitidas (função única `PartnerAppLifecycle.CanMove`, conferida no servidor) são:

    | De | Para | Botão | Exige |
    |---|---|---|---|
    | Rascunho | Em teste | **Liberar para teste** | cadastro válido (CA 6) |
    | Em teste | Em homologação | **Enviar para homologação** | credencial de teste viva |
    | Em homologação | Homologado | **Homologar** | 2FA e observação (o que foi conferido), obrigatória |
    | Em homologação | Em teste | **Voltar para teste** | motivo |
    | Em teste, Em homologação | Rascunho | **Voltar para rascunho** | motivo |
    | Homologado | Suspenso | **Suspender** | 2FA e motivo (CA 18) |
    | Suspenso | Homologado | **Reativar** | 2FA e motivo (CA 21) |

    Qualquer outra mudança responde 409 `partner_app_invalid_transition`. Voltar para Rascunho **não** devolve o direito de excluir (o `status_changed_at` já foi gravado pelo banco). O checklist de homologação é da INT-17: aqui "Homologar" é a confirmação do super admin, com a observação na auditoria.
11. **Dado** duas pessoas (ou duas abas) mudando o mesmo aplicativo, **quando** a segunda grava sobre uma versão antiga, **então** responde 409 `partner_app_changed` ("O aplicativo foi alterado por outra pessoa. Recarregue e tente de novo."). A versão é o `updated_at`, enviado de volta em toda escrita; a mudança de situação é um `UPDATE … WHERE status = <situação lida>`.

### Credencial
12. **[Segurança]** **Dado** a aba **Credenciais**, **quando** clico **Gerar credencial de teste** (situação Em teste, Em homologação ou Homologado) ou **Gerar credencial de produção** (**só em Homologado**) e confirmo com o **2FA de novo**, **então**:
    - o servidor gera o segredo com `RandomNumberGenerator` (32 bytes, 256 bits), em base64url, com o prefixo `bqa_test_` ou `bqa_live_` (para ser achado por varredura de segredo e para ninguém trocar um ambiente pelo outro);
    - o banco guarda **só o SHA-256** em hexadecimal (o formato que `OAuthRules.SecretMatches` confere), o ambiente, quem gerou e quando;
    - a resposta traz o segredo **uma vez**, com `Cache-Control: no-store`; nenhuma outra rota o devolve, nem o hash;
    - a tela mostra o diálogo "Guarde o segredo agora" com o `client_id`, o segredo, **Copiar**, o texto "Ele não aparece de novo. Se perder, troque o segredo." e a caixa "Guardei o segredo", sem a qual o diálogo não fecha. O valor fica só no estado do diálogo (nunca no cache do TanStack Query, no `localStorage`, na URL nem em log) e some ao fechar.
    "Gerar" só existe quando o ambiente **não tem segredo vivo**; com segredo vivo, o botão é **Trocar segredo**. Fora das situações acima, a rota responde 409 `partner_app_credential_not_allowed`.
13. **[Segurança]** **Dado** "Trocar segredo" (por ambiente), **quando** confirmo com 2FA, **então** nasce um segredo novo (CA 12) e o anterior ganha `expires_at = agora + 24 h` (`PartnerAppSecret.RotationOverlap`); passado o prazo, ele deixa de autenticar (a conferência é feita na hora, INT-06a-2 CA 10). Um ambiente tem **no máximo dois** segredos vivos: trocar de novo dentro das 24 h **revoga na hora** o mais antigo, e a tela avisa antes ("O segredo anterior ao atual para de valer agora."). Há ainda **Revogar** em cada segredo vivo (2FA e motivo): para na hora, sem sobreposição, para o caso de vazamento. A aba lista, por ambiente, cada segredo com "criado em", "por", "vale até" e a situação (**Ativo**, **Vale até dd/mm hh:mm**, **Revogado**, **Vencido**), identificado só pelos **4 últimos caracteres do id da linha** (nunca por pedaço do segredo ou do hash).
14. **[Segurança]** **Dado** uma ação marcada com 2FA (alterar fora de Rascunho, Homologar, Suspender, Reativar, gerar, trocar e revogar segredo, liberar e retirar empresa), **quando** o pedido chega sem `totpCode` válido, **então** nada é feito e a resposta é a do `VerifyStepUpAsync` (`auth.2fa_invalid_code`, `auth.2fa_locked` ou 403 "Entre de novo na plataforma."). A conferência do 2FA é a **primeira coisa depois da validação do pedido** e acontece **dentro do serviço**, com o nome da ação (`partner_app.update`, `.homologate`, `.suspend`, `.reactivate`, `.credential.generate`, `.credential.rotate`, `.credential.revoke`, `.release`, `.withdraw`). O código vale uma vez: um clique duplo não gera dois segredos. Um teste de varredura lista as rotas de escrita de `/platform/partner-apps` e falha se alguma fora da lista "sem 2FA" (criar, alterar em Rascunho, descartar rascunho, logo em Rascunho, mudanças sem 2FA do CA 10) não pedir o código.
15. **Dado** a credencial de teste, **quando** é gerada nesta story, **então** ela fica guardada e **não autentica em lugar nenhum** até a INT-12 (regra de hoje do `AcceptedSecrets`); a aba diz: "A credencial de teste passa a valer quando o ambiente de teste estiver disponível."

### Liberação por empresa
16. **[Segurança]** **Dado** a aba **Empresas**, **quando** clico **Liberar para empresa**, procuro o tenant (busca de `GET /platform/tenants`, só tenants ativos) e confirmo com 2FA, **então** nasce a linha em `tenant_partner_apps` e o aplicativo passa a valer para aquela empresa na requisição seguinte (INT-06a-2 CA 9); se estiver Homologado, aparece em Configurações → Integrações → Aplicativos dela. A regra de quem pode ser liberado é uma função só, `PartnerAppLifecycle.CanRelease(situação, empresaDeTeste)`:
    - **empresa real:** só aplicativo **Homologado**;
    - **empresa de teste:** aplicativo Em teste, Em homologação ou Homologado. Até a INT-12 não existe empresa de teste, então `empresaDeTeste` é sempre falso e a tela diz, para aplicativo fora de Homologado: "Só um aplicativo homologado pode ser liberado para uma empresa. A empresa de teste chega com o ambiente de teste."
    Liberar duas vezes a mesma empresa responde 409 `partner_app_already_released`. Aplicativo Suspenso não ganha empresa nova.
17. **Dado** a empresa escolhida **sem o módulo `partner_apps` liberado**, **quando** o diálogo abre, **então** mostra o alerta "Esta empresa não tem o módulo Aplicativos parceiros. O aplicativo só aparece para ela depois de liberar o módulo." com o link **Abrir módulos da empresa** (`/plataforma/tenants/{key}?aba=modulos`). A liberação do aplicativo **não** liga o módulo sozinha (P6). A tabela da aba mostra, por empresa: nome, liberado em, por quem, módulo ("Liberado" ou "Módulo desligado", em alerta), conexão ("Conectado", "Não conectado", "Precisa autorizar de novo") e último uso.
18. **[Segurança]** **Dado** **Retirar liberação** de uma empresa, **quando** confirmo com 2FA e motivo ("Retirar o {aplicativo} de {empresa}?" · "A conexão desta empresa é encerrada agora e não volta sozinha: se liberar de novo, o Proprietário terá de conectar outra vez." · verbo **Retirar**, confirmação **"Retirado"**), **então** (decisão P1, a confirmar):
    - a linha de `tenant_partner_apps` é apagada; a partir da requisição seguinte o token responde 401 `invalid_token` e o `/oauth/token`, 401 `invalid_client` (comportamento de hoje);
    - um job do Hangfire **com `tenantId`** (`PartnerAppWithdrawnJob`, argumentos: `clientId` e o instante da retirada) revoga, naquele tenant, toda conexão não revogada do aplicativo **criada até aquele instante**, com os tokens na mesma gravação (`AppConnectionLifecycle.RevokeAsync`), motivo novo `AppConnectionReason.ReleaseWithdrawn` e o texto "Desconectada: o BemAqui retirou este aplicativo da empresa.", audita no tenant com a origem "Plataforma" e notifica os Proprietários (CA 22);
    - o job é idempotente e pode repetir; se a empresa for liberada de novo **antes** de o job rodar, ele ainda revoga a conexão antiga (por isso o instante), e a conexão nova (se houver) fica;
    - liberar de novo depois **não** ressuscita a conexão: a página do aplicativo mostra "Não conectado" e **Conectar** (o `appCardState` da INT-06b trata `ReleaseWithdrawn` como "Não conectado"; teste de Vitest).

### Suspender e reativar
19. **[Segurança]** **Dado** **Suspender** ("Suspender o {aplicativo}?" · "Ele para de autenticar em todas as empresas em até 30 segundos. Os avisos ficam guardados até a volta. Nada é apagado." · motivo obrigatório, até 300 caracteres · 2FA · verbo **Suspender**, confirmação **"Suspenso"**), **quando** confirmo, **então**:
    - a situação muda no catálogo (gatilho → `NOTIFY`) e, **no mesmo pedido, depois do commit**, o serviço chama `IPartnerAppCatalog.RefreshAsync()` e só responde quando a foto deste processo já traz o aplicativo como Suspenso; a resposta leva `applied: true`. Se a recarga falhar, a suspensão **continua gravada**, a resposta leva `applied: false` e a tela diz "Suspensão gravada. A parada completa pode levar até 2 minutos.";
    - a partir daí, autorizar, trocar código, renovar e chamar a API são recusados (`invalid_client` no OAuth, `invalid_token` na API), porque `AppTokenAuthenticator.Bind` e `AuthenticateClientAsync` leem a foto a cada requisição; o cache do token (30 s) **não** segura a suspensão;
    - **prazo:** na hora no processo que atendeu o pedido; nos demais, pelo `NOTIFY` (segundos) ou, se o aviso se perder, pela recarga de 30 s. **Pior caso:** um processo que **não consegue ler o catálogo** segue com a última foto boa por até 2 min (`StaleGrace`) e depois recusa **todo** parceiro. Esse limite fica escrito na ajuda e não muda aqui (P3);
    - as entregas de avisos do aplicativo ficam retidas (`Held`), como hoje;
    - um job por empresa liberada (`PartnerAppStatusNoticeJob`, com `tenantId`) notifica os Proprietários das empresas que têm conexão não revogada (CA 22).
    Teste de integração: token válido responde 200; suspende pela rota da plataforma; a chamada seguinte, sem esperar os 30 s, responde 401. Segundo teste: com o repositório do catálogo falhando logo depois da suspensão, a chamada responde 401 em no máximo `StaleGrace` (relógio falso).
20. **[Segurança]** **Dado** o motivo da suspensão (`status_reason`), **então** ele aparece **só na plataforma** (detalhe e histórico). Nunca vai a tenant, a notificação, a resposta da API de tenant nem ao parceiro (INT-06b D4). Um teste confere que a notificação gerada no tenant não contém o texto do motivo.
21. **Dado** **Reativar** (2FA e motivo), **quando** confirmo, **então** o aplicativo volta a **Homologado**, a foto recarrega como no CA 19, as conexões que **não** foram revogadas voltam a autenticar sem novo consentimento, a varredura de 5 min solta os avisos retidos e os Proprietários são notificados (CA 22). Segredo que venceu durante a suspensão continua vencido.
22. **Dado** os avisos aos Proprietários (central de notificações, tipo `partner_app`, só para empresa com conexão não revogada do aplicativo no momento do aviso), **então** os textos são fixos, com o nome do aplicativo, e levam direto à tela que resolve:

    | Fato | Texto | Leva a |
    |---|---|---|
    | Suspenso | "{aplicativo}: o BemAqui pausou este aplicativo. Ele não lê nem envia dados até a volta." | página do aplicativo |
    | Reativado | "{aplicativo}: voltou a funcionar. A conexão continua a mesma." | página do aplicativo |
    | Liberação retirada | "{aplicativo}: o BemAqui retirou este aplicativo da empresa. A conexão foi encerrada." | lista de Aplicativos |

    O contato técnico do parceiro **não** recebe e-mail automático nesta story: o detalhe oferece o link **Escrever para o contato técnico** (`mailto:` com o assunto preenchido, sem motivo e sem segredo).

### Histórico e auditoria
23. **[Segurança]** **Dado** qualquer ação desta story, **então** entra na auditoria do catálogo (`AuditEntry`, `Entity = "PartnerApp"`, `EntityId = client_id`, `Origin = "Plataforma"`, com o super admin, o IP e a hora), na **mesma transação** da mudança:

    | Ação (`Action`) | Detalhes gravados |
    |---|---|
    | `PartnerAppCreated` | campos do cadastro (sem o logo; só "tem logo") |
    | `PartnerAppUpdated` | antes e depois de cada campo alterado |
    | `PartnerAppLogoChanged` / `PartnerAppLogoRemoved` | tipo e tamanho |
    | `PartnerAppDraftDiscarded` | nome e `client_id` |
    | `PartnerAppStatusChanged` | de, para e motivo ou observação |
    | `PartnerAppSuspended` / `PartnerAppReactivated` | motivo, quantidade de empresas liberadas |
    | `PartnerAppCredentialGenerated` | ambiente e id da linha do segredo |
    | `PartnerAppSecretRotated` | ambiente, id novo, id anterior e até quando o anterior vale |
    | `PartnerAppSecretRevoked` | ambiente, id e motivo |
    | `PartnerAppReleased` / `PartnerAppReleaseWithdrawn` | tenant (id e chave) e motivo |

    **Nunca** entram o segredo, o hash, o código do 2FA nem os bytes do logo. Um teste de integração roda todas as ações e procura, em `Changes` de toda linha de auditoria e nos logs capturados, o segredo devolvido e o hash gravado: não pode achar nenhum dos dois.
24. **Dado** a seção **Histórico** do detalhe (aba Cadastro, recolhida), **quando** abro, **então** vejo as ações do aplicativo, da mais nova para a mais antiga, com quem, quando e o resumo em português (paginado no servidor).

### Host da plataforma e padrão
25. **[Segurança]** **Dado** qualquer rota desta story (`/api/v1/platform/partner-apps/*`), **quando** chamada em host de tenant, em host desconhecido ou de fora da lista de redes da plataforma, **então** responde **404** antes de qualquer autenticação; no host da plataforma sem sessão, **401**; e toda escrita sem origem igual e sem o cabeçalho de CSRF, **403**. Nada disso é código novo: o grupo nasce com `RequireAuthorization(PlatformSessionAuthenticationHandler.Policy)` e `AddEndpointFilter(PlatformAuthEndpoints.RequireSameOriginOnPost)`, como os demais. Um teste de integração por rota nova confere o 404 em host de tenant (inclusive com um token válido de Proprietário) e o 401 sem sessão.
26. **Dado** as rotas novas, **então** entram no `openapi.json` interno, o cliente Orval é regerado e nenhuma chamada `fetch` é escrita à mão (o envio do logo usa o cliente gerado com `multipart`; a pré-visualização usa o `apiBlobUrl`).

### Herdados da INT-06b
27. **[Segurança] (pendência B4)** **Dado** as rotas de pessoa `/api/v1/connected-apps/partners/*` (página, logo, desconectar e avisos enviados), **quando** o mesmo usuário passa de **120 pedidos por minuto** no tenant (`Integrations:AppRateLimit:PartnerPagesPerMinute`, política nova `partner-app-pages`, partição `tenant|usuário`), **então** responde 429 com `Retry-After`. O limite conta **antes** da guarda do `clientId`, para o 404 igual não servir de sonda sem custo. O limitador `logo` por IP continua valendo. Limite por aplicativo somando as empresas e limite configurável por aplicativo ficam fora (P2).
28. **[Segurança] (ponto aberto da INT-06b)** **Dado** um tenant **sem** o módulo `partner_apps` liberado, **quando** `POST /oauth/connect`, `/oauth/authorize/inspect`, `/consent` ou `/deny` chega com um `client_id` que **não é o do Conecta**, **então** a resposta é **403 `module_not_released` (módulo `partner_apps`), igual para `client_id` conhecido, desconhecido, em Rascunho ou fora do formato**. Hoje o `AppModuleGate` só barra o id conhecido e deixa o desconhecido seguir até o serviço (403 `app_not_released`), o que deixa um Proprietário de qualquer empresa descobrir quais `client_id` existem no catálogo, inclusive em Rascunho. O gate passa a decidir pelo **tipo do id** (o do Conecta ou ausente → módulo `conecta`; qualquer outro → módulo `partner_apps`), e não pela existência da definição. Com o módulo liberado nada muda (403 `app_not_released` igual para desconhecido, Rascunho e não liberado, correção M2 da INT-06b). O Conecta não muda. Teste: com o módulo desligado, os quatro casos têm o mesmo código e o mesmo corpo nas quatro rotas.

## Contrato da API (interno, só no host da plataforma)

Grupo `/api/v1/platform/partner-apps`, etiqueta "Plataforma", sessão do super admin e filtro de origem. `{clientId}` com a restrição `^[a-z0-9][a-z0-9._-]{2,39}$` na rota.

| Rota | 2FA | Resposta |
|---|---|---|
| `GET /` (`q`, `status`, página) | não | `PartnerAppListItem[]` paginado |
| `GET /options` | não | escopos e tipos de aviso permitidos a parceiro, com texto |
| `POST /` | não | `PartnerAppDetail` (Rascunho) |
| `GET /{clientId}` | não | `PartnerAppDetail` |
| `PUT /{clientId}` | fora de Rascunho | `PartnerAppDetail` |
| `DELETE /{clientId}` | não (só Rascunho nunca promovido) | 204 |
| `PUT /{clientId}/logo` · `DELETE /{clientId}/logo` | fora de Rascunho | 204 |
| `GET /{clientId}/logo` | não | imagem |
| `POST /{clientId}/transitions` (`to`, `reason`, `totpCode`, `version`) | conforme CA 10 | `PartnerAppDetail` + `applied` |
| `GET /{clientId}/credentials` | não | `PartnerAppSecretRow[]` (sem segredo e sem hash) |
| `POST /{clientId}/credentials/{environment}/generate` | sim | `PartnerAppSecretIssued` (segredo uma vez, `no-store`) |
| `POST /{clientId}/credentials/{environment}/rotate` | sim | `PartnerAppSecretIssued` |
| `POST /{clientId}/credentials/{secretId}/revoke` | sim | 204 |
| `GET /{clientId}/releases` | não | `PartnerAppReleaseRow[]` |
| `POST /{clientId}/releases` (`tenantKey`, `totpCode`) | sim | `PartnerAppReleaseRow` |
| `POST /{clientId}/releases/{tenantKey}/withdraw` (`reason`, `totpCode`) | sim | 204 |
| `GET /{clientId}/history` | não | auditoria do aplicativo, paginada |

- `PartnerAppListItem`: `ClientId`, `Name`, `HasLogo`, `Status`, `ReleasedTenants`, `LastCallAt?`, `LastCallPartial`.
- `PartnerAppDetail`: os campos do cadastro, `Status`, `StatusReason`, `StatusChangedAt`, `StatusChangedBy` (nome do super admin), `Version`, `NextStep` (a mudança sugerida) e `Problems` (o que a carga recusaria hoje, pela mesma `Validate`).
- `PartnerAppSecretRow`: `Id`, `Environment`, `CreatedAt`, `CreatedBy`, `ExpiresAt?`, `RevokedAt?`, `State`. **Não existe campo de segredo nem de hash em nenhum tipo de leitura.**
- `PartnerAppSecretIssued`: `ClientId`, `Environment`, `Secret`, `PreviousValidUntil?`. É o único tipo com o segredo.
- Erros novos (`code`): `partner_app_invalid_transition`, `partner_app_changed`, `partner_app_not_deletable`, `partner_app_credential_not_allowed`, `partner_app_already_released`, `partner_app_release_not_allowed`. `clientId` que não existe responde 404 (a plataforma é confiável; não há o que esconder do super admin).
- Nenhuma mudança no contrato `integration-v1` nem no `partner-finance-v1`.

## Regras de negócio e técnicas
- **Cadastro por ambiente de implantação.** Cada catálogo (SaaS e ambiente dedicado) tem os seus aplicativos e os seus segredos. Não há sincronização entre catálogos.
- **Camadas.** `Platform.Application/PartnerApps`: `PartnerAppAdminService` (cadastro e situação), `PartnerAppCredentialService`, `PartnerAppReleaseService`, `PartnerAppLifecycle` (regras puras). `Platform.Endpoints/PartnerAppEndpoints.cs`. Sem MediatR; mapeamento manual.
- **A plataforma não lê tabela de tenant.** O que acontece dentro do tenant passa por um contrato novo em `BuildingBlocks/Integration`, implementado no Identity e chamado dentro do escopo do tenant: `IPartnerAppTenantOps` com `UsageAsync(clientId)` (situação da conexão e último uso), `RevokeForWithdrawalAsync(clientId, withdrawnAt)` e `NotifyOwnersAsync(clientId, fato)`. Os testes de arquitetura continuam valendo (Platform não referencia Identity).
- **Jobs sempre com `tenantId`** (`TenantJob<TArgs>`): `PartnerAppWithdrawnJob` e `PartnerAppStatusNoticeJob`. A suspensão em si **não depende de job**: quem corta é a foto. O job só avisa.
- **Validação num lugar só.** `PartnerAppRules.Validate(record)` devolve os problemas por campo; a carga (`Load`) continua removendo e alertando, para o caso de alguém gravar no banco por fora. Um teste de unidade prova que todo registro aceito por `Validate` carrega em `Load` **sem problema nenhum**.
- **Segredo.** Gerado e devolvido uma vez; SHA-256 em hexadecimal; nunca em log, auditoria, exceção, resposta de leitura ou e-mail. O corpo da resposta de `generate` e `rotate` e o corpo dos pedidos com `totpCode` ficam fora do log de requisições (conferir a máscara do Serilog na implementação).
- **Nada novo no módulo `partner_apps` do tenant.** Permissões e seed não mudam: a plataforma não usa `ModuleCatalog` (FND-13).
- **Nome de parceiro não entra em `src/` nem em `Ajuda/`** (`PartnerNameRulesTests`): testes e exemplos usam "Aplicativo Exemplo" e `aplicativo-exemplo`. O nome real só existe como dado, no catálogo.
- **Sem cor literal;** chips pelos tokens de estado; datas em `America/Sao_Paulo`; números com `tabular-nums`.
- **Sem migration.** Nem no catálogo, nem em tenant. `AppConnectionReason.ReleaseWithdrawn` cabe na coluna de texto atual (24).
- **Registro da decisão:** ao implementar, adendo na ADR 0058 (§2: mudanças de situação permitidas; §3: no máximo dois segredos vivos por ambiente, prefixo do segredo, revogação imediata; liberação retirada revoga a conexão; §4: o gate do `/oauth/*` decide pelo tipo do id), depois do OK do PO.

## Telas e estados

**Lista** (`/plataforma/aplicativos-parceiros`). Título "Aplicativos parceiros" · "Os aplicativos de parceiros homologados que podem conectar às empresas." · botão **Novo aplicativo**. Estados no CA 4.

**Novo aplicativo** (`/plataforma/aplicativos-parceiros/novo`). Formulário em seções: Identificação · Contato técnico · Conexão (início e retornos) · Avisos · Escopos. Vem preenchido com o mais provável: `client_id` sugerido, "Exige pareamento" desmarcado, tipos de aviso desmarcados. Botão **Criar aplicativo**, confirmação **"Aplicativo criado"**.

**Detalhe** (`/plataforma/aplicativos-parceiros/$clientId`). Cabeçalho com logo, nome, `client_id` (com **Copiar**) e chip. Abas por `?aba=`:

| Aba | Conteúdo |
|---|---|
| **Cadastro** (`cadastro`, padrão) | cartão Situação (CA 10), formulário do cadastro, logo, Histórico recolhido |
| **Credenciais** (`credenciais`) | um cartão por ambiente (Teste, Produção) com os segredos e as ações |
| **Empresas** (`empresas`) | tabela das empresas liberadas e **Liberar para empresa** |

Estados do detalhe: carregando (esqueleto do cabeçalho e de dois cartões); erro ("Não foi possível carregar o aplicativo." · **Tentar de novo**); não encontrado ("Aplicativo não encontrado." · **Ver aplicativos**). Aba Credenciais vazia: "Nenhuma credencial ainda." com o botão do ambiente permitido pela situação, ou o texto do porquê ("Credencial de produção só depois de homologado."). Aba Empresas vazia: "Nenhuma empresa liberada." · **Liberar para empresa** (ou o texto do CA 16).

**Botões e confirmações (texto exato).**

| Ação | Botão | Título do diálogo | Confirmação |
|---|---|---|---|
| Criar | **Criar aplicativo** | (formulário) | Aplicativo criado |
| Salvar | **Salvar cadastro** | fora de Rascunho: "Confirme o código para salvar" | Cadastro salvo |
| Descartar | **Descartar rascunho** | Descartar o rascunho de {aplicativo}? | Rascunho descartado |
| Liberar para teste | **Liberar para teste** | Liberar o {aplicativo} para teste? | Liberado para teste |
| Enviar para homologação | **Enviar para homologação** | Enviar o {aplicativo} para homologação? | Enviado para homologação |
| Homologar | **Homologar** | Homologar o {aplicativo}? | Homologado |
| Suspender | **Suspender** | Suspender o {aplicativo}? | Suspenso |
| Reativar | **Reativar** | Reativar o {aplicativo}? | Reativado |
| Gerar credencial | **Gerar credencial de teste** / **de produção** | Gerar credencial de {ambiente}? | Credencial gerada |
| Trocar segredo | **Trocar segredo** | Trocar o segredo de {ambiente}? | Segredo trocado |
| Revogar segredo | **Revogar** | Revogar este segredo agora? | Segredo revogado |
| Liberar | **Liberar para empresa** | Liberar o {aplicativo} para uma empresa | Liberado |
| Retirar | **Retirar liberação** | Retirar o {aplicativo} de {empresa}? | Retirado |

Todo diálogo com 2FA tem o campo "Código do autenticador" (6 dígitos, `inputmode="numeric"`, `autocomplete="one-time-code"`), como o de "Registrar no Conecta". Código errado mostra a mensagem do servidor e mantém o diálogo aberto com o resto preenchido.

**Propositivo.**
- O cartão Situação mostra **um** próximo passo e, quando ele está bloqueado, o que falta ("Falta gerar a credencial de teste." com o link para a aba).
- Homologado sem credencial de produção: faixa "Falta a credencial de produção." · **Gerar credencial de produção**. Homologado com credencial e sem empresa: "Nenhuma empresa enxerga este aplicativo." · **Liberar para empresa**.
- Depois de gerar ou trocar o segredo, o diálogo oferece **Escrever para o contato técnico** (sem o segredo no e-mail: o segredo é entregue por canal combinado, fora do sistema).
- Segredo anterior ainda valendo: a aba mostra "O segredo anterior vale até dd/mm hh:mm." para o operador avisar o parceiro.
- A lista põe na frente o que pede ação (Suspenso, Em homologação).
- O sistema sugere e o super admin decide: nada com efeito sobre acesso acontece sem confirmação.

## Ajuda
Todas com `modulo: plataforma`, no padrão das demais da plataforma. Sem nome de parceiro e sem segredo de exemplo.
- `Ajuda/plataforma-aplicativos-parceiros.md` (nova): `rota: /plataforma/aplicativos-parceiros`, `padrao: true`. Para que serve, as situações, o que cada coluna diz, o caminho completo (cadastrar → testar → homologar → credencial de produção → liberar para a empresa).
- `Ajuda/plataforma-aplicativos-parceiros-novo.md` (nova): `rota: /plataforma/aplicativos-parceiros/novo`. Cada campo, por que o identificador não muda, por que um escopo não aparece.
- `Ajuda/plataforma-aplicativo-parceiro.md` (nova): `rota: /plataforma/aplicativos-parceiros/$clientId`, `aba:` vazia, `padrao: true`. Situação e mudanças, o que cada troca de campo causa nas empresas conectadas, suspender e reativar (inclusive o prazo de 30 s e o pior caso de 2 min), histórico.
- `Ajuda/plataforma-aplicativo-parceiro-credenciais.md` (nova): mesma rota, `aba: credenciais`. Gerar, o segredo aparece uma vez, trocar com 24 h, revogar em caso de vazamento, o que fazer se o parceiro perdeu o segredo, credencial de teste antes do ambiente de teste.
- `Ajuda/plataforma-aplicativo-parceiro-empresas.md` (nova): mesma rota, `aba: empresas`. Liberar, o módulo da empresa, retirar (encerra a conexão), o que o Proprietário vê.
- `<Dica>` em: `client_id`, "URIs de retorno" ("O endereço exato para onde o ERP devolve a pessoa depois de autorizar. Tem de ser igual, letra por letra."), "Início da conexão", "Exige código de pareamento", "Trocar segredo" ("O anterior continua valendo por 24 horas, para o parceiro trocar sem parar."), "Revogar", "Módulo desligado".
- Ajudas do tenant: em `Ajuda/configuracoes-integracoes-aplicativo.md`, acrescentar "O BemAqui retirou o aplicativo da empresa" às situações. O teste de cobertura da ajuda passa com as três rotas novas.

## Benchmark (piso de mercado)
Sem pesquisa nova: é o que se conhece das plataformas (não conferido nas telas atuais).

| Referência | Como o dono da plataforma administra aplicativos | Piso que isso define |
|---|---|---|
| **Conta Azul** (portal do desenvolvedor) | Aplicativo com `client_id`, segredo e URIs de retorno; homologação antes de publicar | Cadastro com retornos exatos e etapa de homologação |
| **Bling** | Aplicativo com escopos escolhidos, segredo que pode ser gerado de novo, revisão antes de ir para a central | Escopos por aplicativo e novo segredo sem falar com o suporte |
| **Mercado Pago / Stripe** | Credencial de teste e de produção separadas, com prefixo no segredo; troca com convivência; segredo mostrado uma vez | Dois ambientes, prefixo, rotação sem parada |
| **Google / Microsoft (consoles de OAuth)** | Situação de publicação (teste, em verificação, publicado), suspensão pelo provedor, retornos exatos | Ciclo de situação e corte pelo provedor |

**Cumprimos o piso:** retornos exatos em `https`, escopos por aplicativo, credencial de teste e de produção, segredo mostrado uma vez e guardado só como hash, troca com 24 h de convivência, ciclo de homologação, suspensão.
**Acima:** 2FA em cada ação sensível; liberação **por empresa**; revogação imediata do segredo; corte em até 30 s; auditoria de tudo sem segredo; aviso aos Proprietários.
**Abaixo, de propósito:** autocadastro pelo parceiro (API-01), checklist guiado (INT-17), limite de taxa configurável por aplicativo (P2), painel de saúde por aplicativo (INT-15).

## O que muda (arquivos)

**BuildingBlocks**
- `Integration/PartnerApps.cs`: `PartnerAppRules.Validate` (e as regras de nome e de `client_id` reservado); contrato `IPartnerAppTenantOps`.
- `Integration/AppDefinitions.cs`: textos novos em `AppNotificationTexts` (suspenso, reativado, liberação retirada).

**Platform**
- `Domain/PartnerApps.cs`: métodos de domínio (mudar situação, girar e revogar segredo); comentário do logo corrigido (só PNG e JPEG).
- `Application/PartnerApps/`: `PartnerAppAdminService`, `PartnerAppCredentialService`, `PartnerAppReleaseService`, `PartnerAppLifecycle`, modelos, `PartnerAppLogoRules` (assinatura e dimensões), jobs `PartnerAppWithdrawnJob` e `PartnerAppStatusNoticeJob`.
- `Endpoints/PartnerAppEndpoints.cs` e o registro em `PlatformModule.cs`.
- `Infrastructure/PartnerApps/CatalogPartnerAppLogos.cs`: invalidar o cache do logo ao trocar.

**Identity**
- `Application/ConnectedApps/PartnerAppTenantOps.cs` (novo): implementação do contrato.
- `Domain/ConnectedApps.cs`: `AppConnectionReason.ReleaseWithdrawn`.
- `Endpoints/ConnectedAppEndpointsMap.cs`: `AppModuleGate` pelo tipo do id (CA 28); política `partner-app-pages` no grupo `/connected-apps/partners` (CA 27).

**Host**
- `Security/AuthRateLimiting.cs`: `AppRateLimitOptions.PartnerPagesPerMinute` e a política.

**Web (`src/Web/src`)**
- `router.tsx`: três rotas sob `platformRoute`.
- `platform/PlatformLayout.tsx`: item "Aplicativos parceiros".
- `platform/partner-apps/`: `PartnerAppsPage.tsx`, `NewPartnerAppPage.tsx`, `PartnerAppDetailPage.tsx`, `PartnerAppForm.tsx`, `CredentialsTab.tsx`, `ReleasesTab.tsx`, `SecretOnceDialog.tsx`, `StepUpField.tsx`, `partner-app-rules.ts` (`partnerAppStatus`, validação que espelha o servidor) e os testes.
- `pages/settings/integrations/partner-app.ts`: `ReleaseWithdrawn` no `appCardState`.
- `openapi.json` e `api/generated` regerados.

**Ajuda:** os cinco arquivos novos e o ajuste na ajuda do tenant.

**Docs:** adendo na ADR 0058; Change Log desta story; backlog.

**Não muda:** nenhuma migration; `OAuthTokenService`, `AppTokenAuthenticator`, `CatalogPartnerAppCatalog` (só são usados); o Conecta e as telas dele; o contrato `integration-v1`.

## Segurança (resumo para a revisão)
| Risco | Controle | CA |
|---|---|---|
| Rota da plataforma alcançada por host de tenant ou por sessão de tenant | Prefixo `/api/v1/platform` (404 no middleware), política da sessão do super admin, filtro de origem | 25 |
| Sessão do super admin sequestrada (cookie) cria acesso | 2FA de novo, de uso único, por ação, conferido no serviço; bloqueio em 5 erros | 14 |
| Segredo vaza por log, auditoria, cache do navegador ou releitura | Só SHA-256 no banco; segredo uma vez, `no-store`, fora do cache do front; varredura no teste | 12, 23 |
| Segredo vazado no parceiro | Revogar na hora; trocar com 24 h; no máximo dois vivos | 13 |
| Escopo indevido (aprovar, pagar, reservado, módulo proibido) | `IsScopeAllowed` na gravação **e** na carga; recusa a gravação inteira | 6 |
| Roubo do código de autorização por retorno frouxo | `https`, exato, sem curinga, sem fragmento, sem usuário na URL; troca fora de Rascunho com 2FA | 6, 7 |
| SSRF pelos avisos | `OutboundUrlGuard` sem rede privada na gravação, na carga e no envio; hosts derivados no servidor | 6 |
| Nome que imita a primeira parte no consentimento | Nome único e nomes reservados; troca de nome fora de Rascunho com 2FA | 6, 7 |
| Arquivo malicioso como logo | Só PNG e JPEG pela assinatura, 1 MiB, dimensões; servido com `nosniff` e CSP `sandbox` | 8 |
| Aplicativo suspenso continua chamando | Recarga da foto no próprio pedido; pior caso documentado | 19 |
| Conexão antiga volta sozinha ao liberar de novo | Retirar a liberação revoga a conexão | 18 |
| Motivo interno exposto ao cliente | `status_reason` só na plataforma; textos fixos no tenant | 20, 22 |
| Reaproveitar `client_id` | Gatilhos da INT-06b; sem rota de troca nem de exclusão | 9 |
| Enumeração de `client_id` por pessoa de tenant | Gate pelo tipo do id; limite de taxa nas rotas de página | 27, 28 |
| Duas gravações concorrentes | Versão otimista e `UPDATE` condicionado à situação lida | 11 |

## Plano de testes
Sem repetir teste de padrão: as rotas anônimas, a cobertura da ajuda e a arquitetura já são varridas (`EndpointAuthorizationTests`, cobertura da ajuda, `Architecture.Tests`, `PartnerNameRulesTests`). Conferir na implementação como a varredura trata as rotas da plataforma e só então decidir se o teste do CA 25 é necessário por rota ou se uma linha na varredura basta.

**Integração (Testcontainers; rodar `--filter-class "*PartnerApp*"`):**
- Cadastro: cria em Rascunho; recusa cada regra do CA 6 (um caso por regra, em teste parametrizado), inclusive escopo `*.approve`, `finance.pay`, de módulo proibido e fora do contrato; nome que imita a primeira parte; `client_id` reservado e repetido.
- O que `Validate` aceita, a carga carrega sem problema: cria pela rota, recarrega a foto e confere a definição.
- Situação: todas as mudanças permitidas e uma recusada por origem; concorrência (CA 11); descartar Rascunho nunca promovido passa e Rascunho que já voltou falha.
- Credencial: gerar devolve o segredo uma vez e o banco só tem o hash; o segredo de produção autentica no `/oauth/token` de um tenant liberado; trocar mantém o anterior por 24 h (relógio falso) e depois ele falha; terceira troca revoga o mais antigo; revogar para na hora; produção fora de Homologado responde 409; credencial de teste não autentica.
- 2FA: cada ação da lista do CA 14 sem código, com código errado e com código repetido não muda nada; a varredura das rotas de escrita.
- Liberação: Homologado libera e a empresa passa a ver na lista de Aplicativos; fora de Homologado responde 409; retirar encerra a conexão (job), revoga os tokens, notifica e **não** volta ao liberar de novo; job repetido não faz nada a mais; liberar de novo antes do job ainda revoga a antiga.
- Suspensão: os dois testes do CA 19; avisos retidos; reativar solta e a conexão segue a mesma; notificação sem o motivo (CA 20).
- Auditoria e log sem segredo nem hash (CA 23).
- Host: 404 em host de tenant e 401 sem sessão (CA 25).
- Gate do `/oauth/*` com o módulo desligado (CA 28) e 429 nas rotas de página (CA 27).
- Logo: PNG e JPEG passam; SVG, GIF, arquivo com assinatura trocada, acima de 1 MiB e acima das dimensões são recusados; o logo trocado aparece para o tenant depois do cache.

**Unidade:**
- `PartnerAppLifecycle.CanMove` e `CanRelease` (tabela inteira).
- `PartnerAppRules.Validate` contra `Load` (propriedade: aceito por um, limpo no outro).
- Formato e prefixo do segredo; SHA-256 em hexadecimal aceito por `OAuthRules.SecretMatches`.
- `PartnerAppLogoRules`: assinatura e dimensões.

**Vitest:**
- `partnerAppStatus`: as cinco situações.
- Lista: carregando, vazio, vazio do filtro, erro, linha suspensa com faixa.
- Formulário: sugestão do `client_id`, mensagens por campo, escopo proibido não aparece.
- Detalhe: próximo passo por situação e o que falta; diálogo do segredo (não fecha sem a caixa, some ao fechar, não fica no cache); diálogos com 2FA (erro mantém o diálogo); aba Empresas com módulo desligado.
- `appCardState` com `ReleaseWithdrawn`.

**Sem E2E** (por feature: fica na INT-99). Sem teste de carga.

## Decisões técnicas tomadas (opção mais segura; a revisão pode rever)

| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| T1 | Como pedir o "2FA de novo" | `VerifyStepUpAsync` com o código no corpo, por ação | É o mecanismo da plataforma (INT-05). O filtro `RequireRecentTwoFactor` é do JWT de tenant. Código de uso único também evita clique duplo |
| T2 | Onde validar | `PartnerAppRules.Validate`, com as funções da carga | Uma regra só para gravar e para carregar; a carga segue como segunda barreira |
| T3 | Suspensão em até 30 s | Recarregar a foto no próprio pedido e devolver `applied`; `NOTIFY` e 30 s nos demais processos | Não cria mecanismo novo; o corte já é lido a cada requisição |
| T4 | "Última chamada" e conexão por empresa | Leitura sob demanda nos tenants liberados (contrato `IPartnerAppTenantOps`), em paralelo limitado, com cache de 5 min e tolerância a falha | Sem migration e sem gravação no catálogo no caminho quente da API. Alternativa: coluna `last_call_at` em `tenant_partner_apps` (migration aditiva e escrita entre bancos) |
| T5 | Sem migration | Usar o esquema da INT-06a-2 como está | Foi desenhado para isso (CA 1 dela) |
| T6 | Hosts dos avisos | O servidor grava só o host da URL | Menos um campo para errar; lista livre de hosts é superfície de SSRF |
| T7 | Formato do segredo | 256 bits, base64url, prefixo por ambiente | Entropia suficiente para SHA-256 sem sal; prefixo ajuda varredura e evita troca de ambiente |
| T8 | Identificador na URL da plataforma | `client_id` | É imutável e é o que o operador conhece |
| T9 | Concorrência | Versão otimista (`updated_at`) | Dois operadores não se sobrescrevem em silêncio |
| T10 | Gate do `/oauth/*` (ponto aberto da INT-06b) | Resolver aqui, pelo tipo do id (CA 28) | A enumeração só passa a ter valor quando existe cadastro real, que nasce nesta story; a mudança é pequena e tem teste |
| T11 | Limite de taxa (B4) | Política por usuário nas rotas de página do parceiro (CA 27) | Era o que a revisão pediu; o `/oauth/token` e a API já têm limite por cliente, por IP e por conexão |

## Decisões a confirmar pelo PO

| # | Dúvida | Recomendação | Se o PO decidir o contrário |
|---|---|---|---|
| **P1** | Retirar a liberação de uma empresa revoga a conexão dela? | **Sim** (CA 18). Hoje o token só para de valer e a conexão antiga **volta sozinha** se liberar de novo, sem novo consentimento | Sem revogar: tirar o job e manter o comportamento de hoje, com o risco escrito na ajuda |
| **P2** | Limite de taxa por aplicativo (somando as empresas) e configurável por aplicativo | **Não agora.** Valem os parâmetros de plataforma (`Integrations:AppRateLimit`), por conexão e por cliente. Limite por aplicativo entra com a saúde (INT-15), se algum parceiro pedir | Coluna nova no catálogo (migration aditiva) e campo na tela |
| **P3** | Pior caso da suspensão: 2 min quando um processo não lê o catálogo | **Manter os 2 min** e escrever na ajuda. Baixar para 30 s faz todo parceiro cair a cada soluço do banco de catálogo | Trocar `StaleGrace` para 30 s (só configuração) |
| **P4** | De quais situações se pode suspender | **Só de Homologado.** Em teste e Em homologação voltam para Rascunho (que também corta). Assim "Reativar" sempre volta a Homologado, sem coluna nova | Guardar a situação anterior (migration aditiva) |
| **P5** | Homologar antes do checklist (INT-17) | **Confirmação do super admin com 2FA e observação obrigatória**; o checklist guiado entra depois, sem mudar o que foi homologado | Bloquear "Homologar" até a INT-17 (o M1 fica sem credencial de produção) |
| **P6** | Liberar o aplicativo liga o módulo `partner_apps` da empresa? | **Não.** A tela avisa e leva à aba Módulos (CA 17). Liberar módulo é decisão comercial separada (ADR 0046) | Caixa "Liberar também o módulo" no diálogo |
| **P7** | Logo | **Só PNG e JPEG**, 1 MiB, 1024 × 1024, sem SVG | Sanitização de SVG (biblioteca nova e revisão de segurança própria) |
| **P8** | Textos dos avisos aos Proprietários (CA 22) e quem recebe | Os três textos da tabela, só para empresa com conexão viva | Ajustar os textos |
| **P9** | Avisar o parceiro por e-mail automático (suspensão, troca de segredo) | **Não nesta story**: link `mailto:` para o contato técnico. E-mail automático pede modelo, fila e termo de parceiro | Story própria |
| **P10** | Nomes reservados e nome único | **Sim** (CA 6): o nome aparece no consentimento | Tirar a regra |
| **P11** | Um só super admin cadastra, homologa e gera a credencial de produção | **Aceitar agora** (a equipe da plataforma é pequena), com 2FA e auditoria. Aprovação por segunda pessoa fica com os itens de segurança adiados | Exigir segundo super admin para Homologar e para credencial de produção |

## Pontos abertos
- **O1 — `app.disconnected` na retirada da liberação.** O aviso é publicado, mas a entrega a aplicativo sem liberação é pulada (INT-06a-2, correção M3). O parceiro percebe pelo 401. Decidir na INT-15 ou INT-16 se esse aviso passa a ser entregue mesmo sem liberação.
- **O2 — troca da URL de avisos.** Conexão existente continua no endereço antigo. Conferir na revisão de segurança se a entrega valida o host atual da definição; propagar a troca para as inscrições existentes fica para a INT-15 ("Trocar segredo" e endereço por aplicativo).
- **O3 — empresa de teste.** `CanRelease` e a credencial de teste ficam prontos e inertes; a INT-12 liga os dois.
- **O4 — vários processos.** O `applied: true` do CA 19 vale para o processo que atendeu o pedido. Com mais de um processo da API, os outros dependem do `NOTIFY` ou dos 30 s.

## Fora do escopo
- Autocadastro pelo parceiro e cadastro pelo Proprietário (API-01).
- Checklist de homologação guiado (INT-17) e documentação pública (INT-16).
- Empresa de teste, dados de exemplo, credencial de teste valendo e chip "Em teste" no tenant (INT-12).
- Saúde por aplicativo, "Enviar teste", troca do segredo dos avisos e propagação da URL de avisos (INT-15).
- Cobrança do parceiro, termo de parceiro e e-mail automático ao contato técnico.
- Limite de taxa por aplicativo e configurável (P2).
- Aprovação por segunda pessoa (P11).
- E2E (INT-99).

## Change Log
- 03/12/2026: **criada (Rascunho, aguardando revisão)**, a partir do backlog (CA 1 a 8), da ADR 0058 e do código entregue pela INT-06a-2 e pela INT-06b (main 0cf6b89b).
  - **Conferência com o código:** o esquema do catálogo já cobre tudo (sem migration); o 2FA da plataforma é o `VerifyStepUpAsync`, e não o `RequireRecentTwoFactor`; a "última chamada" não está no catálogo; a URL de avisos é gravada na inscrição ao conectar; os 2 min da foto só valem com o catálogo ilegível.
  - **Herdados resolvidos aqui:** retirar a liberação revoga a conexão (P1, a confirmar); limite de taxa nas rotas de página do parceiro (B4); suspensão aplicada no próprio pedido com o pior caso documentado; gate do `/oauth/*` sem diferença entre `client_id` conhecido e desconhecido com o módulo desligado.
  - **Acrescentado ao backlog:** mudanças de situação fechadas numa tabela; revogar segredo na hora; no máximo dois segredos vivos; descartar rascunho; histórico; concorrência; regra de nome; cinco arquivos de ajuda (uma por tela e por aba).
