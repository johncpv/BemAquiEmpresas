# ADR 0053 — Aplicativos conectados: servidor de autorização no ERP

- **Status:** Aceita (26/11/2026)
- **Stories:** [INT-01](../stories/INT-01-aplicativos-conectados.md), [INT-02](../stories/INT-02-webhooks-de-saida.md), [INT-03](../stories/INT-03-api-integracao-v1.md), [VND-02a](../stories/VND-02a-pedido-de-venda-nucleo.md)
- **Relaciona:** ADR 0052 (integrações), 0003 (ações), 0007 (segredos), 0008 (delegação), 0009 (rotas anônimas), 0011 (tokens opacos), 0031 (webhooks de entrada), 0046 (perfis e exceção manual), 0048 (esquema `Device`)

## Contexto

A ADR 0052 decidiu que o Conecta, os marketplaces e a futura API pública acessam o ERP como **aplicativo conectado**, com OAuth 2.0. O ERP hoje só conhece pessoa, PIN de aparelho, quiosque e aparelho do PDV. Faltava fixar o formato do token, o tipo de cliente, as rotas, os escopos, os códigos de erro e o limite de uso num lugar só, para as stories não divergirem.

## Decisão

1. **Fluxo:** OAuth 2.0 *authorization code* com **PKCE S256 obrigatório** (`plain` recusado), `iss` na resposta (RFC 9207) e `redirect_uri` comparada caractere a caractere. A conexão começa no ERP (intenção de conexão de 10 min, uso único, da mesma pessoa).
2. **Cliente:** o Conecta é aplicativo **primeira parte, cliente confidencial**, `client_secret_basic`, com **um segredo por ambiente** (igual em todos os tenants), guardado como arquivo de secret; o ERP guarda só o SHA-256. PKCE e URI exata são a segunda barreira.
3. **Tokens opacos, só o hash no banco:**
   - acesso `bqa_` (32 bytes, 15 min);
   - *refresh* `bqr_`, rotativo a cada uso na mesma família; reuso de um substituído fora da tolerância de 10 s **revoga a família e a conexão** e alerta os Proprietários; 90 dias sem uso expira;
   - código de autorização (60 s, uso único; reapresentado, revoga o que emitiu).
   O token nunca é JWT, então nunca vale como sessão de pessoa.
4. **Esquema `App`** aceito **só em `/api/v1/integration/*`**, com a marca `ConnectedAppEndpoint`; as rotas de aplicativo não aceitam sessão de pessoa. O principal não tem `sub`: tem `app`, `conn`, `grantor` e `tid`. A auditoria grava o autorizador com a origem "Integração {aplicativo}". Rotas da própria conexão (`/integration/connection`, leitura da inscrição de avisos) exigem só token válido e o módulo `conecta`.
5. **Escopos** (fonte única; `AllowedScopes` do Conecta): `catalog.view`, `inventory.view`, `parties.view`, `parties.create`, `parties.edit` (restrito: documento nunca muda; contato só preenche campo vazio), `sales.view`, `sales.create`, `sales.edit`, `finance.view`, `fiscal.view`, `projects.view`. `quotes.create` fica fora da v1 (ATD-03). `sales.approve` e as demais ações reservadas da ADR 0008 **nunca** são concedidas.
6. **Delegação:** concessão = pedidos ∩ `AllowedScopes` ∩ permissões efetivas de quem autorizou; a cada chamada, efetiva = concessão ∩ permissões atuais do autorizador (que já limitam aos módulos liberados). Ninguém concede o que não tem; perda de permissão vale na chamada seguinte.
7. **Códigos de erro únicos:** 401 `invalid_token` para toda falha de token (desconhecido, vencido, revogado, outro tenant, rota errada); 401 `app_grantor_inactive` (autorizador desativado, conexão suspensa); 403 `insufficient_scope` (ação fora da efetiva); 403 `module_not_released`; 429 `rate_limited`. Os do OAuth seguem a RFC 6749 §5.2.
8. **Limite de uso único:** política `app-api` por conexão (leituras e escritas por minuto no parâmetro de plataforma `Integrations:AppRateLimit`, ajustável por exceção), usada pela INT-01 e pela INT-03; buscas de cliente por documento ou telefone têm limite próprio, teto diário por tenant e alerta de anomalia (INT-03).
9. **Amarração da intenção:** no primeiro `inspect`, o ERP grava o hash de `state + code_challenge + redirect_uri` na intenção e exige o mesmo no `consent`. Telas `/oauth/*` com `Referrer-Policy: no-referrer` e `frame-ancestors 'none'`. Consentimento com **2FA de novo**.
10. **Vida da conexão:** no máximo uma ativa por aplicativo e tenant; **nova autorização a cada 12 meses** (aviso 30 dias antes; vencida, suspensa); autorizador desativado suspende; 2FA do autorizador zerado **não** suspende, mas notifica os Proprietários. Revogação dos dois lados (RFC 7009).
11. **Cache de revogação:** busca do token por hash com cache de 30 s invalidado na revogação. Com uma instância (hoje), o efeito é imediato; com várias, o atraso máximo é de **30 s**.
12. **Módulo `conecta`** (área Sistema, ações `view` e `edit`, esta não reservada), **fora de todos os perfis**, liberado por empresa por exceção manual no painel de plataforma (ADR 0046).
13. **Idempotência para aplicativo:** chave com escopo `tid + conexão + rota + hash do corpo`; a mesma chave ou o mesmo `externalId` com outro corpo responde 409 e nunca devolve outro recurso. Origem, aplicativo e autor vêm do token, nunca do corpo.

