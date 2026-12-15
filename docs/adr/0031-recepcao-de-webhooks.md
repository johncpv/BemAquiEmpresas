# ADR 0031: Recepção de webhooks

- Status: Aceito (21/10/2026). O PO (John) aprovou a decisão D13 da revisão pré-Fases 4 a 8 (`docs/revisoes/2026-10-21-revisao-pre-fases4-8.md`), os pontos 1 a 5 da tabela 3.2 e os achados das seções 4.2 e 4.3 para a FND-16.
- Contexto: a FND-16 cria a única porta de entrada anônima para provedores externos (EmissorFiscal na FIS-01, Inter na BNK-02 e, depois, o WhatsApp). A story gravava o evento recebido e depois enfileirava o processamento, em dois passos: uma queda entre eles deixaria o evento `Received` para sempre. Não estava decidido o host da rota, como ela escapa do middleware de tenant por host, quanto tempo o corpo fica guardado (ele tem dado pessoal), nem como trocar o segredo sem perder avisos. O nginx da VPS não faz mTLS por location, e o Inter assina com mTLS, não com HMAC.
- Complementa as ADRs 0006 (outbox e inbox), 0007 (segredos, adendo de 21/10/2026), 0009 (rotas anônimas, adendo de 21/10/2026), 0015 (log `bqe_masked` só com `$uri`), 0018 (retenção) e 0019 (§12 jobs idempotentes).

## Decisão

### 1. Rota e tenant
- **`POST /webhooks/{provider}/{tenantKey}`**, fora de `/api/v1` (a URL fica cadastrada no provedor e não muda com a versão da API), sem cookie, sem CSRF, sem usuário. Outros métodos: 405, com uma exceção: o **GET de verificação** do provedor que o declara no registro (`SupportsVerificationGet`). O `whatsapp` (ADR 0041, WPP-01) precisa dele: a Meta confirma a URL com `GET ?hub.mode=subscribe&hub.verify_token=…&hub.challenge=…`; o verify token é guardado só como hash e comparado em tempo constante, a resposta é o `hub.challenge` em `text/plain` e nada é gravado em `webhook_events`; token errado devolve a resposta uniforme de recusa.
- **`tenantKey` opaco** (aleatório, guardado no catálogo), nunca o nome nem o host do tenant. O tenant é resolvido pela chave, só se estiver `Active`.
- Atende no **host da plataforma** (ADR 0005 D2), com a location `/webhooks/` **fora da allowlist de IP** do painel da plataforma. O EmissorFiscal também chega por ali, pela URL pública (ADR 0027, adendo de 27/10/2026, que tirou o host interno da API e a rede `bqe-fiscal`).
- **`/webhooks/*` fica fora do middleware de tenant por host**, com teste: a rota nunca resolve tenant pelo `Host` e nenhuma outra rota resolve tenant pelo `tenantKey`.
- Todo provedor do `WebhookProviderRegistry` declara um **validador de origem** (HMAC com timestamp, token na URL ou outro); o teste de arquitetura reprova provedor sem validador. Rate limit por política nomeada, por provedor e tenant.

### 2. Validação por provedor
- **EmissorFiscal:** HMAC-SHA256 do corpo cru com timestamp (janela de 5 min), comparação em tempo constante.
- **Inter (ADR 0032):** sem mTLS no nginx, a origem é conferida por **token `?t=`** na URL (só o hash guardado; o log `bqe_masked` grava só `$uri`, então a query não vai para o log), e **nenhuma baixa acontece pelo corpo**: o handler reconsulta a cobrança no Inter por mTLS antes de qualquer efeito.
- O corpo do webhook **nunca é fonte de verdade** em nenhum provedor: ele só dispara a reconsulta.

### 3. Atomicidade com o outbox
- A recepção grava **na mesma transação** a linha em `shared.webhook_events` e a mensagem do outbox que leva ao handler do provedor; o handler é consumidor com inbox (ADR 0006), então o efeito acontece no máximo uma vez.
- Reserva: um **varredor** recoloca no outbox os eventos `Received` há mais de 5 min sem mensagem processada.
- Resposta ao provedor só depois do commit: 200/202 para aceito ou duplicado, 401 para assinatura inválida (sem detalhe), 404 para tenant ou provedor desconhecido.

### 4. Deduplicação
- `shared.webhook_events` (banco do tenant): `id` (v7), `provider`, `external_id`, `body_sha256`, `event_type`, `received_at`, `payload` (`bytea` ou `text`, guardado como chegou, `[PersonalData]`, anulável depois do expurgo), `status` (`Received`/`Processed`/`Ignored`/`Failed`/`DeadLettered`), `attempts`, `last_error`, `processed_at`, `xmin`.
- Único em `(provider, external_id)` quando o provedor manda id de entrega, e **também em `(provider, body_sha256)`** (o Inter pode reenviar sem id estável); chave composta do provedor quando necessário (Inter: cobrança, situação, data).

