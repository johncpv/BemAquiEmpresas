# INT-11 — Cadastro de aplicativo parceiro na plataforma

| Campo | Valor |
|---|---|
| ID | INT-11 |
| Título | Plataforma → Aplicativos parceiros: o super admin cadastra o aplicativo, define retornos, avisos e escopos, conduz a situação (Rascunho, Em teste, Em homologação, Homologado, Suspenso), gera e troca a credencial de teste e de produção e libera o aplicativo para cada empresa |
| Tamanho | M |
| Status | Em revisão (implementada em 03/12/2026) |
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
| "Última chamada" está no catálogo | `LastUsedAt` fica em `identity.app_connections`, no banco de **cada tenant**, e é aproximado (gravado no máximo uma vez por `AppConnection.TouchInterval`) | Sai da lista; aparece só no detalhe, na aba Empresas, lida sob demanda com limites (CA 3 e T4) |
| "Credencial de teste só libera para tenant de teste" já pode ser cumprida | Não existe tenant de teste até a INT-12, e `AcceptedSecrets` recusa credencial de teste | A regra nasce numa função só, com "empresa de teste = nenhuma" até a INT-12 (CA 16) |
| O logo pode ser SVG sanitizado (comentário em `PartnerApp.Logo`) | A INT-06b só serve PNG e JPEG | Só PNG e JPEG no envio (CA 8); o comentário é corrigido |
| A URL de avisos é lida da definição a cada envio | A inscrição grava a URL **ao conectar** (`OutboundSubscription.Create`); `OutboundWebhookDelivery.SendAsync` envia para `subscription.Url` e `SkipReasonAsync` **não confere o host atual** da definição | A entrega passa a conferir o host atual e **retém** o aviso quando ele mudou (CA 7, decisão P13) |
| `app.disconnected` não chega a aplicativo sem liberação | `SkipReasonAsync` devolve "entregar" para `app.disconnected` **antes** de qualquer conferência (inscrição, situação, liberação) | O aviso sai na retirada da liberação; o ponto O1 foi reescrito |
| O 2FA pode ser conferido dentro da transação da mudança | `VerifyStepUpAsync` chama `SaveChanges` no mesmo `CatalogDbContext` (auditoria do acerto e do erro, contador de falhas) | O 2FA é conferido **fora** de transação e antes de qualquer entidade ser alterada (CA 14) |
| Um `TenantJob` sempre roda | `TenantJob.ExecuteAsync` pula tenant que não está Ativo, sem nova tentativa (só chama `OnSkippedAsync`) | A retirada revoga dentro do pedido; o job é a segunda tentativa e revoga também no `OnSkippedAsync` (CA 18) |

## Glossário
- **Super admin:** administrador da plataforma (`catalog.platform_admins`, FND-13). Não é usuário de tenant.
- **Credencial:** `client_id` + segredo, de **teste** ou de **produção**. O `client_id` é o mesmo nos dois ambientes; o segredo é um por ambiente.
- **Segredo vivo:** hash sem `revoked_at` e com `expires_at` nulo ou no futuro.
- **Liberado para a empresa:** linha em `catalog.tenant_partner_apps`.
- **Campo de segurança:** `redirect_uris`, `start_url`, `webhook_url`, `allowed_scopes`, `event_types`, `requires_pairing` e o **nome** (o nome aparece no consentimento do Proprietário).

## Critérios de aceite

### Lista
1. **Dado** o super admin com sessão no host da plataforma, **quando** abre **Plataforma → Aplicativos parceiros** (`/plataforma/aplicativos-parceiros`, item novo no menu do `PlatformLayout`, entre "Tenants" e "Conecta"), **então** vê uma tabela com: nome (com o logo ou as iniciais), `client_id`, chip de situação e **empresas liberadas** (quantidade, contada no catálogo). A lista é paginada e **a ordenação é do servidor**: Suspenso e Em homologação primeiro (pedem ação), depois por nome; a tela não reordena. Busca por nome ou `client_id` e filtro por situação, os dois no servidor. A "última chamada" **não** está na lista: fica no detalhe (CA 3).
2. **Dado** os chips de situação (função única `partnerAppStatus`, usada na lista e no detalhe), **então**:

   | Situação (`status`) | Chip (tom) |
   |---|---|
   | `Draft` | **Rascunho** (neutro) |
   | `Testing` | **Em teste** (informativo) |
   | `Certifying` | **Em homologação** (alerta) |
   | `Homologated` | **Homologado** (ok) |
   | `Suspended` | **Suspenso** (crítico, com faixa lateral vermelha na linha) |

3. **Dado** a aba **Empresas** do detalhe, **quando** abre, **então** mostra, por empresa liberada, a conexão e o **último uso**, e, no topo, a "Última chamada" do aplicativo (o maior valor). A leitura é sob demanda, pelo contrato `IPartnerAppTenantOps.UsageAsync`, com limites fixos: **no máximo 4 empresas em paralelo**, **2 s por empresa**, **5 s no total**, **cache de 5 min por `clientId`**; empresa que não está Ativa ou com esquema desatualizado (`SchemaVersion` abaixo da atual) é **pulada** sem abrir conexão. Empresa pulada, lenta ou com erro mostra "indisponível" na linha, e a aba nunca falha por isso. O valor é **aproximado** (o `LastUsedAt` é gravado no máximo uma vez por `AppConnection.TouchInterval`), dito por `<Dica texto="Atualizado no máximo uma vez por minuto por empresa. Serve para saber se o aplicativo está em uso, não para auditoria." />`.
4. **Dado** os estados da lista, **então**: **carregando** (linhas esqueleto); **vazio** ("Nenhum aplicativo parceiro cadastrado." · "Cadastre o aplicativo de um parceiro para ele poder conectar às empresas." · botão **Novo aplicativo**); **vazio do filtro** ("Nenhum aplicativo com esse filtro." · **Limpar filtro**); **erro** ("Não foi possível carregar os aplicativos." · **Tentar de novo**).

### Novo aplicativo e cadastro
5. **Dado** "Novo aplicativo", **quando** informo **nome**, **`client_id`**, **descrição**, **contato técnico** (nome e e-mail obrigatórios, telefone opcional), **início da conexão** (`start_url`), **URIs de retorno**, **URL de avisos** (opcional), **exige código de pareamento** (não, por padrão), **escopos permitidos** e **tipos de aviso**, **então** o aplicativo nasce em **Rascunho**, sem credencial e sem empresa liberada, e a tela abre o detalhe com o próximo passo **Liberar para teste**. O `client_id` vem **sugerido** a partir do nome (minúsculas, sem acento, com hífen) e pode ser trocado **só nesta tela**: depois de criado, aparece somente leitura, com `<Dica texto="O identificador não muda depois de criado. O parceiro o usa em toda chamada." />`.
6. **[Segurança]** **Dado** a gravação (criar ou alterar), **quando** qualquer regra abaixo falha, **então** a API responde **422** com a mensagem do campo em português e **nada é gravado**. As regras são conferidas **no servidor**, pela função nova `PartnerAppRules.Validate` (mesmas funções da carga; a tela só antecipa a mensagem):

   | Campo | Regra |
   |---|---|
   | `client_id` | `^[a-z0-9][a-z0-9._-]{2,39}$`; único; diferente do `client_id` do Conecta; não começa por `conecta`, `bemaqui`, `teste-` nem `outro-` |
   | Nome | 2 a 100 caracteres depois de normalizar em NFKC e aparar; **só letras latinas (com acento), dígitos, espaço e pontuação básica** (`. , - & ( ) ' /`), sem caractere de controle, invisível ou de outro alfabeto (nada de letra parecida de outro alfabeto); **único** sem diferenciar maiúsculas, acentos e espaços; não pode ser nem conter "Conecta" ou "BemAqui" (o nome aparece no consentimento). A unicidade é conferida **dentro da transação, com trava consultiva** (`pg_advisory_xact_lock` numa chave fixa do cadastro de aplicativos), para duas gravações ao mesmo tempo não criarem dois nomes iguais (índice único sobre o nome normalizado pediria migration) |
   | Descrição | até 500 caracteres, texto puro |
   | Contato técnico | nome até 120; e-mail válido até 320; telefone até 32 |
   | Início da conexão | obrigatório, URL absoluta `https`, sem usuário e senha na URL, até 500 |
   | URIs de retorno | de 1 a 10; cada uma absoluta, `https`, sem fragmento (`#`), sem curinga (`*`), sem usuário e senha, até 500; sem repetição. São comparadas caractere a caractere no consentimento |
   | URL de avisos | vazia, ou `https` aprovada pelo `OutboundUrlGuard` sem rede privada (`PartnerAppRules.WebhookProblem`). **Recusa também** o host da plataforma (`Platform:Host`) e qualquer host de `catalog.tenant_domains` (o ERP nunca manda aviso para si mesmo nem para uma empresa). O servidor grava `webhook_allowed_hosts` com **só o host dessa URL**; a tela não pede a lista |
   | Escopos permitidos | pelo menos um; todos passam em `PartnerAppRules.IsScopeAllowed` (do contrato `partner-finance-v1`, do `ModuleCatalog`, nunca concedidos de fora e fora dos módulos proibidos). **Escopo recusado derruba a gravação inteira**, com o código do escopo na mensagem: "O escopo {código} não pode ser dado a aplicativo parceiro." |
   | Tipos de aviso | cada um do `OutboundWebhookCatalog`, permitido a parceiro (`IsEventAllowed` e `IsPartnerEventScope`) **e** com o escopo dele entre os permitidos do aplicativo; sem URL de avisos, a lista tem de estar vazia |

   A tela monta os escopos e os tipos de aviso a partir de `GET /platform/partner-apps/options` (só o que é permitido a parceiro, com o texto em português de `ConnectedAppScopes.Texts`), em caixas de marcar agrupadas por módulo: um escopo proibido **não aparece na tela** e **é recusado na API** se vier à mão.
