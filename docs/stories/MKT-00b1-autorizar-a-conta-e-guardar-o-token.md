# MKT-00b1 — Autorizar a conta e guardar o token

| Campo | Valor |
|---|---|
| ID | MKT-00b1 |
| Título | O ERP passa a ser cliente OAuth de um canal: o aplicativo do canal é cadastrado na plataforma, a pessoa conecta a conta com 2FA no ato, PKCE e conferência do mesmo navegador, o token fica cifrado por conta, os Proprietários são avisados por e-mail e a plataforma tem como liberar um vendedor preso no índice |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 04/12/2026; aguarda revisão de segurança) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.2, §3 (S-5, S-6), §4 (A-3, A-10, A-12), §6 e §7 (volta da autorização) · [Plano](../integracoes/marketplaces/00-plano.md) §5 (Autorização) e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.1, §3, §5.1 (autorização), §5.8, §7 e §8 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §2 e §15.1 · [telas](../integracoes/marketplaces/04-telas.md) §2 (passo 1), §3.2 e §4 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §3 · ADR 0007 (segredos; recebe adendo) · ADR 0008 (2FA no ato; recebe adendo) · ADR 0053 (o ERP como servidor OAuth, para não confundir) |
| Dependências | MKT-00a |
| Bloqueia | MKT-00b2, MKT-00c1, MKT-01a |
| Repositórios | ERP |
| Ordem | 2 do marco M1 (em paralelo com a MKT-00d1) |

> **Texto de tela.** A pessoa vê **"Conectar conta"** e **"Ir para o {canal}"**. Nunca "OAuth", **"token"**, "código de autorização", "PKCE" nem resposta bruta do canal (revisão §6).

## User story
Como **dono da empresa**, quero **autorizar o sistema a acessar a conta que já tenho no canal, com a minha confirmação em duas etapas, e ser avisado sempre que uma conta for conectada**, para **que ninguém conecte uma conta em meu nome, nem me induza a conectar a minha na empresa errada, sem eu saber**.

## Contexto (conferido no código em 03/12/2026)
- **O ERP nunca foi cliente OAuth.** O que existe é o lado servidor (aplicativos conectados, ADR 0053): a rota de consentimento do front é `/oauth/authorize` (`src/Web/src/router.tsx:248-256`) e as rotas `/api/v1/oauth/token` e `/oauth/revoke` estão na lista de anônimas (`tests/BemAqui.Integration.Tests/Security/EndpointAuthorizationTests.cs:40-41`). Nada guarda token de terceiro.
- **Segredos.** `SecretKind` tem 12 tipos, o último é `ConectaConfirmToken` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Security/SecretKind.cs:8-37`). O propósito de cada tipo é um nome fixo no `switch` de `SecretProtector.KindPurpose` (`Security/SecretProtector.cs:66-81`), travado por `SecretProtectorTests.Proposito_de_cada_tipo_e_fixo` e `Todo_tipo_tem_proposito_definido`. O segredo por item existe: `Protect(scope, kind, itemId, secret)` (`ISecretProtector.cs:19-21`, `SecretProtector.cs:43-52`), com o teste `Segredo_de_uma_conta_nao_decifra_em_outra`.
- **`SecretsStartupCheck` não lista tipos**: confere o key ring e o certificado (`Security/SecretsStartupCheck.cs:28-60`). Só o `KindPurpose`, o teste golden e a recifragem mudam.
- **Recifragem.** `ReencryptSecretsCommand` descobre as colunas cifradas pelo sufixo `_cipher` e **recusa coluna cifrada desconhecida** (`src/Host/BemAqui.Host/Cli/Reencryption/ReencryptSecretsCommand.cs:124` e `:305`): as colunas novas precisam ser registradas nele.
- **2FA no ato.** `RequireRecentTwoFactor()` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Web/RecentTwoFactorEndpoints.cs:39-50`) confere a prova recente (janela de 15 minutos, `:30`) e deve vir antes do `RequireIdempotencyKey`.
- **Sessão.** A API autentica por `Authorization: Bearer` posto pelo `fetch` do front (`src/Web/src/api/http.ts:99`); uma navegação de página inteira **não leva a sessão**. Por isso a volta é concluída por uma **rota de tela**, que chama a API (revisão §7).
- **Assinatura.** `TokenSigning` é a chave única HMAC dos tokens de acesso (`Security/TokenSigning.cs:8-37`), sem conceito de propósito: não serve para assinar o `state`.
- **Catálogo de plataforma.** `CatalogDbContext` não tem tabela de canal (`src/Modules/Platform/BemAqui.Platform.Infrastructure/Catalog/CatalogDbContext.cs:17-47`). Os hosts do tenant estão em `tenant_domains` (`Platform.Domain/CatalogEntities.cs:90`).
- **E-mail.** O envio é por fila, atrás de `IEmailSender` (CLAUDE.md, Integrações externas).
- A MKT-00a entrega a conta do canal, as situações, o `IChannelAuthenticator` e o conector de teste. A MKT-000 confirma se o canal aceita PKCE e a validade dos tokens.

