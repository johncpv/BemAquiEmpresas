# MKT-00c2 — Avisos: caixa de entrada, roteamento e defesa

| Campo | Valor |
|---|---|
| ID | MKT-00c2 |
| Título | Os avisos de cada canal chegam ao host de integrações por um caminho de recepção novo: a rota grava só quatro campos numa caixa de entrada do catálogo, responde sempre igual e no mesmo tempo, sem abrir banco de empresa; um job leva cada aviso à empresa dona pelo índice de vendedores, e o módulo só pede a reconsulta |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §1 (item 3), §2.2, §3 (S-2, S-3, S-9), §4 (A-10, A-11, A-12) · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípio 1), §5 (Roteador central) e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §3, §5.1 (avisos), §5.8 e §10 (pontos 1, 2 e 17) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §4 e §15.3 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §4 e §5 · [ADR 0031](../adr/0031-recepcao-de-webhooks.md) (recebe adendo) · ADR 0009 (recebe adendo) · ADR 0052 §5 (revisada no ponto do `tenantKey`) |
| Dependências | MKT-00c1 (host de integrações), MKT-00b1 (índice de vendedores) |
| Bloqueia | MKT-00j1, MKT-01b |
| Repositórios | ERP (e a configuração do nginx na VPS) |
| Ordem | 4 do marco M1 (em paralelo com a MKT-00d1) |

> **Texto de tela.** Diz-se **"aviso do canal"**, nunca "webhook", "tópico" nem "payload". A pessoa vê a lista de avisos da conta com o assunto em português ("Pedido", "Anúncio", "Envio") e a situação.

## User story
Como **dono da empresa**, quero **que os avisos do canal cheguem à minha empresa e a nenhuma outra, e que um aviso falso não mude dado meu nem gaste as minhas chamadas ao canal**, para **receber o que acontece no canal sem atraso e sem risco**.