7. **[Segurança]** **Dado** um aplicativo que **já saiu de Rascunho alguma vez** (`status_changed_at` não nulo, **mesmo que tenha voltado a Rascunho**), **quando** altero qualquer campo ou o logo, **então** a gravação exige o **2FA de novo** (CA 14) e a auditoria grava o antes e o depois de cada campo. Só o Rascunho **nunca promovido** altera sem 2FA. Efeitos de cada troca, ditos na própria tela antes de salvar:
   - **tirar um escopo ou um tipo de aviso** vale **na chamada e no aviso seguintes**: na API, pela regra de hoje (INT-06a-2 CA 15); nos avisos, `OutboundWebhookDelivery.SkipReasonAsync` passa a **pular** o aviso cujo escopo (`evt.Scope`) não está nos `AllowedScopes` atuais do aplicativo ou cujo tipo saiu de `DefaultEventTypes` (hoje só a concessão da conexão é conferida). Vale só para parceiro; o Conecta não muda;
   - **acrescentar um escopo** não muda conexão existente: o Proprietário vê "pode ganhar" e autoriza de novo (INT-06b CA 15);
   - **trocar a URL de avisos** (decisão P13): a inscrição de cada conexão guarda o endereço de quando conectou. Antes de enviar, a entrega passa a conferir se o host de `subscription.Url` está em `AllowedWebhookHosts()` **atual** da definição; se não está, a entrega fica **retida** (`Held`) com o motivo "Endereço de avisos mudou: autorize de novo", **nada é enviado ao endereço antigo** e os Proprietários são avisados uma vez por conexão (CA 22). A conferência vale também para `app.disconnected` (que, nesse caso, é pulado). Autorizar de novo cria a inscrição no endereço novo; o que ficou retido na inscrição antiga não é reenviado sozinho. A tela avisa antes de salvar: "As empresas já conectadas param de receber avisos até autorizarem de novo. Nada é enviado ao endereço antigo.";
   - **tirar uma URI de retorno** recusa, a partir daí, o consentimento que a use;
   - **trocar o nome** de um aplicativo Homologado (decisão P12): além do 2FA, os Proprietários das empresas com conexão não revogada são avisados (CA 22), porque é o nome que eles viram ao autorizar.
8. **[Segurança]** **Dado** o envio do logo (`PUT /platform/partner-apps/{clientId}/logo`, `multipart/form-data`, com `RequestSizeLimit` de **1,1 MiB** na rota, para o servidor nem ler corpo maior), **quando** o arquivo não é **PNG ou JPEG** de até **1 MiB** e até **1024 × 1024 px**, **então** responde 422 "Envie um PNG ou JPEG de até 1 MB e 1024 × 1024 px." O tipo é decidido pela **assinatura do arquivo** (os primeiros bytes) e pelas dimensões lidas do cabeçalho (IHDR do PNG, SOF do JPEG), nunca pelo `Content-Type` nem pela extensão; o `logo_content_type` gravado é o detectado. São recusados também: **bytes depois do fim da imagem** (depois do bloco `IEND` do PNG ou do marcador final `FFD9` do JPEG), **PNG animado** (bloco `acTL`, mais de um quadro), **SVG, GIF e WebP**. Remover é `POST …/logo/remove` (e não `DELETE` com corpo, porque pode levar o `totpCode`). Enviar e remover usam a ação de 2FA `partner_app.logo` quando o CA 7 exige. A pré-visualização na plataforma vem de `GET …/logo`, com os mesmos cabeçalhos da INT-06b CA 5 (`nosniff`, `Content-Security-Policy: default-src 'none'; sandbox`, `Cache-Control: private, no-store`).
9. **Dado** um Rascunho que **nunca saiu de Rascunho**, **quando** clico **Descartar rascunho** e confirmo, **então** a linha é apagada (o gatilho do catálogo permite só esse caso) e a auditoria guarda o registro. Em qualquer outra situação **não existe botão de excluir** e a rota responde 409 `partner_app_not_deletable` ("Aplicativo parceiro não é apagado. Suspenda o aplicativo."). Não há tela nem rota para trocar o `client_id`.

### Situação
10. **Dado** o cartão **Situação** do detalhe, **então** ele mostra a situação atual, desde quando, quem mudou, o motivo (quando houver) e **um** botão primário, o do próximo passo. As mudanças permitidas (função única `PartnerAppLifecycle.CanMove`, conferida no servidor) são:

    | De | Para | Botão | Exige |
    |---|---|---|---|
    | Rascunho | Em teste | **Liberar para teste** | cadastro válido (CA 6) |
    | Em teste | Em homologação | **Enviar para homologação** | credencial de teste viva |
    | Em homologação | Homologado | **Homologar** | 2FA e observação (o que foi conferido), obrigatória |
    | Em homologação | Em teste | **Voltar para teste** | motivo |
    | Em teste, Em homologação | Rascunho | **Voltar para rascunho** | **2FA** e motivo |
    | Homologado | Suspenso | **Suspender** | 2FA e motivo (CA 19) |
    | Suspenso | Homologado | **Reativar** | 2FA e motivo (CA 21) |

    Qualquer outra mudança responde 409 `partner_app_invalid_transition`. Voltar para Rascunho **não** devolve o direito de excluir **nem** o de alterar sem 2FA (o `status_changed_at` já foi gravado pelo banco; CA 7). O checklist de homologação é da INT-17: aqui "Homologar" é a confirmação do super admin, com a observação na auditoria. **Isso contraria a letra da ADR 0058 §2** ("credencial de produção só depois do checklist aprovado"): depende da decisão P14 e, se confirmada, entra no adendo da ADR.
11. **Dado** duas pessoas (ou duas abas) mudando o mesmo aplicativo, **quando** a segunda grava sobre uma versão antiga, **então** responde 409 `partner_app_changed` ("O aplicativo foi alterado por outra pessoa. Recarregue e tente de novo."). A versão é o **`xmin` da linha** (token de concorrência do EF Core com Npgsql, `IsRowVersion`; coluna de sistema, sem migration), devolvido no detalhe e enviado de volta em toda escrita. **Não** se usa o `updated_at` (o relógio da aplicação pode repetir ou voltar). A mudança de situação confere, além da versão, a situação lida.

### Credencial
12. **[Segurança]** **Dado** a aba **Credenciais**, **quando** clico **Gerar credencial de teste** (situação Em teste, Em homologação ou Homologado) ou **Gerar credencial de produção** (**só em Homologado**) e confirmo com o **2FA de novo**, **então**:
    - o servidor gera o segredo com `RandomNumberGenerator` (32 bytes, 256 bits), em base64url, com o prefixo `bqa_test_` ou `bqa_live_` (para ser achado por varredura de segredo e para ninguém trocar um ambiente pelo outro);
    - o banco guarda **só o SHA-256** em hexadecimal (o formato que `OAuthRules.SecretMatches` confere), o ambiente, quem gerou e quando;
    - a resposta traz o segredo **uma vez**, com `Cache-Control: no-store`; nenhuma outra rota o devolve, nem o hash;
    - a tela mostra o diálogo "Guarde o segredo agora" com o `client_id`, o segredo, **Copiar**, o texto "Ele não aparece de novo. Se perder, troque o segredo." e a caixa "Guardei o segredo", sem a qual o diálogo não fecha. O valor fica só no estado do diálogo e some ao fechar: nunca no `QueryCache` **nem no `MutationCache`** do TanStack Query, no `localStorage`, na URL nem em log. Para isso, a tela chama a **função gerada pelo Orval direto, sem `useMutation`**; se a implementação preferir o `useMutation`, ele leva `gcTime: 0` e `reset()` ao fechar o diálogo. Um teste de Vitest gera o segredo, fecha o diálogo e confere que nem `getMutationCache()` nem `getQueryCache()` guardam o valor.
    **"Gerar" só passa quando o ambiente não tem segredo vivo, e quem decide é o servidor:** dentro da transação, o serviço trava a linha do aplicativo (`SELECT … FOR UPDATE` em `catalog.partner_apps`), confere a situação e os segredos vivos e só então insere; com segredo vivo responde 409 `partner_app_credential_exists` (a tela mostra **Trocar segredo**). Fora das situações acima, 409 `partner_app_credential_not_allowed`. Duas chamadas ao mesmo tempo nunca deixam dois segredos "primeiros".