## Glossário
- **Aplicativo do canal:** o cadastro do ERP como aplicativo num canal (`catalog.marketplace_apps`): `client_id`, segredo, URL de retorno e limites.
- **`state`:** o valor aleatório e assinado que amarra a ida ao canal à volta, de uso único e válido por 10 minutos.
- **PKCE:** o par verificador e desafio que prova, na troca do código, que quem conclui é quem iniciou.
- **Cookie de início:** cookie de vida curta, posto quando a pessoa inicia a conexão e conferido ao concluir: prova que a volta acontece no **mesmo navegador**.
- **Índice de vendedores:** `catalog.marketplace_seller_index`, que diz em qual empresa uma conta de vendedor está ativa.
- **Serviço de tokens:** `ChannelTokenStore`, única peça que decifra token de conta e que monta o autenticador entregue ao conector.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única da MKT-00a roda, **então** os casos desta história passam: iniciar e concluir a conexão respondem 403 `module_not_released`, nenhum `oauth_state` nasce e nenhum e-mail sai (teste: casos acrescentados a `MarketplacesDisabledSweepTests`).
2. **Dado** todos os tenants e o catálogo, **quando** as migrations rodam, **então** só entram `marketplaces.oauth_states` e `marketplaces.channel_account_tokens` no tenant e `catalog.marketplace_apps` e `catalog.marketplace_seller_index` no catálogo, as duas últimas mapeadas no módulo de plataforma (A-10); nada existente muda, e as colunas `_cipher` novas estão registradas no `ReencryptSecretsCommand` (teste: migration sobre cópia; recifragem com um token montado).

### Aplicativo do canal (plataforma)
3. **Dado** o painel de plataforma e um super admin com 2FA, **quando** cadastra ou edita o aplicativo de um canal, **então** grava `client_id`, URL de retorno, situação e limites, e o segredo entra pela tela e **nunca volta** (a resposta traz só "configurado" e a data); o segredo fica cifrado com `SecretKind.MarketplaceAppCredentials`, escopo de plataforma e o id do aplicativo como item; a URL de retorno só é aceita se for `https` e do host de integrações da plataforma; a mudança é auditada no catálogo (teste: integração da plataforma, inclusive com URL de outro domínio).
4. **Dado** o aplicativo do canal em `Draft` ou `Suspended`, **quando** alguém tenta conectar, **então** recebe 409 `channel_app_unavailable` e a tela diz "O {canal} ainda não liberou o BemAqui para esta conta. Isso depende da aprovação do aplicativo e não é um erro seu." (teste: integração).

### Segredos
5. **[Segurança]** **Dado** os tipos novos `MarketplaceToken` e `MarketplaceAppCredentials` (adendo à ADR 0007, A-12), **quando** cifro, **então** cada um tem propósito fixo próprio; o token de uma conta não decifra com o id de outra conta, nem em outro tenant, nem como outro tipo (teste: `SecretProtectorTests` com os casos novos e o golden do propósito).
6. **[Segurança]** **Dado** qualquer fluxo desta história, **quando** ele termina, **então** token de acesso, token de renovação, `code`, `state`, verificador do PKCE e o segredo do aplicativo **não aparecem** em resposta da API, log da aplicação, `error_log` do nginx, evento do outbox, auditoria, e-mail, exportação nem webhook de saída (teste: canário com os seis valores; `SecretExposureTests`; conferência do outbox, da auditoria e do e-mail).
7. **[Segurança]** **Dado** o serviço de tokens, **quando** uma chamada ao canal precisa de credencial, **então** só ele decifra o token, na hora e em memória, e entrega ao conector um `IChannelAuthenticator`; nenhum outro tipo do módulo referencia `ISecretProtector` com `MarketplaceToken`, e o conector nunca recebe o token como texto (teste: arquitetura; A-3).