### 5. Retenção e acesso ao corpo
- O **corpo é guardado 90 dias** e depois apagado (a linha fica, sem `payload`), por job diário idempotente por tenant; nunca além do necessário. A ADR 0037 inclui o `webhook_events` no inventário de dado pessoal.
- A tela "Eventos recebidos" lista com `fiscal.view` ou `finance.view` (conforme o provedor) e mostra o corpo, **mascarado**, só com `fiscal.approve` ou `finance.approve`, com registro `SensitiveRead`.

### 6. Rotação do segredo
- Rotação com **24 h de sobreposição**: o segredo antigo continua aceito por 24 h depois da troca, e **todo uso do antigo gera alerta** (FND-12) com o provedor e o tenant; depois de 24 h, só o novo.
- Segredos cifrados com `SecretKind.WebhookSecret` (ADR 0007, adendo); o token do Inter guarda só o hash (`webhook_token_hash`, `previous_webhook_token_hash`).

### 7. Segurança
- Teste com dois tenants: um evento de um tenant nunca chega ao outro, nem com `tenantKey` trocado.
- Teste de canário no log da aplicação **e no `error_log` do nginx**: nem corpo, nem token, nem assinatura aparecem.

## Consequências
- **FND-16** implementa as seções 1 a 7 com o provedor de teste `test`; **FIS-01** registra o `emissor-fiscal`; **BNK-02** registra o `inter`; **WPP-01** registra o provedor do WhatsApp, se o BSP usar webhook de situação.
- Adendo de 21/10/2026 à ADR 0007 (segredos novos) e à ADR 0009 (rota anônima `/webhooks/*`).
- `docs/02-arquitetura.md` deixa de citar o tenant pelo nome na URL do webhook; `docs/03-modelo-dados.md` registra `shared.webhook_events`.
- O expurgo do corpo apaga dado de propósito e está coberto por esta ADR (não é migration destrutiva).

## Adendo 25/10/2026 (implementação da FND-16; recomendações aceitas pelo PO em 24/10/2026)
- **Respostas:** 202 para evento aceito, 200 para entrega repetida, **401 sem corpo para toda recusa** (chave inexistente, tenant suspenso, provedor desconhecido, origem inválida), 403 sem corpo no GET de verificação recusado, 413/415/429 antes de ler o corpo e de abrir o banco do tenant, 503 em falha do banco ou schema defasado. Substitui o "404 para tenant ou provedor desconhecido" da §3 (sem enumeração).
- **Anti-replay:** o HMAC cobre `{timestamp}.{corpo}` quando o provedor declara o cabeçalho do timestamp (janela de 5 min), além da deduplicação por id e por SHA-256.
- **Provedor de teste só nos testes:** o build publicado não registra provedor nesta story; o `emissor-fiscal` (FIS-01) e o `inter` (BNK-02) são os primeiros.
- **Credencial:** `shared.webhook_tokens` guarda, por provedor e escopo, o hash do token ou o segredo HMAC cifrado (`webhook-secret`), com o anterior até `previous_valid_until`. Validar exige ler a credencial antes da gravação; a gravação continua uma só (evento + outbox).
- **Rate limit:** política `webhooks` por IP real e provedor (60/min); o abuso por tenant é coberto pelo alerta de 20 recusas em 5 min por provedor e tenant.
- **2FA de novo:** contrato `IStepUpTwoFactor` (BuildingBlocks), implementado pelo Identity, com o código do aplicativo no corpo da ação.

## Adendo de 27/11/2026: Saída (INT-02, ADR 0053)

O espelho de saída usa as tabelas `shared.outbound_webhook_subscriptions`, `outbound_webhook_events`, `outbound_webhook_deliveries` e `outbound_webhook_attempts` e as mesmas regras da entrada, com estas diferenças:

- **Origem:** o evento interno nunca sai cru. O módulo dono traduz o evento de contrato para o aviso público do catálogo v1 (`IOutboundWebhookPublisher`), com o `data` mínimo; o publicador recusa campo fora do catálogo.
- **Assinatura:** `BemAqui-Signature: v1=<hex do HMAC-SHA256 de "{timestamp}.{corpo}">`, segredo por inscrição (`outbound-webhook-secret`), com o anterior por 24 h na troca (`v1=<nova>,v1=<antiga>`) ou invalidado na hora. O segredo só sai no `/oauth/token`.
- **Nova tentativa:** do próprio job (sem o retry do Hangfire), 8 envios em cerca de 2 dias, `Retry-After` até 1 h; depois `DeadLettered` e "Reenviar". Sem pausa automática na v1.
- **SSRF:** URL só `https`, 443, sem credencial, host na lista `Integrations:Conecta:WebhookAllowedHosts`; o `HttpClient` `outbound-webhooks` confere o IP de fato conectado no `ConnectCallback` (faixas privadas, reservadas, IPv4 mapeado, NAT64, 6to4), sem redirecionamento, cookies ou proxy. Rede privada só com `Integrations:OutboundWebhooks:AllowPrivateNetworks` em `Development` e nos testes.
- **Retenção:** o `data` do aviso some em 90 dias quando todas as entregas terminaram; a linha fica.

## Adendo de 06/12/2026 (MKT-00c2, ADR 0060 §5, S-2, S-3, A-11, A-12): caminho de recepção dos avisos dos canais de venda

Os avisos dos canais de venda **não** usam a rota `/webhooks/{provider}/{tenantKey}`: um canal manda todos os avisos do aplicativo para um endereço só, sem chave de empresa nem assinatura que prove a origem. Eles entram por um **caminho de recepção próprio**, em duas etapas:

1. **Rota `POST /webhooks/{canal}`**, anônima, só no host de integrações (`Marketplaces:IntegrationsHost`) e só com `Marketplaces:Notices:Enabled=true` (padrão desligado; 404 em todo outro host e com a recepção desligada; outro método, 405). Na ordem: limite por origem (`marketplaces-notices`, 429), `Content-Type` JSON (415) e 64 KB (413), antes de ler o corpo. Depois, o conector lê **só quatro campos** (canal, vendedor, tópico neutro e id do recurso, conferido contra o formato que o conector declara por tópico, expressão ancorada com tempo-limite), o aplicativo do corpo é comparado em tempo constante com o nosso `client_id`, a lista de endereços de origem do canal (configuração, vazia = sem filtro) e o limite por vendedor (memória) são aplicados, e a linha vai para `catalog.marketplace_notice_inbox` (`ON CONFLICT` no único parcial dos pendentes). **A rota não abre banco de empresa, não consulta módulo, não decifra segredo e não consulta o índice de vendedores**; responde **sempre 200 sem corpo** e só depois de um **tempo mínimo fixo** (`MinResponseMilliseconds`, nunca acima da metade do menor prazo declarado pelos conectores), para não servir de oráculo. Catálogo fora: 503, para o canal reentregar.
2. **Job de entrega** (`marketplaces-notice-delivery`, a cada minuto e acordado pela rota): pega lotes com `FOR UPDATE SKIP LOCKED` e reserva, acha a empresa dona **só pelo índice de vendedores ativos**, descarta vendedor desconhecido/inativo, empresa suspensa ou de teste e canal sem conector (sem tocar em banco de empresa) e entrega no banco da empresa, na mesma transação, a linha de `shared.webhook_events` (provedor = o canal, `ScopeId` = a conta, `ExternalId` = `inbox:{id}`, conteúdo = os quatro campos) e o `WebhookReceived` do outbox. Banco da empresa fora ou schema defasado: a linha fica pendente com espera crescente (30 s, dobrando, até 1 h). O processamento na empresa segue no `ProcessWebhookEventJob`.

- **Provedor por canal** no `WebhookProviderRegistry` (fonte `IWebhookProviderSource`), com dono no **módulo do canal** (A-11), handler `ChannelNoticeHandler` no módulo de canais de venda e o validador `ChannelInbox`, que **sempre recusa** na rota com `tenantKey`: aviso de canal só entra pela caixa de entrada.
- **Nada do corpo é guardado** em tabela, log, auditoria ou alerta. A caixa de entrada não tem coluna para o corpo; o log da rota tem só o canal (se tem conector) e o resultado de uma lista fixa.
- **Alerta próprio** (`marketplace_notice_discards`) por canal e motivo acima do limiar na janela, sem vendedor nem corpo, separado do `webhook_rejections` por tenant.
- **Retenção:** expurgo diário (`marketplaces-notice-purge`) das linhas entregues ou descartadas há mais de `RetentionDays` (7). Pendente nunca é apagado.
- **Leitura pelo módulo:** `GET /api/v1/marketplaces/accounts/{id}/notices` (`marketplaces.view`) e "Processar de novo" do aviso parado (`marketplaces.edit`), por conta, com 404 para conta de outra empresa. As rotas de Configurações → Integrações → Eventos recebidos não mudam.
- Regra de arquitetura: a rota de avisos de canal só escreve no catálogo (`WebhookRulesTests`). Infraestrutura em `docs/infra/host-integracoes.md`.