13. **[Segurança]** **Dado** "Trocar segredo" (por ambiente), **quando** confirmo com 2FA, **então** nasce um segredo novo (CA 12) e o anterior ganha `expires_at = agora + 24 h` (`PartnerAppSecret.RotationOverlap`); passado o prazo, ele deixa de autenticar (a conferência é feita na hora, INT-06a-2 CA 10). Regras, todas no servidor e com a mesma trava da linha do aplicativo (`FOR UPDATE`):
    - **Trocar** vale em **Em teste, Em homologação, Homologado e Suspenso** (trocar durante a suspensão é o caminho normal depois de um vazamento); a de produção continua exigindo que já exista credencial de produção;
    - um ambiente tem **no máximo dois** segredos vivos: trocar de novo dentro das 24 h **revoga na hora** o mais antigo, e a tela avisa antes ("O segredo anterior ao atual para de valer agora.");
    - **Revogar** (2FA e motivo) vale em **qualquer situação**, inclusive Rascunho e Suspenso: para na hora, sem sobreposição. A rota é `POST …/credentials/{secretId:guid}/revoke` e o serviço confere que o segredo **é daquele aplicativo**: `secretId` de outro aplicativo, inexistente ou já revogado responde **404**, igual;
    - depois do commit de **Trocar** e de **Revogar**, o serviço chama `IPartnerAppCatalog.RefreshAsync()` e devolve `applied` (mesma regra do CA 19): o segredo revogado para de autenticar neste processo na hora, sem esperar os 30 s;
    - **o que revogar não faz:** os *access tokens* já emitidos continuam valendo até vencer, e a renovação com o segredo novo segue normal. A tela e a ajuda dizem: "Revogar o segredo impede novas autenticações com ele. Para cortar também os acessos já emitidos, suspenda o aplicativo." Em caso de vazamento, o diálogo de Revogar oferece **Suspender também**.
    A aba lista, por ambiente, cada segredo com "criado em", "por", "vale até" e a situação (**Ativo**, **Vale até dd/mm hh:mm**, **Revogado**, **Vencido**), identificado só pelos **4 últimos caracteres do id da linha** (nunca por pedaço do segredo ou do hash).
14. **[Segurança]** **Dado** uma ação marcada com 2FA (alterar e mexer no logo depois de qualquer mudança de situação, Voltar para rascunho, Homologar, Suspender, Reativar, gerar, trocar e revogar segredo, liberar e retirar empresa), **quando** o pedido chega sem `totpCode` válido, **então** nada é feito e a resposta é a do `VerifyStepUpAsync` (`auth.2fa_invalid_code`, `auth.2fa_locked` ou 403 "Entre de novo na plataforma."). A ordem dentro do serviço é fixa, igual à de `ConectaRegistrationService.RevokeAsync`:
    1. valida o pedido e **só lê** as pré-condições (aplicativo existe, versão, mudança permitida, regras do CA 6), **sem alterar nenhuma entidade rastreada** pelo `CatalogDbContext`;
    2. chama `VerifyStepUpAsync` **fora de transação**. Ele grava no mesmo contexto (auditoria do acerto, `StepUpRejected` ou `StepUpLocked` no erro, contador de falhas e `TotpLastStep`) com `SaveChanges`: se alguma entidade do aplicativo já estivesse alterada, seria gravada junto, **inclusive com o código errado**; e se houvesse transação aberta, um *rollback* apagaria a contagem da falha;
    3. só então abre a transação da mudança com a auditoria dela (CA 23), relendo com trava o que precisa (CA 12 e 13).
    Nomes das ações: `partner_app.update`, `.logo`, `.to_draft`, `.homologate`, `.suspend`, `.reactivate`, `.credential.generate`, `.credential.rotate`, `.credential.revoke`, `.release`, `.withdraw`. O código vale uma vez: um clique duplo não gera dois segredos. **Testes:** para cada ação, código errado → **nada do aplicativo muda** (linha, segredos, liberações e auditoria do aplicativo iguais) **e o contador de falhas do super admin sobe**, com a linha `StepUpRejected` gravada; 5 erros bloqueiam. Um teste de varredura lista as rotas de escrita de `/platform/partner-apps` e falha se alguma fora da lista "sem 2FA" (criar; alterar, logo e descartar de **Rascunho nunca promovido**; Liberar para teste; Enviar para homologação; Voltar para teste) não pedir o código.
15. **Dado** a credencial de teste, **quando** é gerada nesta story, **então** ela fica guardada e **não autentica em lugar nenhum** até a INT-12 (regra de hoje do `AcceptedSecrets`); a aba diz: "A credencial de teste passa a valer quando o ambiente de teste estiver disponível."

### Liberação por empresa
16. **[Segurança]** **Dado** a aba **Empresas**, **quando** clico **Liberar para empresa**, procuro o tenant (busca de `GET /platform/tenants`, só tenants ativos) e confirmo com 2FA, **então** nasce a linha em `tenant_partner_apps` e, **depois do commit**, o serviço chama `ITenantResolver.Invalidate()` (além do `NOTIFY`), para a liberação valer neste processo na requisição seguinte (INT-06a-2 CA 9); se estiver Homologado, o aplicativo aparece em Configurações → Integrações → Aplicativos dela. A regra de quem pode ser liberado é uma função só, `PartnerAppLifecycle.CanRelease(situação, empresaDeTeste)`:
    - **empresa real:** só aplicativo **Homologado**;
    - **empresa de teste:** aplicativo Em teste, Em homologação ou Homologado. Até a INT-12 não existe empresa de teste, então `empresaDeTeste` é sempre falso e a tela diz, para aplicativo fora de Homologado: "Só um aplicativo homologado pode ser liberado para uma empresa. A empresa de teste chega com o ambiente de teste."
    Liberar duas vezes a mesma empresa responde 409 `partner_app_already_released`. Aplicativo Suspenso não ganha empresa nova. **Enquanto a retirada anterior daquela empresa não foi confirmada** (CA 18), liberar de novo responde 409 `partner_app_withdrawal_pending` ("A retirada anterior ainda não terminou nesta empresa. Tente de novo em instantes."). **Limite desta story:** este CA cuida de **quem enxerga** o aplicativo; a regra da ADR 0058 §18 ("credencial de teste só conecta em tenant de teste; a de produção, só em tenant real") é de **autenticação** e só é cumprida na INT-12.
17. **Dado** a empresa escolhida **sem o módulo `partner_apps` liberado**, **quando** o diálogo abre, **então** mostra o alerta "Esta empresa não tem o módulo Aplicativos parceiros. O aplicativo só aparece para ela depois de liberar o módulo." com o link **Abrir módulos da empresa** (`/plataforma/tenants/{key}?aba=modulos`). A liberação do aplicativo **não** liga o módulo sozinha (P6). A tabela da aba mostra, por empresa: nome, liberado em, por quem, módulo ("Liberado" ou "Módulo desligado", em alerta), conexão ("Conectado", "Não conectado", "Precisa autorizar de novo") e último uso.
18. **[Segurança]** **Dado** **Retirar liberação** de uma empresa, **quando** confirmo com 2FA e motivo ("Retirar o {aplicativo} de {empresa}?" · "A conexão desta empresa é encerrada agora e não volta sozinha: se liberar de novo, o Proprietário terá de conectar outra vez." · verbo **Retirar**, confirmação **"Retirado"**), **então** (decisão P1, a confirmar):
    - **no próprio pedido**, depois do 2FA: a linha de `tenant_partner_apps` é apagada com a auditoria `PartnerAppReleaseWithdrawn` (uma transação do catálogo), o serviço chama `ITenantResolver.Invalidate()` e, em seguida, **revoga dentro do pedido**, no escopo do tenant, por `IPartnerAppTenantOps.RevokeForWithdrawalAsync(clientId, withdrawnAt)`. Deu certo: grava `PartnerAppWithdrawalConfirmed` no catálogo e responde 204 com `revoked: true`. Falhou (banco do tenant fora do ar, tempo esgotado): o acesso **já está cortado** pela falta da liberação (401 `invalid_token` na API e `invalid_client` no `/oauth/token`), a resposta leva `revoked: false`, a tela diz "Liberação retirada. O encerramento da conexão será concluído em instantes." e o job assume;
    - o job do Hangfire **com `tenantId`** (`PartnerAppWithdrawnJob`, argumentos: só `clientId` e o instante da retirada) é **sempre** enfileirado, como segunda tentativa: é idempotente, relança o erro para o Hangfire tentar de novo e, ao terminar, grava a confirmação se ela ainda não existe. Como o `TenantJob` **pula tenant que não está Ativo sem nova tentativa**, o job sobrescreve `OnSkippedAsync` e **revoga do mesmo jeito** com a empresa suspensa ou em outra situação (revogar só reduz acesso);
    - `RevokeForWithdrawalAsync` faz, numa **transação explícita** do banco do tenant (o `AppConnectionLifecycle.RevokeAsync` revoga os tokens com `ExecuteUpdateAsync`, que não entra no `SaveChanges`): revoga toda conexão não revogada do aplicativo **criada até o instante da retirada**, com os tokens; **invalida os códigos de autorização e as intenções de conexão pendentes** daquele aplicativo no tenant (senão um consentimento em andamento viraria conexão depois de liberar de novo); usa o motivo novo `AppConnectionReason.ReleaseWithdrawn` e o texto "Desconectada: o BemAqui retirou este aplicativo da empresa."; chama o `RevokeAsync` com **`notifyOwners: false`** e manda **só** a notificação do CA 22 (uma, e não duas); audita no tenant com a origem "Plataforma", **sem o motivo** escrito pelo super admin (ele fica só no catálogo);
    - o aviso `app.disconnected` **sai** para o parceiro: `SkipReasonAsync` o entrega antes de conferir liberação ou situação (comportamento de hoje);
    - se a empresa for liberada de novo depois da confirmação, a conexão antiga **não** volta: a página do aplicativo mostra "Não conectado" e **Conectar** (o `appCardState` da INT-06b trata `ReleaseWithdrawn` como "Não conectado"; teste de Vitest). Antes da confirmação, liberar de novo é recusado (CA 16);
    - **"retirada pendente"** é uma linha própria no catálogo (par aplicativo e empresa, instante da retirada, confirmada em), gravada na retirada e fechada quando a revogação no tenant é confirmada (T12). A auditoria continua registrando os dois fatos, mas não comanda o fluxo. A aba Empresas mostra essas linhas em "Retiradas em andamento", com **Tentar de novo** (reenfileira o job).
    **Testes (um por caso):** (a) retirada com o tenant no ar revoga no próprio pedido, antes de o job rodar; (b) com o banco do tenant falhando no pedido, a resposta leva `revoked: false`, liberar de novo responde 409 `partner_app_withdrawal_pending`, e o job conclui e libera a trava; (c) com a empresa suspensa, o job revoga pelo `OnSkippedAsync`; (d) código de autorização emitido antes da retirada não vira conexão depois; (e) só uma notificação aos Proprietários; (f) job repetido não faz nada a mais.
    **Ordem de deploy (`ReleaseWithdrawn`):** a coluna é texto, então não há migration, mas um binário antigo **não lê** o valor novo. O valor só passa a ser gravado depois de o binário novo estar no ar em **todos** os processos do ambiente (API e *worker* sobem juntos no deploy). Se for preciso voltar a versão depois de alguma retirada, o roteiro de volta troca antes `status_reason = 'ReleaseWithdrawn'` por `'DisconnectedByApp'` nos tenants (registrar em `docs/operacao/deploy.md` na implementação).