### Conectar
8. **[Segurança]** **Dado** `marketplaces.create`, **quando** inicio a conexão **sem** prova recente do 2FA, **então** a rota recusa com a resposta padrão do `RequireRecentTwoFactor` e nada é gravado; **com** a prova, nasce o `oauth_state` e a resposta traz a URL de autorização do canal (adendo à ADR 0008, A-12) (teste: integração nos dois casos).
9. **[Segurança]** **Dado** o `state`, **quando** ele é criado, **então** tem 256 bits aleatórios, é assinado com **propósito próprio** (Data Protection com validade; nunca a chave do JWT, para um `state` jamais valer como sessão), carrega tenant, usuário, canal e validade de 10 minutos, e só o SHA-256 dele é gravado; a URL de retorno vem do cadastro do aplicativo, nunca da requisição, e a URL de autorização aponta só para o host que o conector declara (teste: unidade e integração).
10. **[Segurança]** **Dado** o início da conexão, **quando** a URL de autorização é montada, **então** o **PKCE é obrigatório** (S-5): o verificador é gerado com 256 bits, fica cifrado em `oauth_states`, o desafio vai com o método `S256` e a troca do código sempre envia o verificador; aplicativo de canal cujo conector não declara PKCE **não passa a `Active`** sem uma exceção registrada pelo super admin, com o motivo (teste: integração com o conector de teste conferindo desafio e verificador; unidade da regra de ativação).
11. **[Segurança]** **Dado** o início da conexão, **quando** a resposta volta ao navegador, **então** ela põe o **cookie de início** (`HttpOnly`, `Secure`, `SameSite=Lax`, caminho restrito à conclusão, 10 minutos, com um valor aleatório cujo SHA-256 fica no `oauth_state`); ao concluir **sem** o cookie ou com cookie de outro início, a resposta é 400 `invalid_state` e nada é gravado: quem recebeu um link de volta por mensagem não conclui a conexão de outra pessoa (teste: integração com e sem o cookie e com o cookie de outro `state`).
12. **[Segurança]** **Dado** um usuário, **quando** inicia conexões em rajada, **então** a política de limite de taxa da rota (por usuário e tenant) responde 429 depois do limite configurado (teste: integração).
13. **Dado** a volta do canal com `code` e `state`, **quando** a **tela de retorno** (`/app/canais/contas/retorno`) chama `POST /api/v1/marketplaces/oauth/complete` com a sessão do **mesmo usuário** que iniciou, **então** o ERP consome o `state` (uma linha afetada), troca o código pelo token com o verificador, lê o vendedor, reserva o vendedor no índice e grava a conta `Connected`, o **ambiente em que ela nasceu** (`origin_environment`, S-6) e os tokens cifrados **na mesma transação**; publica `ChannelAccountConnected(AccountId, Channel)` e audita quem conectou (teste: integração com o conector de teste).
14. **[Segurança]** **Dado** um `state` já usado, vencido, adulterado, de outro usuário, de outro tenant ou de outro canal, **quando** chega ao `complete`, **então** a resposta é a mesma (400 `invalid_state`), nada é gravado e nenhuma chamada é feita ao canal; com dois `complete` simultâneos do mesmo `state`, só um tem efeito (teste: integração com os seis casos e o de corrida).
15. **[Segurança]** **Dado** um vendedor já ativo em **outra empresa**, **quando** concluo, **então** o token recém-obtido é descartado (revogado só se o conector declara revogação por token, ADR 0060 §3.6), nada é gravado e a tela diz "Esta conta do {canal} já está conectada a outra empresa no BemAqui. Uma conta só pode ficar em uma empresa. Se a conta é sua, fale com o suporte.", sem dizer qual; **nesta** empresa, a tela diz "Esta conta já está conectada." e leva ao detalhe da conta (teste: integração com dois tenants).
16. **Dado** a troca do código falhando (canal fora do ar, código recusado), **quando** concluo, **então** o `state` fica consumido, não há conta, a tela explica e oferece "Tentar de novo"; uma entrada do índice sem conta correspondente é solta pela compensação (teste: integração derrubando a transação do tenant depois da reserva).
17. **[Segurança]** **Dado** a resposta do canal na troca, **quando** ela chega, **então** é tratada como não confiável: sem token de renovação, com validade nula, negativa ou acima do teto configurado, com vendedor fora do formato ou com escopos acima do tamanho, é recusada com erro neutro e nada é gravado (teste: unidade com respostas montadas).