## Adendos a outras ADRs

- **ADR 0009 (rotas anônimas):** entram na lista `/api/v1/oauth/token` e `/api/v1/oauth/revoke`, anônimas de pessoa mas **autenticadas pelo cliente** (`client_secret_basic`), com rate limit próprio e corpo fora do log.
- **ADR 0007 (segredos):** novo `SecretKind.OutboundWebhookSecret` → `outbound-webhook-secret`, segredo de assinatura dos avisos de saída por inscrição, com o anterior guardado durante 24 h na troca.
- **BNK-02:** a baixa do boleto passa a publicar também `BillingSlipPaid` no outbox, na mesma transação; o efeito interno síncrono não muda.

## Consequências

- O `EndpointAuthorizationTests` ganha a classe "aplicativo conectado" e o fato "esquema `App` só em `/api/v1/integration/*`".
- O `PermissionHandler` ganha o ramo do principal de aplicativo (hoje lê só `sub`).
- O `IdempotencyFilter` passa a usar a conexão no escopo para principal de aplicativo (o autorizador sozinho não distingue conexões).
- A API pública (API-01) reaproveita tudo isto com cadastro de aplicativo de terceiros; aí o segredo passa a ser por aplicativo.
- Risco aceito: com várias instâncias, uma revogação pode levar até 30 s para valer em todas.

## Adendo de 28/11/2026 (INT-04, decisões do PO de 27/11/2026)

- **§5 (escopos):** entram `quotes.create` ("Abrir pedidos de orçamento") e `conecta.send_whatsapp` ("Mandar avisos do ERP pelo WhatsApp do Conecta"). Este é ação específica nova do módulo `conecta` (ADR 0003), porque não há módulo `whatsapp` e criar um só para o escopo mudaria menu e liberação. O catálogo de avisos ganha `whatsapp_message.requested` (escopo `conecta.send_whatsapp`, `data = {id, template, not_after}`, sem telefone, nome ou variáveis). Conexão ativa sem um escopo que hoje seria concedido, ou inscrição sem um tipo de aviso que a concessão permitiria, mostra "O Conecta pode ganhar" com "Autorizar de novo": a conexão nova nasce com os escopos e a inscrição com os tipos, numa vez só.
- **§13 (idempotência e dono do pedido):** o escopo da `Idempotency-Key` passa a ser `tid + aplicativo + rota + hash do corpo` (claim `app`), e o pedido criado por aplicativo pertence ao **aplicativo + tenant**: `sales.orders.source_app_id` = `connected_apps.id` e `source_connection_id` = a conexão que criou (só trilha). Ações, limite de pedidos em aberto, unicidade do `externalId` e idempotência sobrevivem a reconectar. Consequência acima ("O `IdempotencyFilter` passa a usar a conexão") fica substituída.
- **§14 (novo): pareamento, cabeçalhos e prova de identidade.**
  1. **Pareamento:** "Conectar" exige o código de pareamento gerado no Conecta (`XXXX-XXXX`, letras e números sem 0, O, 1, I e L); o ERP só confere o formato e o leva à `StartUrl` como `pairing=`. Em "Autorizar de novo" (já existe conexão ativa ou suspensa) o código é opcional. A volta do Conecta é `/app/configuracoes/integracoes/conecta?conectado=1`.
  2. **`BemAqui-Connection: <connection_id>`** em todo aviso, fora da assinatura (que segue sobre `{timestamp}.{corpo}`), para o recebedor achar o segredo sem ler corpo não autenticado. O campo `tenant` do aviso é o **identificador da empresa (slug)**, estável, e não o host. O `resource` de todo tipo é uma rota do `integration-v1` (`/orders/{id}`, `/charges/{título}`, `/invoices/{id}`, `/connection`).
  3. **Segredo reentregável:** o `webhook_secret` pendente (conexão nova ou troca) vai em toda resposta do `/oauth/token` até o aplicativo renovar com o `bqr_` de uma resposta que o levou (o token de renovação guarda a versão do segredo que levou); só então é baixado. Repetir o `bqr_` dentro dos 10 s de tolerância também devolve o segredo.
  4. **`BemAqui-On-Behalf-Of: <id opaco>;<primeiro nome>`** (até 80 caracteres, nome sanitizado): a trilha mostra "Integração Conecta (autorizada por Fulano) · atendente {nome}". Não muda permissão nenhuma.
  5. **Prova de identidade:** contato gravado por aplicativo fica marcado até uma pessoa confirmar no ERP (`phoneSetByApp` na busca por telefone; o Conecta não aceita esse telefone como prova). `POST /integration/customers/{id}/identity-challenges` manda um código de 6 dígitos (10 min) ao e-mail ou telefone do cadastro que não veio de aplicativo e devolve só o destino mascarado; 3 desafios por cliente e 20 por aplicativo por hora (contados sob trava na transação da gravação; reconectar não zera); `…/verify` compara em tempo constante, com no máximo 5 tentativas, e responde 410 quando vencido. Pelo telefone, o código sai pela mensagem de autenticação da ATD-06a; até ela existir, 422 `channel_unavailable`.