### Suspender e reativar
19. **[Segurança]** **Dado** **Suspender** ("Suspender o {aplicativo}?" · "Ele para de autenticar em todas as empresas **em segundos (até 2 minutos se o catálogo estiver instável)**. Os avisos ficam guardados até a volta. Nada é apagado." · motivo obrigatório, até 300 caracteres · 2FA · verbo **Suspender**, confirmação **"Suspenso"**), **quando** confirmo, **então**:
    - a situação muda no catálogo (gatilho → `NOTIFY`) e, **no mesmo pedido, depois do commit**, o serviço chama `IPartnerAppCatalog.RefreshAsync()` com limite de **5 s**. O `RefreshAsync` **não lança** quando a leitura falha (a foto trata a própria falha), então o retorno dele não prova nada: `applied` é **verdadeiro só se, depois da chamada, a foto deste processo não tem mais o aplicativo como Homologado** (`IPartnerAppCatalog.Current`). Senão, ou se os 5 s esgotarem, a suspensão **continua gravada**, a resposta leva `applied: false` e a tela diz "Suspensão gravada. A parada completa pode levar até 2 minutos.";
    - a partir daí, autorizar, trocar código, renovar e chamar a API são recusados (`invalid_client` no OAuth, `invalid_token` na API), porque `AppTokenAuthenticator.Bind` e `AuthenticateClientAsync` leem a foto a cada requisição; o cache do token (30 s) **não** segura a suspensão;
    - **prazo:** na hora no processo que atendeu o pedido; nos demais, pelo `NOTIFY` (segundos) ou, se o aviso se perder, pela recarga de 30 s. **Pior caso:** um processo que **não consegue ler o catálogo** segue com a última foto boa por até 2 min (`StaleGrace`) e depois recusa **todo** parceiro. Esse limite fica escrito no diálogo e na ajuda e não muda aqui (P3);
    - as entregas de avisos do aplicativo ficam retidas (`Held`), como hoje;
    - um job por empresa liberada (`PartnerAppStatusNoticeJob`, com `tenantId`) notifica os Proprietários das empresas que têm conexão não revogada (CA 22). Empresa que não está Ativa não recebe (o job é só aviso; a suspensão não depende dele).
    Teste de integração: token válido responde 200; suspende pela rota da plataforma; a chamada seguinte, sem esperar os 30 s, responde 401 e a resposta trouxe `applied: true`. Segundo teste: com o repositório do catálogo falhando logo depois do commit, a resposta traz `applied: false` e a chamada responde 401 em no máximo `StaleGrace` (relógio falso).
20. **[Segurança]** **Dado** o motivo da suspensão (`status_reason`), **então** ele aparece **só na plataforma** (detalhe e histórico). Nunca vai a tenant, a notificação, a resposta da API de tenant nem ao parceiro (INT-06b D4). Um teste confere que a notificação gerada no tenant não contém o texto do motivo.
21. **Dado** **Reativar** (2FA e motivo), **quando** confirmo, **então** o aplicativo volta a **Homologado**, a foto recarrega como no CA 19, as conexões que **não** foram revogadas voltam a autenticar sem novo consentimento, a varredura de 5 min solta os avisos retidos e os Proprietários são notificados (CA 22). Segredo que venceu durante a suspensão continua vencido.
22. **Dado** os avisos aos Proprietários (central de notificações, tipo `partner_app`, só para empresa com conexão não revogada do aplicativo no momento do aviso), **então** os textos são fixos, com o nome do aplicativo, e levam direto à tela que resolve:

    | Fato | Texto | Leva a |
    |---|---|---|
    | Suspenso | "{aplicativo}: o BemAqui pausou este aplicativo. Ele não lê nem envia dados até a volta." | página do aplicativo |
    | Reativado | "{aplicativo}: voltou a funcionar. A conexão continua a mesma." | página do aplicativo |
    | Liberação retirada | "{aplicativo}: o BemAqui retirou este aplicativo da empresa. A conexão foi encerrada." | lista de Aplicativos |
    | Endereço de avisos mudou (CA 7) | "{aplicativo}: o endereço de avisos mudou. Autorize de novo para ele voltar a receber avisos." | página do aplicativo |
    | Nome mudou (CA 7) | "{nome antigo} agora se chama {nome novo}. A conexão continua a mesma." | página do aplicativo |

    O contato técnico do parceiro **não** recebe e-mail automático nesta story: o detalhe oferece o link **Escrever para o contato técnico** (`mailto:` com o assunto preenchido, sem motivo e sem segredo).

### Histórico e auditoria
23. **[Segurança]** **Dado** qualquer ação desta story, **então** entra na auditoria do catálogo (`AuditEntry`, `Entity = "PartnerApp"`, **`EntityId` = o `Id` (Guid) do aplicativo**, com o `clientId` nos detalhes, `Origin = "Plataforma"`, o super admin, o IP e a hora), na **mesma transação** da mudança (aberta depois do 2FA, CA 14). A auditoria é **explícita**, escrita pelo serviço: `PartnerApp` **não** é marcado `IAuditable`, porque o interceptor gravaria o antes e o depois de todas as colunas, inclusive os bytes do logo.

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
    | `PartnerAppWithdrawalConfirmed` | tenant (id e chave), quantas conexões foram revogadas e por onde (pedido ou job) |

    **Nunca** entram o segredo, o hash, o código do 2FA nem os bytes do logo. Um teste de integração roda todas as ações e procura o segredo devolvido e o hash gravado em: `Changes` de toda linha de auditoria (catálogo e tenant), **os logs capturados** durante o teste e **os argumentos dos jobs do Hangfire** enfileirados. Não pode achar nenhum dos dois em lugar nenhum.
24. **Dado** a seção **Histórico** do detalhe (aba Cadastro, recolhida), **quando** abro, **então** vejo as ações do aplicativo, da mais nova para a mais antiga, com quem, quando e o resumo em português (paginado no servidor).

### Host da plataforma e padrão
25. **[Segurança]** **Dado** qualquer rota desta story (`/api/v1/platform/partner-apps/*`), **quando** chamada em host de tenant, em host desconhecido ou de fora da lista de redes da plataforma, **então** responde **404** antes de qualquer autenticação; no host da plataforma sem sessão, **401**; e toda escrita sem origem igual e sem o cabeçalho de CSRF, **403**. Nada disso é código novo: o grupo nasce com `RequireAuthorization(PlatformSessionAuthenticationHandler.Policy)` e `AddEndpointFilter(PlatformAuthEndpoints.RequireSameOriginOnPost)`, como os demais. **Sem teste por rota:** entra **uma varredura parametrizada** sobre todas as rotas `/api/v1/platform/*` do host (as desta story e as que já existem), que confere 404 em host de tenant (inclusive com um token válido de Proprietário) e 401 no host da plataforma sem sessão, com exceção declarada só para `/platform/auth/*`. Rota nova da plataforma passa a ser coberta sem escrever teste.
26. **Dado** as rotas novas, **então** entram no `openapi.json` interno, o cliente Orval é regerado e nenhuma chamada `fetch` é escrita à mão (o envio do logo usa o cliente gerado com `multipart`; a pré-visualização usa o `apiBlobUrl`).

### Herdados da INT-06b
27. **[Segurança] (pendência B4)** **Dado** as rotas de pessoa `/api/v1/connected-apps/partners/*` (página, logo, desconectar e avisos enviados), **quando** o mesmo usuário passa de **120 pedidos por minuto** no tenant (`Integrations:AppRateLimit:PartnerPagesPerMinute`, política nova `partner-app-pages`, partição `tenant|usuário`), **então** responde 429 com `Retry-After`. O limite conta **antes** da guarda do `clientId`, para o 404 igual não servir de sonda sem custo. O limitador `logo` por IP continua valendo. Limite por aplicativo somando as empresas e limite configurável por aplicativo ficam fora (P2).
28. **[Segurança] (ponto aberto da INT-06b)** **Dado** um tenant **sem** o módulo `partner_apps` liberado, **quando** `POST /oauth/connect`, `/oauth/authorize/inspect`, `/consent` ou `/deny` chega com um `client_id` que **não é o do Conecta**, **então** a resposta é **403 `module_not_released` (módulo `partner_apps`), igual para `client_id` conhecido, desconhecido, em Rascunho ou fora do formato**. Hoje o `AppModuleGate` só barra o id conhecido e deixa o desconhecido seguir até o serviço (403 `app_not_released`), o que deixa um Proprietário de qualquer empresa descobrir quais `client_id` existem no catálogo, inclusive em Rascunho. O gate passa a decidir pelo **tipo do id**, e não pela existência da definição: **ausente** (nulo, vazio ou só espaços) ou **igual, em comparação ordinal**, a `apps.Conecta.ClientId` → módulo `conecta`; qualquer outro valor → módulo `partner_apps`. Com o módulo liberado nada muda (403 `app_not_released` igual para desconhecido, Rascunho e não liberado, correção M2 da INT-06b). O Conecta não muda. **Testes:** com o módulo desligado, os quatro casos têm o mesmo código e o mesmo corpo nas quatro rotas; os testes da INT-06a-1 e da INT-06b que hoje esperam `app_not_released` para id desconhecido **em tenant sem o módulo** passam a esperar `module_not_released` (mudança de asserção declarada aqui; os que rodam com o módulo liberado não mudam); Vitest da tela de consentimento recebendo `module_not_released` de `partner_apps` mostra a tela padrão `ModuleNotReleased`, e não o erro genérico.