### Aviso aos Proprietários e liberação do índice
18. **[Segurança]** **Dado** uma conta conectada, **quando** a conexão é concluída, **então** todos os membros do grupo Proprietário recebem, pela fila de e-mail, "Uma conta do {canal} foi conectada à sua empresa": quem conectou, quando, o canal e o apelido da conta, com o caminho "Não reconhece? Abra Canais de venda → Contas e desconecte."; o e-mail não leva token, `code`, id interno nem link que execute ação; falha no envio não desfaz a conexão e fica registrada (teste: integração com o remetente de teste; S-5).
19. **[Segurança]** **Dado** um vendedor preso no índice (a empresa antiga não usa mais o sistema, ou a compensação falhou), **quando** o super admin aciona "Liberar vendedor" no painel de plataforma, com 2FA no ato e motivo obrigatório, **então** a entrada do índice é liberada, a conta antiga, se existir, vai a `Disconnected` com o token apagado, tudo é auditado no catálogo e a empresa antiga é avisada por e-mail; a tela mostra só canal, vendedor e empresa atual, e o procedimento (quando usar, como conferir que o pedido é legítimo) fica escrito em `docs/infra/` (teste: integração da plataforma; revisão do documento; S-5).

### Telas
20. **Dado** "Conectar conta" (`marketplaces.create`), **quando** abro, **então** o painel tem três passos (escolher o canal; "Antes de ir", com o código do autenticador, a frase "Você será levado ao {canal} para autorizar. Nada é alterado nos seus anúncios." e o botão "Ir para o {canal}"; e a volta em `/app/canais/contas/retorno`, com "Concluindo a conexão"); canal com módulo não liberado aparece com cadeado e "Funcionalidade não liberada nessa versão do sistema."; cada erro da tabela das telas §4 tem o texto e a ação previstos, e nenhuma mensagem mostra token, código ou resposta do canal (teste: Vitest).
21. **Dado** a conexão concluída, **quando** a tela de retorno termina, **então** ela limpa `code` e `state` do endereço, confirma "Conta conectada: {Canal} — {apelido}" e oferece o próximo passo (definir o local de estoque e, quando a MKT-00e1 existir, "Importar anúncios"); `/app/canais/inicio` nasce com o passo 1 (teste: Vitest).
22. **Dado** as telas desta história, **então** têm carregando, vazio e erro; a 400 px o painel ocupa a tela inteira e o texto sugere o computador; `Ajuda/canais-conectar.md` e `Ajuda/canais-inicio.md` nascem no mesmo commit, com "Por que recebi um e-mail de conta conectada" (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- **Uma conta de vendedor, uma empresa por vez.** O índice do catálogo decide; a mensagem nunca diz qual empresa.
- **Autorização à prova de consentimento induzido (S-5).** 2FA no ato, `state` de uso único, PKCE obrigatório, cookie de início e e-mail aos Proprietários; a volta só redireciona para endereço sob o domínio da plataforma (MKT-00c1).
- **A volta é concluída por rota de tela** (revisão §7): a tela garante a sessão e chama `complete`; a API nunca é destino de redirecionamento.
- **O conector nunca vê o banco nem o cofre.** Quem decifra é o serviço de tokens; o conector recebe o autenticador.
- **Todo número de canal é configuração.** Validade de token e teto de validade vêm de `Limits` do conector (com a fonte da MKT-000), com sobrescrita em `marketplace_apps.connector_limits`.
- **Transições auditadas.** Conectar é de pessoa, com quem e quando.
- **Nenhum dado real** de lojista, credencial ou resposta não saneada em código, seed ou teste.
- **Sem job de renovação aqui:** a conta conectada por esta história usa o token enquanto ele vale; a renovação é da MKT-00b2, que entra antes de qualquer conta real.

## O que muda
- **Tabelas (tenant):** `marketplaces.oauth_states` (com o verificador cifrado e o hash do cookie) e `marketplaces.channel_account_tokens` (modelo §2.1); `channel_accounts.origin_environment`.
- **Tabelas (catálogo, no módulo de plataforma):** `catalog.marketplace_apps` e `catalog.marketplace_seller_index` (modelo §3).
- **Segredos:** `SecretKind.MarketplaceToken` (tenant, item = conta) e `SecretKind.MarketplaceAppCredentials` (plataforma, item = aplicativo), com propósito fixo; registro das colunas no `ReencryptSecretsCommand`.
- **Contrato** (`Platform.Contracts`): `IMarketplaceDirectory` com `AppAsync`, `ClaimSellerAsync`, `ReleaseSellerAsync`, `ResolveSellerAsync` e `PlatformHostAsync` (o host do tenant sob o domínio da plataforma).
- **Conector:** grupo de autorização, parte 1 (`BuildAuthorizationUrl`, `ExchangeCodeAsync`, `GetSellerAsync`, `RevokeAsync`) e a capacidade `Pkce`.
- **Serviço de tokens:** `ChannelTokenStore` e a implementação do `IChannelAuthenticator`.
- **Evento:** `ChannelAccountConnected(AccountId, Channel)`.
- **Endpoints:** iniciar conexão e concluir (`oauth/complete`); no painel de plataforma, o cadastro do aplicativo do canal e "Liberar vendedor".
- **E-mail:** modelo "conta conectada" aos Proprietários.
- **Front:** painel "Conectar conta", `/app/canais/contas/retorno`, `/app/canais/inicio` (passo 1), telas da plataforma; OpenAPI e cliente gerado.
- **Documentação:** procedimento de liberação do índice em `docs/infra/`; adendos às ADR 0007 e 0008 (A-12).

## Telas e estados
- **Conectar conta** (painel de três passos) e **retorno**, conforme [telas](../integracoes/marketplaces/04-telas.md) §4, com a tabela de erros.
- **Primeiros passos:** passo 1 ("Conectar a conta").
- **Plataforma:** cadastro do aplicativo do canal (situação, `client_id`, segredo só de entrada, limites) e "Liberar vendedor".

## Plano de testes
- **Unidade:** criação e conferência do `state`; PKCE (verificador, desafio); validação da resposta de troca; regra de ativação do aplicativo.
- **Integração (Testcontainers):** `ChannelAuthorizationTests` com o conector de teste: conectar com e sem 2FA, PKCE, cookie de início (ausente e trocado), os seis casos de `state` inválido, corrida do `complete`, vendedor em outra empresa (dois tenants), vendedor já conectado, troca falhando com compensação do índice, e-mail aos Proprietários, liberar vendedor, aplicativo indisponível.
- **Segurança:** canário de token, `code`, `state`, verificador e segredo no log da aplicação e no `error_log` do nginx; `SecretExposureTests`; outbox, auditoria e e-mail sem segredo.
- **Regressão:** casos na varredura única; `SecretProtectorTests` (golden), `ReencryptSecretsTests`, `OpenApiDocumentTests`.
- **Arquitetura:** só o serviço de tokens decifra `MarketplaceToken`; tabelas de catálogo no módulo de plataforma.
- **Vitest:** painel, retorno, erros, limpeza do endereço, passo 1.
- Sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- Renovar o token, reautorizar, desconectar, trocar o segredo do aplicativo e a saída da empresa: **MKT-00b2**.
- A rota do domínio central que recebe a volta do canal: **MKT-00c1** (aqui o `complete` é exercitado direto).
- Registro de saúde e a fila de chamadas: **MKT-00d1** e **MKT-00d2**.
- O conector do Mercado Livre e o módulo dele: **MKT-01a**.
- "Avisar quando liberar" do aplicativo não aprovado (telas §4): só a mensagem entra agora.
- Copiar os vínculos de uma conta desconectada para a conta nova (fluxos §1.1).
- E2E: **MKT-01z**.

## Pontos em aberto
- **Domínio central para todas as empresas (D-19, [PO]).** Premissa: a URL de retorno é uma só por canal e vem do cadastro do aplicativo.
- **Mais de uma conta por canal (D-16).** Premissa: aceito; cada conexão cria uma conta.
- **Empresa com domínio próprio (S-5).** A volta só redireciona para endereço sob o domínio da plataforma (MKT-00c1), e o cookie de início e a sessão são do host em que a pessoa iniciou. Premissa: a conexão começa e termina no host do tenant **sob o domínio da plataforma**; quem está no domínio próprio é levado a ele ao acionar "Conectar conta" e entra de novo, se preciso. A confirmar com o PO, porque o tenant piloto usa domínio próprio.
- **Canal que não aceita PKCE.** A MKT-000 responde para o Mercado Livre. Premissa: sem PKCE o aplicativo não é ativado, salvo exceção registrada (CA 10).
- **Fechado (revisão §7) — a volta cai numa rota de tela, não da API.** `/app/canais/contas/retorno` chama `POST …/oauth/complete`.
- **Fechado (S-5) — PKCE.** Obrigatório, com o verificador cifrado em `oauth_states`.
- **Fechado — com que chave o `state` é assinado.** Data Protection com propósito próprio e validade; nunca a chave do JWT (CA 9).
- **Fechado (A-12) — 2FA no ato para conectar** entra como adendo à ADR 0008, aceito junto com a ADR 0060.
- **Fechado — tamanho.** A MKT-00b foi dividida em 00b1 e 00b2 (revisão §2.2, arquitetura 14).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00b, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00b foi dividida, e esta parte fica com conectar e guardar o token; PKCE obrigatório, cookie de início, e-mail aos Proprietários e liberação do índice (S-5); ambiente de origem da conta (S-6); autenticador no lugar do token cru (A-3); catálogo no módulo de plataforma (A-10); volta por rota de tela (§7); "token" fora da tela (§6); caso na varredura única no lugar do retrato (A-13). 22 critérios. | Claude |