- **Revisão de segurança do PR da INT-04 (28/11/2026):**
  1. **Migração dos pedidos (`ConnectedAppsInt04`):** todo pedido de conexão existente passa a ter `source_app_id` = aplicativo da conexão e a conexão em `source_connection_id`. Na colisão do índice único `(origin, source_app_id, external_id)` (o mesmo `externalId` em duas conexões do aplicativo), o pedido mais novo fica com o `externalId`; o outro fica com ele nulo e o valor original vai para a auditoria (`Updated`, origem "Sistema · migration INT-04"). Pedido de conexão apagada fica com `source_app_id` nulo e o id antigo em `source_connection_id`. **O `Down` não reverte esse mapeamento** (só apaga `source_connection_id`): voltar exige restaurar o dump de antes do deploy.
  2. **Código de identidade:** contagem e gravação na mesma transação, sob `pg_advisory_xact_lock` por cliente e por aplicativo; o limite de 20 por hora é **por aplicativo** (reconectar não zera). O HMAC do código usa um pepper do servidor derivado por HKDF de `Auth:SigningKey` (fora do banco, nunca em log); trocar a chave só invalida os desafios pendentes. O job `identity-challenges-purge` (de hora em hora, por tenant) apaga o desafio vencido ou encerrado há mais de 24 h.
  3. **`GET /integration/invoices/{id}`** passa a ter a mesma guarda do `/danfe`: nota sem destinatário responde 404 igual (INT-03 CA 20). Substitui a decisão (9) do Change Log da INT-04.

## Adendo de 30/11/2026 (INT-05): registro do ambiente pela tela

- **§2 (cliente):** o `client_secret` por ambiente continua, mas **nasce no Conecta** quando o ambiente se registra pela tela (Super Admin → Ambientes ERP no Conecta; Plataforma → Conecta no ERP) e fica **cifrado no banco do Conecta** (AES-256-GCM do `IntegrationSecretProtector`); o ERP recebe e guarda **só o SHA-256** (`catalog.conecta_registrations`). O registro exige código de uso único do Conecta (60 bits, 10 min, preso ao host), **2FA de novo** do super admin da plataforma e **prova de domínio**: o Conecta busca em `https://<host>/api/v1/public/conecta-registration/{proofId}` um HMAC que só o ERP que iniciou sabe calcular. A troca é em **duas fases**: o ERP grava o hash pendente e confirma com um `confirmToken`; só então o Conecta passa a usar o segredo novo. Na rotação, o anterior vale 10 min depois da confirmação.
- **Convivência:** a variável `Integrations__Conecta__ClientSecretHash` (configuração antiga) **continua aceita** e tem precedência para `StartUrl`, `RedirectUris` e `WebhookUrl`; o registro preenche o que está vazio e soma os hashes. No Conecta, ambiente registrado vem antes do arquivo `ClientSecretFile`; ambiente revogado nunca cai no arquivo (falha fechada).
- **§11 (cache):** os hashes aceitos ficam em memória e são recarregados a cada 30 s e na mudança feita pela própria instância; com várias instâncias, uma revogação leva até 30 s para valer em todas (mesmo risco aceito).
- **Revogação não propaga** entre os lados (não há canal autenticado fora do OAuth): cada tela avisa para revogar também no outro lado.