## Contrato da API (interno, só no host da plataforma)

Grupo `/api/v1/platform/partner-apps`, etiqueta "Plataforma", sessão do super admin e filtro de origem. `{clientId}` com a restrição `^[a-z0-9][a-z0-9._-]{2,39}$` na rota.

| Rota | 2FA | Resposta |
|---|---|---|
| `GET /` (`q`, `status`, página) | não | `PartnerAppListItem[]` paginado |
| `GET /options` | não | escopos e tipos de aviso permitidos a parceiro, com texto |
| `POST /` | não | `PartnerAppDetail` (Rascunho) |
| `GET /{clientId}` | não | `PartnerAppDetail` |
| `PUT /{clientId}` | depois de qualquer mudança de situação (CA 7) | `PartnerAppDetail` |
| `DELETE /{clientId}` | não (só Rascunho nunca promovido) | 204 |
| `PUT /{clientId}/logo` · `POST /{clientId}/logo/remove` | depois de qualquer mudança de situação (CA 7) | 204 |
| `GET /{clientId}/logo` | não | imagem |
| `POST /{clientId}/transitions` (`to`, `reason`, `totpCode`, `version`) | conforme CA 10 | `PartnerAppDetail` + `applied` (suspender e reativar) |
| `GET /{clientId}/credentials` | não | `PartnerAppSecretRow[]` (sem segredo e sem hash) |
| `POST /{clientId}/credentials/{environment}/generate` | sim | `PartnerAppSecretIssued` (segredo uma vez, `no-store`) |
| `POST /{clientId}/credentials/{environment}/rotate` | sim | `PartnerAppSecretIssued` + `applied` |
| `POST /{clientId}/credentials/{secretId:guid}/revoke` (`reason`, `totpCode`) | sim | `applied`; 404 se o segredo não é deste aplicativo |
| `GET /{clientId}/releases` | não | `PartnerAppReleaseRow[]` |
| `POST /{clientId}/releases` (`tenantKey`, `totpCode`) | sim | `PartnerAppReleaseRow` |
| `POST /{clientId}/releases/{tenantKey}/withdraw` (`reason`, `totpCode`) | sim | `revoked` (CA 18) |
| `POST /{clientId}/releases/{tenantKey}/withdraw/retry` | não (só reenfileira o job de uma retirada pendente) | 204 |
| `GET /{clientId}/history` | não | auditoria do aplicativo, paginada |

- `PartnerAppListItem`: `ClientId`, `Name`, `HasLogo`, `Status`, `ReleasedTenants`. Sem "última chamada" (CA 3).
- `PartnerAppDetail`: os campos do cadastro, `Status`, `StatusReason`, `StatusChangedAt`, `StatusChangedBy` (nome do super admin), `EverPromoted` (`status_changed_at` não nulo: decide o 2FA do CA 7), `Version` (o `xmin`, CA 11), `NextStep` (a mudança sugerida) e `Problems` (o que a carga recusaria hoje, pela mesma `Validate`).
- `PartnerAppReleaseRow`: empresa (chave e nome), `ReleasedAt`, `ReleasedBy`, `ModuleReleased`, `Connection`, `LastUsedAt?`, `Unavailable` (CA 3) e `WithdrawalPending` (CA 18).
- `PartnerAppSecretRow`: `Id`, `Environment`, `CreatedAt`, `CreatedBy`, `ExpiresAt?`, `RevokedAt?`, `State`. **Não existe campo de segredo nem de hash em nenhum tipo de leitura.**
- `PartnerAppSecretIssued`: `ClientId`, `Environment`, `Secret`, `PreviousValidUntil?`. É o único tipo com o segredo.
- Erros novos (`code`): `partner_app_invalid_transition`, `partner_app_changed`, `partner_app_not_deletable`, `partner_app_credential_not_allowed`, `partner_app_credential_exists`, `partner_app_already_released`, `partner_app_release_not_allowed`, `partner_app_withdrawal_pending`. `clientId` que não existe responde 404 (a plataforma é confiável; não há o que esconder do super admin).
- Nenhuma mudança no contrato `integration-v1` nem no `partner-finance-v1`.

## Regras de negócio e técnicas
- **Cadastro por ambiente de implantação.** Cada catálogo (SaaS e ambiente dedicado) tem os seus aplicativos e os seus segredos. Não há sincronização entre catálogos.
- **Camadas.** `Platform.Application/PartnerApps`: `PartnerAppAdminService` (cadastro e situação), `PartnerAppCredentialService`, `PartnerAppReleaseService`, `PartnerAppLifecycle` (regras puras). `Platform.Endpoints/PartnerAppEndpoints.cs`. Sem MediatR; mapeamento manual.
- **A plataforma não lê tabela de tenant.** O que acontece dentro do tenant passa por um contrato novo em `BuildingBlocks/Integration`, implementado no Identity e chamado dentro do escopo do tenant: `IPartnerAppTenantOps` com `UsageAsync(clientId)` (situação da conexão e último uso), `RevokeForWithdrawalAsync(clientId, withdrawnAt)` e `NotifyOwnersAsync(clientId, fato)`. Os testes de arquitetura continuam valendo (Platform não referencia Identity).
- **Jobs sempre com `tenantId`** (`TenantJob<TArgs>`): `PartnerAppWithdrawnJob` e `PartnerAppStatusNoticeJob`. Os argumentos levam só `clientId`, instante e o tipo do fato: **nunca** motivo, segredo ou hash. A suspensão **não depende de job** (quem corta é a foto) e a retirada **revoga no próprio pedido** (o job é a segunda tentativa, CA 18). O `TenantJob` pula tenant que não está Ativo: o de retirada trata isso no `OnSkippedAsync`; o de aviso aceita não avisar.
- **Validação num lugar só.** `PartnerAppRules.Validate(record)` devolve os problemas por campo; a carga (`Load`) continua removendo e alertando, para o caso de alguém gravar no banco por fora. Um teste de unidade prova que todo registro aceito por `Validate` carrega em `Load` **sem problema nenhum**.
- **Segredo.** Gerado e devolvido uma vez; SHA-256 em hexadecimal; nunca em log, auditoria, exceção, argumento de job, resposta de leitura ou e-mail. **Hoje não existe log de corpo de requisição nem de resposta** (o Serilog registra a requisição sem o corpo, e o `bqe_masked` do nginx não grava a query): não há máscara a configurar. O teste do CA 23 captura os logs e falha se isso mudar para essas rotas.
- **Entrega de avisos (mudança em `OutboundWebhookDelivery`).** Três conferências novas em `SkipReasonAsync`, só para aplicativo que não é primeira parte: host de `subscription.Url` fora de `AllowedWebhookHosts()` atual → retida (CA 7, vale também para `app.disconnected`, que é pulado); escopo do aviso fora dos `AllowedScopes` atuais ou tipo fora de `DefaultEventTypes` → pulada (CA 7). As suítes do Conecta passam sem asserção alterada.
- **Recarga depois do commit.** Suspender, Reativar, Trocar e Revogar chamam `IPartnerAppCatalog.RefreshAsync()` (limite de 5 s) e devolvem `applied` conferindo a foto; Liberar e Retirar chamam `ITenantResolver.Invalidate()`. O `NOTIFY` continua sendo o caminho dos outros processos.
- **Nada novo no módulo `partner_apps` do tenant.** Permissões e seed não mudam: a plataforma não usa `ModuleCatalog` (FND-13).
- **Nome de parceiro não entra em `src/` nem em `Ajuda/`** (`PartnerNameRulesTests`): testes e exemplos usam "Aplicativo Exemplo" e `aplicativo-exemplo`. O nome real só existe como dado, no catálogo.
- **Sem cor literal;** chips pelos tokens de estado; datas em `America/Sao_Paulo`; números com `tabular-nums`.
- **Migration só aditiva no catálogo (T12); nada em tenant.** `AppConnectionReason.ReleaseWithdrawn` cabe na coluna de texto atual (24), com a ordem de deploy do CA 18. A versão de concorrência é o `xmin` (coluna de sistema). A "retirada pendente" é a única exceção: migration **aditiva** no catálogo (T12).
- **Registro da decisão:** ao implementar, adendo na ADR 0058, depois do OK do PO: **§2** (mudanças de situação permitidas; "Homologar" e credencial de produção **antes** do checklist da INT-17, se a P14 for confirmada, porque hoje o texto diz o contrário); **§3** (no máximo dois segredos vivos por ambiente, prefixo do segredo, revogação imediata; liberação retirada revoga a conexão; a entrega retém aviso quando o host mudou); **§4** (o gate do `/oauth/*` decide pelo tipo do id); **§18** (a liberação por empresa desta story não cumpre "teste só em tenant de teste": a regra é de autenticação e fica com a INT-12).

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
| Salvar | **Salvar cadastro** | depois de qualquer mudança de situação: "Confirme o código para salvar" | Cadastro salvo |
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
- `Ajuda/plataforma-aplicativo-parceiro-credenciais.md` (nova): mesma rota, `aba: credenciais`. Gerar, o segredo aparece uma vez, trocar com 24 h, revogar em caso de vazamento, o que fazer se o parceiro perdeu o segredo, credencial de teste antes do ambiente de teste. **Diz com todas as letras:** revogar ou trocar o segredo não derruba os acessos já emitidos (eles valem até vencer); em vazamento, **suspenda o aplicativo junto**.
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
- `Integration/AppDefinitions.cs`: textos novos em `AppNotificationTexts` (suspenso, reativado, liberação retirada, endereço de avisos mudou, nome mudou).
- `Webhooks/OutboundWebhookDelivery.cs`: as três conferências novas do `SkipReasonAsync` (CA 7).