## Contexto (conferido no código em 03/12/2026)
- **A rota de avisos de hoje exige a chave do tenant.** `WebhookEndpoints.RoutePattern` é `/webhooks/{provider}/{tenantKey}/{pathToken?}` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Webhooks/WebhookEndpoints.cs:27`), anônima, fora do OpenAPI, com limite de taxa pela política `webhooks` (`:38-55`); o tenant é resolvido só pelo `tenantKey` (`:131-136`).
- **O receptor de hoje só valida credencial guardada e responde de formas diferentes.** Os validadores são HMAC, assinatura com carimbo de tempo e token na URL (`Webhooks/WebhookOriginValidators.cs:74`, `:177`, `:318`); a recepção abre o banco do tenant e faz commit antes de responder (`Webhooks/WebhookReceiver.cs:66`; ADR 0031 §3). Para canal que **não assina** o aviso e exige resposta rápida, isso não serve: é preciso um **caminho de recepção novo** (S-3).
- **Todo provedor declara validador de origem, handler e módulo dono com `view` e `edit`** (`Webhooks/WebhookProviders.cs:92-128`); a fila do provedor precisa estar em `JobQueues.All` (`:117-120`).
- **Módulo desligado já vira "ignorado".** O `ProcessWebhookEventJob` confere `tenant.IsReleased(definition.OwnerModule)` e marca `Ignored` (`Webhooks/WebhookProcessing.cs:138-141`); é `TenantJob`, com 10 tentativas e depois `DeadLettered` (`:73-77`, `:171-189`). O handler nunca trata o corpo como verdade (`:36-43`).
- **As rotas de "Eventos recebidos" exigem `settings`.** `GET /settings/integrations/events`, o conteúdo e o reprocessamento estão sob `RequireModule("settings")` e `settings.view` (`Webhooks/WebhookEndpoints.cs:72-86`): quem só tem `marketplaces.view` **não** as acessa. O módulo precisa de uma leitura própria.
- **Limites da recepção de hoje.** Corpo de até 64 KiB e 60 por minuto por IP e provedor (`Webhooks/WebhookCredentials.cs:32` e `:38`). O alerta de recusas é por provedor **e tenant** (`Webhooks/WebhookRejectionMonitor.cs:14-16`): não serve para recusa sem tenant.
- **Varreduras que esta história toca.** `WebhookRulesTests.So_a_rota_de_webhook_resolve_tenant_pelo_tenantKey` e `Rota_de_webhook_e_mapeada_uma_vez_no_Host_e_fora_do_OpenAPI` (`tests/BemAqui.Architecture.Tests/WebhookRulesTests.cs:55` e `:64`); a lista `Anonymous` (`EndpointAuthorizationTests.cs:23`).
- A MKT-00c1 entrega o host de integrações; a MKT-00b1, o índice de vendedores no catálogo; a MKT-000, o prazo de resposta, o formato do recurso por tópico e os endereços de origem dos avisos do Mercado Livre.

## Glossário
- **Caixa de entrada:** `catalog.marketplace_notice_inbox`, no catálogo. Guarda de cada aviso **só quatro campos lidos**: canal, vendedor, tópico e id do recurso (mais o instante de chegada e a situação). Nunca o corpo.
- **Job de entrega:** o job da plataforma que lê a caixa de entrada, acha a empresa dona pelo índice de vendedores e entrega o aviso a ela.
- **Reconsulta:** a leitura do recurso no canal, com a credencial da conta dona. É a única fonte de dado.
- **Destino do aviso:** a porta interna (`IChannelNoticeSink`) que recebe conta, tópico neutro e id do recurso.
- **Memória curta de recurso negado:** registro de vida curta de que o canal negou um recurso a uma conta; enquanto vale, aviso do mesmo recurso não pede nova reconsulta.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant com conta conectada e `marketplaces` (ou só o módulo do canal) desligado depois, **quando** chega um aviso para o vendedor dele, **então** o aviso é entregue e marcado **`Ignored`** com o motivo, nenhuma reconsulta é pedida e nenhum token é decifrado (teste: casos acrescentados a `MarketplacesDisabledSweepTests`, um por módulo).
2. **Dado** a configuração padrão (recepção de avisos de canal desligada), **quando** a aplicação sobe, **então** `POST /webhooks/{canal}` não existe em host algum; e a rota de hoje `/webhooks/{provider}/{tenantKey}` não muda: respostas, limites e provedores são os de antes (teste: integração sem a chave; a suíte `WebhookTests` passa sem alteração).
3. **Dado** o catálogo, **quando** a migration roda, **então** só entra `catalog.marketplace_notice_inbox`, mapeada no módulo de plataforma (A-10), com os quatro campos, o instante de chegada, a situação e as tentativas; **não existe coluna para o corpo**; nenhuma tabela de tenant muda (teste: migration sobre cópia; arquitetura).

### A rota
4. **[Segurança]** **Dado** `POST /webhooks/{canal}` no host de integrações, **quando** as varreduras rodam, **então** a rota está na lista `Anonymous` com a justificativa (adendo à ADR 0009), fora do OpenAPI, e é um **caminho de recepção próprio**, descrito no adendo à ADR 0031: **não abre escopo de tenant, não consulta módulo e não decifra segredo** antes de responder; a regra de arquitetura passa a dizer "a rota de avisos de canal só escreve no catálogo" (teste: `EndpointAuthorizationTests` e `WebhookRulesTests` atualizados; integração contando escopos de tenant abertos, que é zero; S-3, A-12).
5. **Dado** uma requisição recusada por forma, **quando** chega, **então** a ordem é a da recepção atual: 429 (limite por origem), 415 (tipo de mídia) e 413 (acima de 64 KiB), antes de ler o corpo e de tocar no catálogo; outro método responde 405 (teste: integração).
6. **[Segurança]** **Dado** um aviso legível, **quando** a rota o recebe, **então** o conector extrai (`ParseNotification`) e a rota grava na caixa de entrada **só os quatro campos**: canal, vendedor, tópico e id do recurso; o corpo não é gravado em tabela, log, auditoria nem alerta, e campos a mais (situação "pago", valores, endereço) são descartados ali mesmo (teste: integração com corpo carregado de campos extras, conferindo a linha gravada e o log; S-2).
7. **[Segurança]** **Dado** um aviso aceito, repetido, de vendedor desconhecido, com o aplicativo do corpo diferente do nosso, ilegível (JSON quebrado, campo ausente, tipo errado), acima do limite por vendedor ou vindo de endereço fora da lista, **quando** chega, **então** a resposta é **sempre a mesma** (200, sem corpo, mesmos cabeçalhos) e sai **no mesmo tempo**: a rota não consulta o índice de vendedores e só responde depois de um tempo mínimo fixo, configurado abaixo do prazo do canal; a rota não serve de oráculo para descobrir quem é cliente (teste: integração comparando status, cabeçalhos e a distribuição do tempo de resposta entre os sete casos; S-3).
8. **[Segurança]** **Dado** o id do recurso, **quando** o conector o lê, **então** ele é conferido contra o **formato declarado por tópico** (por exemplo, só dígitos para pedido; prefixo e dígitos para anúncio), com tamanho máximo; endereço completo, `..`, barra, texto longo ou formato de outro tópico tornam o aviso ilegível; o recurso **nunca é usado como endereço** (teste: unidade com o conector de teste e corpos maliciosos, um por tópico; S-2).
9. **[Segurança]** **Dado** uma rajada de avisos para o **mesmo vendedor**, vinda de muitas origens, **quando** passa do limite por vendedor configurado, **então** os avisos acima do limite são descartados (com a resposta de sempre) e contados, **além** do limite por origem, que continua valendo; o limite por vendedor é em memória, não consulta o catálogo (teste: integração com vários IPs e um vendedor; S-2).
10. **[Segurança]** **Dado** a **lista de endereços de origem** do canal na configuração do conector, **quando** ela está preenchida, **então** aviso vindo de endereço fora dela é descartado e contado; **vazia**, não há filtro por endereço; a lista nunca fica no núcleo nem no código do conector, só em configuração, e a leitura do endereço real respeita o proxy configurado (teste: integração com lista vazia, com endereço dentro e fora; S-2).
11. **Dado** o mesmo aviso reentregue (mesmos quatro campos) enquanto o anterior ainda não foi entregue, **quando** chega, **então** existe uma linha só na caixa de entrada (teste: integração).

### Da caixa de entrada à empresa
12. **Dado** linhas pendentes na caixa de entrada, **quando** o job de entrega roda, **então** ele as lê em lotes de tamanho máximo configurado, acha a empresa dona de cada uma pelo índice de vendedores e entrega, **sempre com `tenantId`**, gravando no banco da empresa, **na mesma transação**, a linha em `shared.webhook_events` (provedor = o canal; conteúdo = os quatro campos) e a mensagem do outbox; só depois marca a linha da caixa como entregue; repetir a entrega não duplica (teste: integração; falha entre as gravações não deixa linha órfã nem duplicada).
13. **Dado** um aviso de vendedor desconhecido ou inativo no índice, ou de empresa suspensa, **quando** o job o encontra, **então** ele é descartado e contado, sem tocar em banco de empresa; **dado** o banco da empresa fora do ar ou com schema defasado, **então** a linha fica pendente e é tentada de novo com espera crescente: aviso aceito **nunca é perdido** por indisponibilidade nossa (teste: integração por caso).
14. **[Segurança]** **Dado** dois tenants com contas do mesmo canal, **quando** chega um aviso do vendedor de A, **então** nenhuma linha nasce em B: a empresa vem só do índice, e o handler confere que a conta é daquele tenant (teste: integração com dois tenants).
15. **[Segurança]** **Dado** um aviso entregue, **quando** o handler roda, **então** **nenhum dado de negócio é gravado a partir dele**: o handler só entrega ao destino do aviso a conta, o tópico neutro e o id do recurso; conta em `Paused`, `AccessExpired` ou `Disconnected` deixa o evento `Ignored` com o motivo, e a varredura recupera depois (teste: integração conferindo que nada além de `webhook_events` muda, e por situação).
16. **[Segurança]** **Dado** um recurso que o canal **negou** à conta numa reconsulta (não existe ou é de outro vendedor), **quando** chega outro aviso do mesmo recurso dentro do prazo configurado, **então** o handler o marca `Ignored` com "Recurso negado pelo canal há pouco" e **não pede** nova reconsulta; passado o prazo, pede de novo (teste: integração com o relógio controlado; S-2).
17. **Dado** o provedor de cada canal no `WebhookProviderRegistry`, **quando** a aplicação sobe, **então** ele tem o validador "vendedor conhecido pela caixa de entrada" (ou a assinatura, quando o canal assina), handler no módulo `Marketplaces` e, como dono, o **módulo do canal**, que tem `view` e `edit` (A-11); canal sem validador derruba a subida, como hoje (teste: arquitetura).
18. **Dado** descartes na rota e no job, **quando** passam do limiar configurado por canal, **então** sai um alerta de plataforma próprio, separado do `webhook_rejections` por tenant, com o canal, o motivo e a contagem, sem corpo nem vendedor (teste: unidade do monitor e integração).
19. **Dado** o job diário de manutenção da plataforma, **quando** roda, **então** apaga da caixa de entrada as linhas entregues ou descartadas há mais que o prazo configurado (teste: integração com o relógio controlado).

### Leitura própria do módulo
20. **[Segurança]** **Dado** a aba **Avisos** do detalhe da conta e `marketplaces.view`, **quando** abro, **então** `GET /api/v1/marketplaces/accounts/{id}/notices` lista os avisos **daquela conta** (assunto, id do recurso, quando chegou, situação e motivo), sem corpo, porque não há corpo guardado; "Processar de novo" exige `marketplaces.edit`; conta de outra empresa responde 404; as rotas de Configurações → Integrações → Eventos recebidos **continuam exigindo `settings`** e não são alteradas (teste: integração de permissão e de IDOR; `EndpointAuthorizationTests`).
21. **Dado** a aba Avisos, **então** tem carregando (linhas-esqueleto), vazio ("Nenhum aviso recebido ainda. Os avisos chegam quando algo muda na sua conta do canal.") e erro ("Não foi possível carregar os avisos" com "Tentar de novo"); a 400 px as linhas viram cartões; `Ajuda/canais-contas-avisos.md` nasce no mesmo commit e explica "aviso do canal" e por que um aviso pode ficar "Ignorado" (teste: Vitest; cobertura de ajuda).

### Prazo e ida a produção
22. **Dado** o prazo de resposta que o conector declara em `Limits`, **quando** o teste de carga da rota roda (marcado como carga), **então** o tempo até a resposta fica registrado nesta história e abaixo do prazo; e a recepção de avisos **só é ligada em produção** (chave de configuração, desligada por padrão) depois de a fila própria da MKT-00d1 estar no ar: `docs/infra/` registra a ordem e o bloco do nginx (teste: carga com o conector de teste, fora do PR; revisão do documento; S-9).

## Regras de negócio e técnicas
- **Aviso nunca é verdade.** Ele só diz qual recurso reler; a reconsulta usa a credencial da conta dona, e o canal confirma ou nega.
- **A rota não abre banco de empresa** (S-3): escreve no catálogo e responde. Quem leva à empresa é o job.
- **Só quatro campos** (S-2). Nada do corpo é guardado, em lugar algum.
- **Sem oráculo.** Mesma resposta e mesmo tempo para todo aviso que passa pela forma.
- **A caixa de entrada e o índice não têm dado pessoal** nem dado de negócio.
- **Limite por origem e por vendedor**, lista de endereços de origem e alerta próprios, todos em configuração.
- **Nada é perdido por indisponibilidade nossa**; o que se descarta é o que não é de ninguém.
- **Jobs sempre com `tenantId`** ao tocar numa empresa; o processamento na empresa continua no `ProcessWebhookEventJob`.
- **Adendos de ADR** no mesmo PR: ADR 0031 (caminho de recepção de avisos de canal) e ADR 0009 (rota anônima), aceitos junto com a ADR 0060 (A-12).
- **Nenhum dado real**: avisos montados ou saneados (MKT-000) e o conector de teste.

## O que muda
- **Configuração:** recepção de avisos de canal (desligada por padrão), tempo mínimo de resposta, limites por origem e por vendedor, lista de endereços de origem por canal, limiar de alerta, tamanho do lote de entrega, prazo da memória de recurso negado.
- **Tabela (catálogo, no módulo de plataforma):** `catalog.marketplace_notice_inbox`.
- **Rota anônima:** `POST /webhooks/{canal}` no host de integrações (fora do OpenAPI).
- **Conector:** grupo de avisos (`ParseNotification` → canal, vendedor, aplicativo, tópico neutro, id do recurso) e o formato do id por tópico.
- **Plataforma:** job de entrega e expurgo da caixa de entrada; monitor de descartes; `IMarketplaceDirectory` com a leitura e a marcação da caixa.
- **Webhooks:** provedor por canal, com dono no módulo do canal.
- **Módulo:** `ChannelNoticeHandler` (`IWebhookHandler`), a porta `IChannelNoticeSink` e a memória curta de recurso negado.
- **Endpoints:** avisos da conta (lista) e "Processar de novo".
- **Front:** aba **Avisos** no detalhe da conta; OpenAPI e cliente gerado.
- **Testes de arquitetura:** `WebhookRulesTests` e a lista de rotas anônimas.

## Telas e estados
- **Conta do canal → aba Avisos:** lista com assunto, recurso, quando e situação; carregando, vazio e erro.
- **Eventos recebidos** (Configurações → Integrações): os provedores de canal entram na lista existente, para quem tem `settings`.

## Plano de testes
- **Unidade:** formato do id por tópico; limite por vendedor; lista de endereços; monitor de descartes; memória de recurso negado.
- **Integração (Testcontainers):** `ChannelNoticeInboxTests` com o conector de teste e dois tenants: recusas por forma, os sete casos de resposta igual, quatro campos, dedupe, entrega, vendedor desconhecido, empresa suspensa, banco fora, vendedor trocado, conta em cada situação, recurso negado, leitura própria com permissão e IDOR, expurgo, módulo desligado.
- **Segurança:** comparação de resposta e de tempo (sem oráculo); nada do corpo gravado; rota sem escopo de tenant.
- **Regressão:** `WebhookTests` sem alteração; `EndpointAuthorizationTests`; `WebhookRulesTests`; casos na varredura única.
- **Carga (fora do PR):** tempo de resposta da rota e vazão do job de entrega.
- Sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- A volta da autorização: **MKT-00c1**.
- A fila que executa a reconsulta, a fatia do orçamento para aviso e o teto de pendentes: **MKT-00d1** (aqui a porta `IChannelNoticeSink` só registra o aviso como processado, "sem reconsulta configurada", até a fila ligar).
- O que cada tópico do Mercado Livre dispara e a lista de avisos perdidos: **MKT-01b**.
- Empresa com instalação dedicada (D-19). Canais que avisam por fila, e não por HTTP (Amazon, MKT-03).
- E2E: **MKT-01z**.

## Pontos em aberto
- **Aviso que chega antes do índice.** Na conexão, um aviso pode chegar antes de o vendedor estar no índice e é descartado. Premissa: aceito; a primeira varredura depois de conectar cobre.
- **Tempo mínimo de resposta.** Premissa: metade do prazo do canal, configurável; a MKT-000 confirma o prazo.
- **Fechado (S-3) — rota sem `tenantKey` e prazo de resposta (modelo §10, pontos 1 e 17).** A caixa de entrada no catálogo entra **desde o início**, e não "se a medição reprovar"; é um caminho de recepção novo, com adendo à ADR 0031.
- **Fechado (S-2) — validador mais fraco que HMAC (modelo §10, ponto 2).** Vendedor conhecido, quatro campos, formato do id por tópico, limite por vendedor, lista de endereços e memória de recurso negado; e o aviso nunca é verdade.
- **Fechado (S-2) — endereço de origem dos avisos.** É configuração do conector; vazia quando o canal não publica.
- **Fechado — acesso aos avisos com `marketplaces.view`.** As rotas existentes exigem `settings`; o módulo ganhou leitura própria, por conta (CA 20).
- **Fechado (A-11) — dono do provedor.** É o módulo do canal, com `view` e `edit`.
- **Fechado (S-9) — ordem entre os avisos e a fila.** A porta nasce aqui; a recepção só é ligada em produção com a fila própria da MKT-00d1.
- **Fechado — tamanho.** A MKT-00c foi dividida em 00c1 e 00c2 (revisão §2.2, arquitetura 2).
- **Decisão (pendente de confirmação do PO) — memória de recurso negado.** Fica na memória do processo da API (por empresa, conta, tipo e recurso; teto de 50 mil chaves), não no banco. Reiniciar a API esquece; o pior caso é uma reconsulta a mais.
- **Decisão (pendente de confirmação do PO) — catálogo fora.** A rota responde 503 (o canal reentrega), igual para todo aviso; não é oráculo, porque não depende do aviso.
- **Decisão (pendente de confirmação do PO) — empresa de teste.** Aviso de vendedor ligado a empresa de teste (sandbox) é descartado como "empresa inativa": canal real não fala com empresa de teste.
- **Decisão (pendente de confirmação do PO) — "Processar de novo".** Só para aviso **parado** (`DeadLettered`); aviso processado ou ignorado responde 409. O botão só aparece no parado.
- **Decisão (pendente de confirmação do PO) — aplicativo ausente no corpo.** Canal que não manda o aplicativo no aviso não tem o que conferir; o aviso segue pelas outras defesas. Canal que manda é comparado em tempo constante com o `client_id` do nosso aplicativo (guardado por 1 minuto).
- **Decisão (pendente de confirmação do PO) — tempo mínimo.** O menor entre o configurado (300 ms) e a metade do menor prazo de resposta declarado pelos conectores; um valor só para todos os canais, para o tempo não dizer nada. O registro do tempo de carga (CA 22) fica para a rodada de carga do CI.
- **Decisão (pendente de confirmação do PO) — canal que assina o aviso.** Nenhum canal desta fase assina; o validador de assinatura por canal fica para a história do canal que assinar. Até lá, todo canal usa o validador da caixa de entrada.
- **Decisão (pendente de confirmação do PO) — reconsulta.** A porta `IChannelNoticeSink` padrão não pede reconsulta e marca o aviso como processado até a MKT-01b ligar o que cada tópico dispara.

## Revisão de segurança
A revisão aprovou o merge e pediu as correções abaixo, aplicadas no mesmo PR (recepção segue desligada por padrão; a rota responde 200 sem corpo depois do tempo mínimo).

| Achado | O que foi feito |
|---|---|
| **M1** Atacante silencia os avisos de um vendedor (id público, `AllowedSources` vazio) | O limite por vendedor já vinha depois do filtro de origem e passou a ser por **(canal, origem, vendedor)**. Em produção, com a recepção ligada, `AllowedSources` é **obrigatório** para todo canal com conector (o validador derruba a subida); Development e Testing podem deixá-lo vazio. Documentado em `docs/infra/host-integracoes.md`. |
| **M2a** IPv6 multiplica partições do limite por IP | Partição por prefixo /64 (`ChannelNoticeRoute.SourceKey`), também no limite por vendedor. |
| **M2b** Caixa de entrada sem teto | `MaxPendingInbox` (padrão 50.000): contagem limitada (`LIMIT`) em cache de 5 s; acima, o aviso não é gravado, conta como descarte `caixa_cheia` (métrica e alerta) e a resposta é a mesma. |
| **M2c** Lixo de vendedor desconhecido por 7 dias | Linhas descartadas por `vendedor_desconhecido` saem em 1 hora; o expurgo passou a rodar de hora em hora. |
| **M2d** nginx | `limit_req_zone bqe_notices` (30 req/s por IP, rajada 60, 429) declarada no próprio arquivo de `conf.d` (contexto http) e aplicada ao bloco `/webhooks/`. |
| **M3a** Empresa fora prende os trabalhadores | Disjuntor por empresa na rodada: a primeira falha adia as outras linhas dela (30 s, sem tentar e sem gastar tentativa). |
| **M3b** Rodadas concorrentes | Trava consultiva do PostgreSQL (`pg_try_advisory_lock`) por rodada: quem chega com a trava ocupada sai na hora. O `NoticeDeliveryKicker` já limitava a um pedido a cada 2 s por processo; os extras saem sem trabalho. |
| **M3c** Lote e reserva | Lote padrão de 200 para 50; a rodada para em 60 s e solta a reserva do que não alcançou (a reserva de 2 min nunca vence no meio do lote). |
| **M3d** Timeout | Cada entrega a uma empresa tem 20 s (`CancelAfter`); estouro vira retentativa. Não há ponto simples para encurtar o timeout de conexão do banco da empresa, então o limite é pela entrega inteira. |
| **B1** Retentativa infinita | `MaxDeliveryAttempts` (padrão 24); depois, descarte com o motivo `max_attempts` e o alerta existente. |
| **B2** Falha no alerta vira 500 | `try/catch` com log (só o tipo do erro) em volta do registro do descarte. |
| **B3** Requisição abortada vira log de erro | `OperationCanceledException` do `Task.Delay` com a requisição abortada sai sem erro. |

Só documentado: `AllowedSources` no compose (a variável por canal entra no bloco `environment` ao ligar).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00c, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00c foi dividida, e esta parte fica com os avisos; caixa de entrada no catálogo com quatro campos, caminho de recepção novo, resposta igual e no mesmo tempo, rota sem banco de empresa (S-3); limite por vendedor, endereços de origem, formato do id por tópico e memória de recurso negado (S-2); ida a produção só com a fila própria (S-9); leitura própria do módulo no lugar do acesso por `marketplaces.view` às rotas de `settings`; dono do provedor no módulo do canal (A-11); casos na varredura única (A-13). 22 critérios. | Claude |
| 06/12/2026 | 1.0 | Implementada: rota `POST /webhooks/{canal}` no host de integrações (desligada por padrão), caixa de entrada `catalog.marketplace_notice_inbox`, job de entrega e expurgo, monitor de descartes, provedor por canal com o validador da caixa de entrada, `ChannelNoticeHandler`, memória de recurso negado, aba Avisos, adendos às ADRs 0031 e 0009, bloco do nginx e `docs/infra/host-integracoes.md`. Decisões pendentes do PO em Pontos em aberto. | Claude |
| 06/12/2026 | 1.1 | Revisão de segurança: M1, M2, M3, B1, B2 e B3 corrigidos (seção "Revisão de segurança"). | Claude |