**Platform**
- `Domain/PartnerApps.cs`: métodos de domínio (mudar situação, girar e revogar segredo); comentário do logo corrigido (só PNG e JPEG).
- `Application/PartnerApps/`: `PartnerAppAdminService`, `PartnerAppCredentialService`, `PartnerAppReleaseService`, `PartnerAppLifecycle`, modelos, `PartnerAppLogoRules` (assinatura e dimensões), jobs `PartnerAppWithdrawnJob` e `PartnerAppStatusNoticeJob`.
- `Endpoints/PartnerAppEndpoints.cs` e o registro em `PlatformModule.cs`.
- `Infrastructure/PartnerApps/CatalogPartnerAppLogos.cs`: invalidar o cache do logo ao trocar.

**Identity**
- `Application/ConnectedApps/PartnerAppTenantOps.cs` (novo): implementação do contrato.
- `Domain/ConnectedApps.cs`: `AppConnectionReason.ReleaseWithdrawn`.
- `Endpoints/ConnectedAppEndpointsMap.cs`: `AppModuleGate` pelo tipo do id (CA 28); política `partner-app-pages` no grupo `/connected-apps/partners` (CA 27).

**Testes existentes que mudam de asserção (declarado):** os da INT-06a-1 e da INT-06b que esperam `app_not_released` para `client_id` desconhecido em tenant **sem** o módulo `partner_apps` (CA 28). Nenhum outro.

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
| Roubo do código de autorização por retorno frouxo | `https`, exato, sem curinga, sem fragmento, sem usuário na URL; troca com 2FA depois de qualquer mudança de situação | 6, 7 |
| SSRF pelos avisos | `OutboundUrlGuard` sem rede privada na gravação, na carga e no envio; hosts derivados no servidor; host da plataforma e de tenant recusados | 6 |
| Aviso continua indo ao endereço antigo depois da troca | A entrega confere o host atual da definição e retém | 7 |
| Aviso de escopo ou tipo retirado continua saindo | A entrega confere os escopos e os tipos atuais do aplicativo | 7 |
| 2FA gravando mudança junto, ou falha do 2FA perdida num *rollback* | 2FA fora de transação, antes de alterar entidade | 14 |
| Retirada que não revoga (tenant fora de Ativo, job pulado) | Revoga no pedido; job com `OnSkippedAsync`; trava para liberar de novo; códigos pendentes invalidados | 16, 18 |
| Segredo revogado, mas acessos emitidos seguem | Dito na tela e na ajuda; "Suspender também" | 13 |
| Nome que imita a primeira parte no consentimento | Nome único e nomes reservados; troca de nome com 2FA e aviso aos Proprietários | 6, 7 |
| Arquivo malicioso como logo | Só PNG e JPEG pela assinatura, 1 MiB, dimensões; servido com `nosniff` e CSP `sandbox` | 8 |
| Aplicativo suspenso continua chamando | Recarga da foto no próprio pedido; pior caso documentado | 19 |
| Conexão antiga volta sozinha ao liberar de novo | Retirar a liberação revoga a conexão | 18 |
| Motivo interno exposto ao cliente | `status_reason` só na plataforma; textos fixos no tenant | 20, 22 |
| Reaproveitar `client_id` | Gatilhos da INT-06b; sem rota de troca nem de exclusão | 9 |
| Enumeração de `client_id` por pessoa de tenant | Gate pelo tipo do id; limite de taxa nas rotas de página | 27, 28 |
| Duas gravações concorrentes | `xmin` como versão; trava da linha do aplicativo (`FOR UPDATE`) nas credenciais; trava consultiva na unicidade do nome | 6, 11, 12, 13 |

## Plano de testes
Sem repetir teste de padrão: as rotas anônimas, a cobertura da ajuda e a arquitetura já são varridas (`EndpointAuthorizationTests`, cobertura da ajuda, `Architecture.Tests`, `PartnerNameRulesTests`). Conferir na implementação como a varredura trata as rotas da plataforma e só então decidir se o teste do CA 25 é necessário por rota ou se uma linha na varredura basta.

**Integração (Testcontainers; rodar `--filter-class "*PartnerApp*"`):**
- Cadastro: cria em Rascunho; recusa cada regra do CA 6 (um caso por regra, em teste parametrizado), inclusive escopo `*.approve`, `finance.pay`, de módulo proibido e fora do contrato; nome que imita a primeira parte; `client_id` reservado e repetido.
- O que `Validate` aceita, a carga carrega sem problema: cria pela rota, recarrega a foto e confere a definição.
- Situação: todas as mudanças permitidas e uma recusada por origem; concorrência (CA 11); descartar Rascunho nunca promovido passa e Rascunho que já voltou falha.
- Credencial: gerar devolve o segredo uma vez e o banco só tem o hash; o segredo de produção autentica no `/oauth/token` de um tenant liberado; trocar mantém o anterior por 24 h (relógio falso) e depois ele falha; terceira troca revoga o mais antigo; revogar para na hora; produção fora de Homologado responde 409; credencial de teste não autentica.
- 2FA (CA 14): para cada ação da lista, sem código, com código errado e com código repetido **nada do aplicativo muda** e, com código errado, **o contador de falhas sobe** e a linha `StepUpRejected` fica gravada; a varredura das rotas de escrita. Aplicativo que voltou a Rascunho exige 2FA para alterar e para o logo (CA 7); "Voltar para rascunho" exige 2FA.
- Entrega de avisos (CA 7): com o host trocado no cadastro, a entrega da conexão antiga fica `Held` com o motivo novo, nada sai para o endereço antigo e o Proprietário é avisado uma vez; escopo retirado e tipo retirado fazem o aviso seguinte ser pulado; o Conecta não muda.
- Credencial em concorrência (CA 12 e 13): duas chamadas de "Gerar" ao mesmo tempo resultam em um segredo e um 409; "Revogar" com `secretId` de outro aplicativo responde 404; depois de "Revogar", o `/oauth/token` com aquele segredo falha sem esperar os 30 s; "Trocar" em Suspenso passa.
- Liberação: Homologado libera e a empresa passa a ver na lista de Aplicativos sem esperar o `NOTIFY`; fora de Homologado responde 409; os seis casos (a) a (f) do CA 18.
- Suspensão: os dois testes do CA 19; avisos retidos; reativar solta e a conexão segue a mesma; notificação sem o motivo (CA 20).
- Auditoria, logs e argumentos de job sem segredo nem hash (CA 23); `EntityId` é o `Id` do aplicativo; a auditoria do tenant na retirada não traz o motivo.
- Host (CA 25): a varredura parametrizada de `/api/v1/platform/*`, sem teste por rota.
- Gate do `/oauth/*` com o módulo desligado (CA 28), com os testes da INT-06a-1 e da INT-06b ajustados, e 429 nas rotas de página (CA 27).
- Logo: PNG e JPEG passam; SVG, GIF, WebP, PNG animado, arquivo com bytes depois do fim, com assinatura trocada, acima de 1 MiB (recusado pelo limite da rota) e acima das dimensões são recusados; o logo trocado aparece para o tenant depois do cache.
- Nome (CA 6): letra de outro alfabeto, caractere invisível e forma de compatibilidade (NFKC) são recusados ou normalizados; duas criações ao mesmo tempo com o mesmo nome resultam em uma só. URL de avisos no host da plataforma ou de um tenant é recusada.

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
- Segredo fora do `MutationCache` e do `QueryCache` depois de fechar o diálogo (CA 12).
- Consentimento com `module_not_released` de `partner_apps` mostra a tela padrão (CA 28).
- Aba Empresas: linha "indisponível", retirada em andamento com **Tentar de novo**, e a dica do valor aproximado.

**Sem E2E** (por feature: fica na INT-99). Sem teste de carga.

## Decisões técnicas tomadas (opção mais segura; a revisão pode rever)

| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| T1 | Como pedir o "2FA de novo" | `VerifyStepUpAsync` com o código no corpo, por ação | É o mecanismo da plataforma (INT-05). O filtro `RequireRecentTwoFactor` é do JWT de tenant. Código de uso único também evita clique duplo |
| T2 | Onde validar | `PartnerAppRules.Validate`, com as funções da carga | Uma regra só para gravar e para carregar; a carga segue como segunda barreira |
| T3 | Suspensão em até 30 s | Recarregar a foto no próprio pedido e devolver `applied`; `NOTIFY` e 30 s nos demais processos | Não cria mecanismo novo; o corte já é lido a cada requisição |
| T4 | "Última chamada" e conexão por empresa | **Só no detalhe** (aba Empresas), lidas sob demanda pelo contrato `IPartnerAppTenantOps`: 4 em paralelo, 2 s por empresa, 5 s no total, cache de 5 min por `clientId`, pulando empresa não Ativa ou com esquema desatualizado | Sem migration e sem gravação no catálogo no caminho quente da API; a lista não dispara leitura em banco de tenant. Alternativa: coluna `last_call_at` em `tenant_partner_apps` (migration aditiva e escrita entre bancos) |
| T5 | Sem migration | Usar o esquema da INT-06a-2 como está | Foi desenhado para isso (CA 1 dela) |
| T6 | Hosts dos avisos | O servidor grava só o host da URL | Menos um campo para errar; lista livre de hosts é superfície de SSRF |
| T7 | Formato do segredo | 256 bits, base64url, prefixo por ambiente | Entropia suficiente para SHA-256 sem sal; prefixo ajuda varredura e evita troca de ambiente |
| T8 | Identificador na URL da plataforma | `client_id` | É imutável e é o que o operador conhece |
| T9 | Concorrência | `xmin` como versão (EF Core com Npgsql), e não o `updated_at`; trava da linha do aplicativo nas credenciais | O relógio da aplicação pode repetir; o `xmin` muda a cada gravação e não pede migration |
| T12 | Onde fica a "retirada pendente" | Tabela própria no catálogo (`partner_app_withdrawals`: client_id, tenant, withdrawn_at, confirmed_at), migration aditiva | Decidido pelo orquestrador em 03/12/2026: auditoria é registro, não estado de fluxo; ler o pendente da auditoria seria frágil |
| T13 | Ordem do 2FA | Pré-condições só de leitura → `VerifyStepUpAsync` fora de transação → transação da mudança | `VerifyStepUpAsync` grava no mesmo contexto; é o padrão de `ConectaRegistrationService.RevokeAsync` |
| T14 | Retirada da liberação | Revogar no próprio pedido; job como segunda tentativa, também em tenant não Ativo; trava para liberar de novo | O `TenantJob` pula tenant não Ativo sem nova tentativa; sem isso a conexão antiga poderia voltar |
| T10 | Gate do `/oauth/*` (ponto aberto da INT-06b) | Resolver aqui, pelo tipo do id (CA 28) | A enumeração só passa a ter valor quando existe cadastro real, que nasce nesta story; a mudança é pequena e tem teste |
| T11 | Limite de taxa (B4) | Política por usuário nas rotas de página do parceiro (CA 27) | Era o que a revisão pediu; o `/oauth/token` e a API já têm limite por cliente, por IP e por conexão |

## Decisões do PO

**Decididas em 03/12/2026: o PO aprovou todas as recomendações (P1 a P14).** A coluna "Se o PO decidir o contrário" fica só como registro.

| # | Dúvida | Recomendação | Se o PO decidir o contrário |
|---|---|---|---|
| **P1** | Retirar a liberação de uma empresa revoga a conexão dela? | **Sim** (CA 18). Hoje o token só para de valer e a conexão antiga **volta sozinha** se liberar de novo, sem novo consentimento | Sem revogar: tirar o job e manter o comportamento de hoje, com o risco escrito na ajuda |
| **P2** | Limite de taxa por aplicativo (somando as empresas) e configurável por aplicativo | **Não agora.** Valem os parâmetros de plataforma (`Integrations:AppRateLimit`), por conexão e por cliente. Limite por aplicativo entra com a saúde (INT-15), se algum parceiro pedir | Coluna nova no catálogo (migration aditiva) e campo na tela |
| **P3** | Pior caso da suspensão: 2 min quando um processo não lê o catálogo | **Manter os 2 min** e escrever na ajuda. Baixar para 30 s faz todo parceiro cair a cada soluço do banco de catálogo | Trocar `StaleGrace` para 30 s (só configuração) |
| **P4** | De quais situações se pode suspender | **Só de Homologado.** Em teste e Em homologação voltam para Rascunho (que também corta). Assim "Reativar" sempre volta a Homologado, sem coluna nova | Guardar a situação anterior (migration aditiva) |
| **P5** | Homologar antes do checklist (INT-17) | **Confirmação do super admin com 2FA e observação obrigatória**; o checklist guiado entra depois, sem mudar o que foi homologado. Ver a **P14**: isso contraria a letra da ADR 0058 §2 | Bloquear "Homologar" até a INT-17 (o M1 fica sem credencial de produção) |
| **P6** | Liberar o aplicativo liga o módulo `partner_apps` da empresa? | **Não.** A tela avisa e leva à aba Módulos (CA 17). Liberar módulo é decisão comercial separada (ADR 0046) | Caixa "Liberar também o módulo" no diálogo |
| **P7** | Logo | **Só PNG e JPEG**, 1 MiB, 1024 × 1024, sem SVG | Sanitização de SVG (biblioteca nova e revisão de segurança própria) |
| **P8** | Textos dos avisos aos Proprietários (CA 22) e quem recebe | Os três textos da tabela, só para empresa com conexão viva | Ajustar os textos |
| **P9** | Avisar o parceiro por e-mail automático (suspensão, troca de segredo) | **Não nesta story**: link `mailto:` para o contato técnico. E-mail automático pede modelo, fila e termo de parceiro | Story própria |
| **P10** | Nomes reservados e nome único | **Sim** (CA 6): o nome aparece no consentimento | Tirar a regra |
| **P11** | Um só super admin cadastra, homologa e gera a credencial de produção | **Aceitar agora** (a equipe da plataforma é pequena), com 2FA e auditoria. Aprovação por segunda pessoa fica com os itens de segurança adiados | Exigir segundo super admin para Homologar e para credencial de produção |
| **P12** | Trocar campo de segurança (retornos, início, URL de avisos, escopos, nome) de um aplicativo **Homologado** | **Mínimo recomendado:** 2FA, auditoria do antes e depois e, quando o **nome** muda, aviso aos Proprietários das empresas conectadas (CA 7 e 22). O aplicativo continua Homologado | Mais rígido: a troca devolve o aplicativo a "Em homologação" (para de autenticar até homologar de novo), ou exige nova autorização de cada empresa |
| **P13** | Trocou a URL de avisos: o que acontece com as empresas já conectadas | **Reter** (CA 7): a entrega confere o host atual, nada vai ao endereço antigo, o aviso fica retido e o Proprietário autoriza de novo. É o mais seguro e não mexe em inscrição de tenant a partir da plataforma | **Propagar:** um job por empresa troca o endereço da inscrição existente, sem ação do Proprietário (mais cômodo; a plataforma passa a redirecionar dados de uma empresa sem o consentimento dela) |
| **P14** | A ADR 0058 §2 diz "credencial de produção só depois do checklist aprovado", e o checklist é da INT-17 (M5) | **Mudar a ADR por adendo:** até a INT-17, a homologação é a confirmação do super admin com 2FA e observação (P5), e a credencial de produção sai depois dela. Sem isso o M1 não entrega "um segundo aplicativo conecta" | Manter a ADR: "Homologar" e "Gerar credencial de produção" ficam bloqueados até a INT-17, e a INT-11 entrega só até "Em homologação" |

## Pontos abertos
- **O1 — `app.disconnected` na retirada da liberação (corrigido na revisão).** O aviso **é entregue**: `SkipReasonAsync` o libera antes de conferir inscrição, situação ou liberação. Fica aberto só o caso do CA 7: se o host de avisos mudou, o `app.disconnected` da conexão antiga é pulado, e o parceiro percebe pelo 401.
- **O2 — avisos retidos por troca de endereço.** O que ficou retido na inscrição antiga não é reenviado ao endereço novo depois de autorizar de novo. "Reenviar" por aplicativo e a propagação do endereço ficam com a INT-15 (e com a decisão P13).
- **O3 — empresa de teste.** `CanRelease` e a credencial de teste ficam prontos e inertes; a INT-12 liga os dois.
- **O4 — vários processos.** O `applied: true` dos CA 13 e 19 vale para o processo que atendeu o pedido. Com mais de um processo da API, os outros dependem do `NOTIFY` ou dos 30 s.
- **O5 — ADR 0058 §18.** "Credencial de teste só conecta em tenant de teste; a de produção, só em tenant real" é regra de autenticação e **não** é cumprida aqui (o CA 16 só decide quem enxerga o aplicativo). Fica com a INT-12.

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
- 03/12/2026: **revisão de segurança independente incorporada e falhas da rodada corrigidas** (continua Em revisão).
  - **B1 (CA 18 d):** o resgate do código confere `used_at IS NULL` **e** `expires_at > agora` no mesmo UPDATE. A retirada passa a vencer os códigos e intenções não usados **antes** de revogar (UPDATE condicional: espera a troca em andamento e faz a seguinte falhar), com `expires_at = created_at` (vencido antes de qualquer "agora" de quem troca), e revoga as conexões criadas até o **instante da execução**, não o da retirada. Isso é seguro porque liberar de novo só é possível depois da confirmação. O job confere antes se a retirada ainda está aberta e não faz nada se já foi confirmada. Substitui o desvio anterior "ExpiresAt = instante da retirada".
  - **B2:** o job da retirada é **agendado antes** da tentativa no pedido (atraso de 1 min, maior que o teto de 10 s da tentativa), então cancelar o pedido ou derrubar o processo não deixa a retirada sem job. A confirmação depois de revogar usa `CancellationToken.None`. Não foi feita a varredura recorrente opcional.
  - **B3:** a troca e a remoção do logo, quando o 2FA não foi pedido, conferem depois da trava se o aplicativo continua nunca promovido e com a mesma versão. Se não, respondem 409 (`Changed`). Sem teste automatizado, porque a janela entre a leitura e a trava não tem ponto de interceptação.
  - **B4:** o host de avisos é comparado pela forma canônica (`IdnHost`, sem o ponto final, em minúsculas). O cadastro de parceiro recusa IP literal e host terminado em ponto. **Mudança de regra:** o teste que aceitava `https://8.8.8.8/...` passou a esperar recusa. A entrega confere a lista de novo (host da plataforma e domínio de empresa pelo `ITenantResolver`) e pula a entrega com "Endereço de avisos não permitido".
  - **B5:** a entrega de aviso de parceiro exige a foto do catálogo com no máximo `Integrations:OutboundWebhooks:PartnerPhotoMaxAge` (padrão 10 s). Se estiver mais velha, recarrega antes de conferir host e escopos. Se não conseguir recarregar e a foto ainda tiver a definição antiga, reagenda em 30 s sem mudar a entrega. `IPartnerAppCatalog.LoadedAt` foi acrescentado.
  - **Arquitetura:** `"conecta"` nas listas reservadas do cadastro virou `ModuleCatalog.ConectaCode`. As allowlists mudaram com o motivo registrado no teste. Em `PersonalDataInventoryTests`, entrou `PartnerAppNoticeArgs.PreviousName`: é o nome comercial anterior de um aplicativo, público, e o aviso de troca de nome precisa levá-lo porque o catálogo já tem o novo. Em `DataOwnershipTests` (escrita em massa), entraram três arquivos:
    - `PartnerAppTenantOps.cs`: UPDATE condicional de códigos e intenções, que não são auditáveis e fecham a corrida do B1; a revogação continua pela entidade rastreada.
    - `PartnerAppReleaseService.cs`: a confirmação da retirada usa UPDATE condicional para que o pedido e o job fechem uma vez só, com a auditoria na mesma transação.
    - `PartnerAppSupport.cs`: só travas (`FOR UPDATE` e `pg_advisory_xact_lock`), sem escrita.

    Os três já estavam no código desde o primeiro commit; a mensagem do FluentAssertions mostrava só o primeiro item da lista.
  - **Testes corrigidos:** a busca de segredo nos argumentos de job ignora o `CancellationToken`. A varredura de 2FA mudou em três pontos: manda um `PUT` com mudança real (`PUT` sem mudança responde 200 sem gravar, por desenho), gera credencial num aplicativo sem segredo vivo (as pré-condições vêm antes do 2FA) e zera o contador de falhas entre as rotas (o bloqueio depois de 5 erros tem teste próprio). `ConnectedAppTests` espera 403 `module_not_released` para `client_id` desconhecido em tenant sem `partner_apps` (CA 28, mudança de asserção já declarada).
  - **Testes novos:** corrida da troca de código com a retirada e job agendado antes da tentativa (B1/B2); host proibido em outra forma, IP literal e ponto final (B4, unidade); entrega que recarrega a foto velha e lista proibida na entrega (B5/B4).
  - **Rodadas (Docker, mesmo filtro da rodada que falhou):**
    - antes: 978 testes, 9 falhas;
    - depois das correções: 988 testes, 4 falhas (2 por falta de memória da VM, a allowlist e a varredura do 2FA);
    - reexecução das 4 classes: 101 testes, 1 falha;
    - `PlatformAuthTests` sozinho: 41 testes, 1 falha;
    - **rodada final: 988 testes, 0 falha.**

    Os testes de Hangfire e de provisionamento passaram em todas as rodadas; não precisaram de mudança.
- 03/12/2026: **implementada (Em revisão)**, branch `feat/int-11-cadastro-parceiros`. CA 1 a 28 entregues; desvios e decisões, todos pela opção mais segura:
  - **Contrato:** a retirada pendente sai numa lista própria (`PartnerAppReleasesView.PendingWithdrawals`), e não num campo da linha de liberação; a aba mostra "Retiradas em andamento" com **Tentar de novo**.
  - **Retirada (CA 18):** códigos de autorização e intenções pendentes são invalidados por `ExpiresAt = instante da retirada`, e não por `UsedAt` (marcar como usado dispararia a regra de reuso, que revoga a conexão nova). A auditoria do tenant leva a origem "Plataforma" e nenhum motivo.
  - **Gate do OAuth (CA 28):** uma definição configurada fora do catálogo (`RequiresTenantRelease = false`, ex.: as de teste) continua no módulo dela; todo o resto que não é o Conecta vai para `partner_apps`. A asserção de `AppDefinitionTests` que esperava `app_not_released` para id desconhecido em tenant sem o módulo passou a esperar `module_not_released`, como a story previa (se precisou mudar, ver o relatório da rodada).
  - **Entrega de avisos (B3):** a conferência do host e do escopo atuais vale só para aplicativo de parceiro (`RequiresTenantRelease`); o aviso aos Proprietários sai quando o host muda. Troca só de caminho no mesmo host não retém a entrega (risco anotado para a revisão).
  - **Último uso (CA 3):** cache de 5 min por `clientId`.
  - **Tela:** a lista usa os textos padrão do `DataTable` para "vazio do filtro" e "erro"; o diálogo do segredo chama a função gerada direto (sem `useMutation`) e só fecha com "Guardei o segredo"; "Suspender também" no diálogo de Revogar orienta a suspender pelo cartão Situação com um código novo (o código do 2FA vale uma vez).
  - **Migration:** `PartnerAppWithdrawals` (tabela e 3 índices), aditiva; o `xmin` é coluna de sistema (a migration gerada tentava criá-la e foi corrigida à mão).
  - **Deploy:** roteiro de volta do `ReleaseWithdrawn` em `docs/operacao/deploy.md`.
- 03/12/2026: **Ready.** PO aprovou P1 a P14 como recomendado. T12 trocada: a retirada pendente fica em tabela própria do catálogo (migration aditiva), e não lida da auditoria. Adendo de 03/12/2026 na ADR 0058 §2 (P14).
- 03/12/2026: **criada (Rascunho, aguardando revisão)**, a partir do backlog (CA 1 a 8), da ADR 0058 e do código entregue pela INT-06a-2 e pela INT-06b (main 0cf6b89b).
  - **Conferência com o código:** o esquema do catálogo já cobre tudo (sem migration); o 2FA da plataforma é o `VerifyStepUpAsync`, e não o `RequireRecentTwoFactor`; a "última chamada" não está no catálogo; a URL de avisos é gravada na inscrição ao conectar; os 2 min da foto só valem com o catálogo ilegível.
  - **Herdados resolvidos aqui:** retirar a liberação revoga a conexão (P1, a confirmar); limite de taxa nas rotas de página do parceiro (B4); suspensão aplicada no próprio pedido com o pior caso documentado; gate do `/oauth/*` sem diferença entre `client_id` conhecido e desconhecido com o módulo desligado.
  - **Acrescentado ao backlog:** mudanças de situação fechadas numa tabela; revogar segredo na hora; no máximo dois segredos vivos; descartar rascunho; histórico; concorrência; regra de nome; cinco arquivos de ajuda (uma por tela e por aba).
- 03/12/2026: **revisão adversarial incorporada** (continua Rascunho, aguardando revisão). Todos os achados entraram:
  - **Bloqueantes.** B1: o 2FA é conferido depois das pré-condições de leitura, fora de transação e antes de alterar qualquer entidade, porque `VerifyStepUpAsync` grava no mesmo contexto; teste de "código errado não muda nada e a falha é contada" (CA 14, T13). B2: 2FA para alterar sempre que `status_changed_at` não é nulo, e em "Voltar para rascunho" (CA 7, 10 e 14). B3: a entrega confere o host atual e retém o aviso quando o endereço mudou; saiu "continuam enviando para o endereço antigo" (CA 7, P13). B4: a retirada revoga no próprio pedido, o job é a segunda tentativa e revoga também em tenant não Ativo, e liberar de novo responde 409 enquanto a retirada não foi confirmada (CA 16 e 18, T12 e T14).
  - **Importantes.** I1: escopo e tipo retirados valem na chamada e no aviso seguintes. I2: Trocar e Revogar recarregam a foto e devolvem `applied`; a ajuda diz que os acessos emitidos valem até vencer. I3: Revogar em qualquer situação, Trocar inclusive em Suspenso, `secretId` conferido contra o dono, trava da linha e "Gerar só sem segredo vivo" no servidor. I4: "última chamada" só no detalhe, com limites de paralelismo e tempo. I5: O1 reescrito (o `app.disconnected` sai) e uma só notificação na retirada. I6 e I7: decisões P12 e P14 e o registro de que o CA 16 não cumpre a ADR 0058 §18 (O5). I8: `applied` conferido na foto, com limite de 5 s; `ITenantResolver.Invalidate()` depois de liberar e de retirar. I9: segredo fora do `MutationCache`.
  - **Menores.** M1 e M2 (logo: bytes depois do fim, PNG animado, limite da rota, `POST …/logo/remove`, ação `partner_app.logo`); M3 (varredura de `/api/v1/platform/*` no lugar de teste por rota); M4 (`xmin`); M5 (nome em letras latinas depois de NFKC e unicidade com trava consultiva); M6 (URL de avisos recusa host da plataforma e de tenant); M7 (`EntityId` é o `Id`, `PartnerApp` não é `IAuditable`, auditoria do tenant sem o motivo); M8 (definição de "ausente", comparação ordinal, Vitest do consentimento e testes antigos ajustados); M9 (não há log de corpo; o teste captura logs e argumentos de job); M10 (transação explícita na revogação); M11 (códigos de autorização pendentes invalidados); M12 (ordem de deploy do `ReleaseWithdrawn`); M13 (ordenação no servidor); M14 (texto do diálogo de Suspender).
  - **Pontos novos para o PO:** P12 (campo de segurança em Homologado), P13 (reter ou propagar a troca do endereço de avisos) e P14 (homologar antes do checklist contraria a ADR 0058 §2).

