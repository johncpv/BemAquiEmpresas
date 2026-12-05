# MKT-00d1 — Fila de chamadas: ordem, limite e orçamento do aplicativo

| Campo | Valor |
|---|---|
| ID | MKT-00d1 |
| Título | Toda chamada ao canal passa por uma fila por conta, que junta pedidos repetidos, nunca roda dois da mesma chave ao mesmo tempo, respeita o limite da conta e as cotas do orçamento do aplicativo, divide a vez entre as contas, limita o que aviso pode gastar e tenta de novo com espera crescente |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 04/12/2026; aguarda revisão de segurança) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.2, §3 (S-1, S-2, S-9), §4 (A-1, A-10) e §8 (item 6) · [Plano](../integracoes/marketplaces/00-plano.md) §1.3 (lacuna 11), §5 (Fila de chamadas) e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.3, §2.6, §3 e §10 (pontos 3 e 16) · [fluxos](../integracoes/marketplaces/03-fluxos.md) regras gerais e §6.4 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §6 · ADR 0006 (jobs por tenant) · ADR 0019 §12 (jobs idempotentes) |
| Dependências | MKT-00a |
| Bloqueia | MKT-00d2, MKT-00e1, MKT-01b |
| Repositórios | ERP |
| Ordem | 2 do marco M1 (em paralelo com a MKT-00b1) |

> **Texto de tela.** Esta história não tem tela própria: o que a pessoa vê da fila está na "Saúde da integração" (MKT-00d2). Os textos de erro que ela produz nunca levam "rate limit", "429", "dead letter", "token" nem o corpo da resposta do canal.

## User story
Como **dono da empresa**, quero **que o sistema fale com o canal no ritmo que o canal aceita, sem perder nem repetir nada e sem que outra empresa ou um aviso falso gaste as minhas chamadas**, para **não ter a conta limitada pelo canal nem ficar para trás na fila**.

## Contexto (conferido no código em 03/12/2026)
- **Filas do Hangfire são lista fixa.** `JobQueues.All` tem `default`, `outbox`, `email`, `fiscal` e `maintenance` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Jobs/GlobalRecurringJob.cs:48-57`). O servidor é **um só**, com `Queues = JobQueues.All` e `WorkerCount` padrão 2 (`Jobs/JobsServiceCollectionExtensions.cs:17` e `:54-55`): **um processo de jobs e dois trabalhadores para todas as filas**. "Trabalhadores próprios" para uma fila pediria um segundo processo, que não existe.
- **Todo job deriva de `TenantJob`, `GlobalRecurringJob` ou `PlatformJob`** (`tests/BemAqui.Architecture.Tests/JobRules.cs:14-15`); o `TenantJob` exige `tenantId` e não roda para tenant não ativo (`Jobs/TenantJob.cs:13-34`); o recorrente global tem o filtro `ShouldEnqueueAsync` (`GlobalRecurringJob.cs:21-24`).
- **Argumento de job e evento levam só ids.** A varredura `PersonalDataInventoryTests.Eventos_do_outbox_e_argumentos_de_job_levam_so_ids` (`tests/BemAqui.Architecture.Tests/PersonalDataInventoryTests.cs:110`) já cobre.
- **O provedor de aviso declara a fila** e o registro recusa fila fora de `JobQueues.All` (`Webhooks/WebhookProviders.cs:34` e `:117-120`).
- **Não há fila comum de chamadas externas.** O padrão de "parou depois de N tentativas, com aviso e Reprocessar" está no `ProcessWebhookEventJob` (`Webhooks/WebhookProcessing.cs:73-77` e `:192-210`); o envio de avisos de saída tem nova tentativa própria, sem o retry do Hangfire (ADR 0031, adendo de 27/11/2026).
- **Não existe** `sync_requests`, `channel_throttle` nem `health_events`. O `catalog.marketplace_apps` (com `connector_limits` e a pausa) nasce na MKT-00b1 e na MKT-00b2.
- **O que a revisão achou (arquitetura 3, segurança 2 e 8).** No desenho anterior, um pedido que chegava com o anterior da mesma chave em execução saía em paralelo (dois envios do mesmo anúncio fora de ordem); o orçamento do aplicativo era uma fração fixa por conta, que desperdiça ou estoura; uma conta grande ocupava os dois trabalhadores; e avisos forjados podiam gastar todo o orçamento da conta.
- A MKT-00a entrega a conta, o registro de conectores, `Limits`, os erros neutros (inclusive `AppUnauthorized`) e a tabela `sync_cursors`.

## Glossário
- **Pedido de chamada:** uma linha de `sync_requests`: o que precisa ser feito no canal, para qual conta, com qual chave.
- **Junção (coalescência):** só existe um pedido pendente por conta, tipo e chave; o repetido é descartado, porque a execução lê o valor do momento.
- **Serialização por chave:** dois pedidos da mesma conta, tipo e chave nunca rodam ao mesmo tempo; o pendente espera o que está rodando.
- **Orçamento da conta:** quantas chamadas a conta pode fazer na janela (`channel_throttle`).
- **Cota do aplicativo:** bloco de chamadas da janela do aplicativo, reservado no catálogo por uma conta para uso próximo; a soma das cotas nunca passa do limite do aplicativo.
- **Fatia de aviso:** a parte máxima do orçamento da conta que pedidos nascidos de aviso podem gastar numa janela.
- **Registro morto:** pedido que esgotou as tentativas (`DeadLettered`), com alerta e "Reenviar".
- **Evento de saúde:** uma linha de `health_events`; o mesmo problema soma ocorrências em vez de virar linha nova.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única roda, **então** os casos desta história passam: os recorrentes da fila não enfileiram nada para ele; um job já enfileirado confere de novo no início e sai sem chamar o canal nem reservar cota; os pedidos pendentes ficam como estão; e nenhum pedido de chamada nasce de aviso, porque o aviso fica `Ignored` (teste: casos acrescentados a `MarketplacesDisabledSweepTests`).
2. **Dado** todos os tenants e o catálogo, **quando** as migrations rodam, **então** só entram `sync_requests`, `channel_throttle` e `health_events` no schema `marketplaces` e `catalog.marketplace_app_quotas` no catálogo (mapeada no módulo de plataforma); o tipo do pedido (`kind`) é **texto conferido no domínio, sem `CHECK` fechado**, para história nova não alterar restrição (teste: migration sobre cópia; unidade recusando tipo desconhecido; A-10).

### Fila e ordem
3. **Dado** `JobQueues`, **quando** a aplicação sobe, **então** existe a fila `channels` em `JobQueues.All`, e fica **registrada a premissa** (ADR 0060): **um processo de jobs, dois trabalhadores para todas as filas**; a história não promete trabalhador próprio, e as medidas dos CAs 8 e 9 é que impedem a sincronização de ocupar `outbox` e `fiscal`; se a medição da carga mostrar que não basta, entra uma história de infraestrutura para o segundo processo (revisão §8, item 6) (teste: unidade do registro; integração enfileirando em `channels` e em `outbox` ao mesmo tempo e medindo a espera do `outbox`; A-1).
4. **Dado** dez pedidos do mesmo tipo e chave para a mesma conta, **quando** são enfileirados enquanto o primeiro está pendente, **então** existe **uma** linha `Pending` (índice único parcial e `ON CONFLICT DO NOTHING`) (teste: integração).
5. **Dado** um pedido **em execução** e outro pendente com a **mesma conta, tipo e chave**, **quando** um trabalhador procura o que executar, **então** o pendente **não sai** enquanto o anterior roda; ele sai logo depois e lê o valor do momento; com dois trabalhadores em paralelo, o canal nunca recebe duas chamadas simultâneas da mesma chave nem uma chamada com valor mais antigo depois de uma com valor mais novo (teste: integração de concorrência com o conector de teste registrando ordem e sobreposição; A-1).
6. **[Segurança]** **Dado** o `payload` de um pedido, **quando** é gravado, **então** só leva ids e chaves do esquema do tipo; campo fora do esquema é recusado, e não há dado pessoal nem token em `payload`, `last_error`, argumento de job ou `health_events.data` (teste: unidade por tipo; varredura de dado pessoal).
7. **Dado** dois trabalhadores, **quando** retiram pedidos da mesma conta, **então** nenhum pedido é executado duas vezes (`FOR UPDATE SKIP LOCKED`), e a ordem respeita a prioridade: pedido do canal antes de estoque, estoque antes de preço, importação e varredura por último (teste: integração de concorrência e de ordem).
8. **Dado** o job que executa a fila, **quando** é enfileirado, **então** é um `TenantJob` com `tenantId` e, como argumento, só o id da conta; ele confere no início os dois módulos e a situação da conta: `Paused`, `AccessExpired` ou `Disconnected` deixam o pedido pendente, sem contar tentativa (teste: `JobRulesTests`; integração por situação).
9. **[Segurança]** **Dado** uma conta com milhares de pedidos pendentes, **quando** o job dela roda, **então** ele executa no máximo o **lote** e o **tempo** configurados e termina, voltando ao **fim da vez**: as outras contas, da mesma empresa e de outras, são atendidas em **rodízio**, e nenhuma espera mais que o tempo máximo de uma execução vezes o número de contas com pendência; uma empresa não ocupa a fila (teste: integração com uma conta cheia e três contas com um pedido cada, em dois tenants, medindo a ordem de atendimento; S-9).

### Limite de taxa e orçamento
10. **Dado** o orçamento da conta esgotado na janela, **quando** há pedido pendente, **então** ele não é executado e ganha `not_before` no início da próxima janela (teste: integração com o conector de teste contando chamadas).
11. **Dado** o orçamento do **aplicativo**, **quando** uma conta vai executar, **então** ela reserva no catálogo uma **cota** (bloco de chamadas, de tamanho configurado) da janela corrente, numa escrita só por bloco, e consome a cota em memória; cota não usada vence com a janela; conta sem pendência não segura cota; a soma das cotas de todas as empresas **nunca passa** do limite do aplicativo, e, esgotado o limite, todas param até a janela virar, sem fração fixa por conta (teste: integração com dois tenants e limite pequeno, contando chamadas no conector de teste e escritas no catálogo; A-1).
12. **[Segurança]** **Dado** o canal respondendo "muitas chamadas" (`RateLimited`), **quando** o escopo é a conta, **então** só a conta pausa (`channel_throttle.paused_until`); quando é o aplicativo, todas as empresas daquele canal pausam (pausa no catálogo) e as cotas da janela são zeradas; o tempo pedido pelo canal é tratado como entrada não confiável, com piso e teto de configuração, e sem ele vale a espera crescente (teste: integração com tempo negativo, zero e absurdo).
13. **Dado** os limites em uso, **quando** leio de onde vêm, **então** são os de `Limits` do conector (com a fonte da MKT-000), com sobrescrita em `marketplace_apps.connector_limits`; nenhum número de canal existe no núcleo (teste: unidade; varredura de nome e número de canal fora da pasta do conector).

### Avisos não tomam a fila
14. **[Segurança]** **Dado** pedidos de reconsulta nascidos de aviso (`origin = Webhook`, entregues pela porta `IChannelNoticeSink` da MKT-00c2), **quando** a conta executa, **então** eles gastam no máximo a **fatia de aviso** configurada do orçamento da conta na janela; atingida a fatia, esperam a próxima janela, e os pedidos de outras origens (estoque, preço, pessoa) seguem com o restante do orçamento (teste: integração com rajada de avisos montados e pedidos de estoque no meio, contando as chamadas por origem; S-2).
15. **[Segurança]** **Dado** o **teto** de pedidos pendentes nascidos de aviso por conta, **quando** ele é atingido, **então** o aviso seguinte **não é descartado**: no lugar de um pedido por recurso, a fila garante **um** pedido de **varredura** daquele assunto para a conta (junção pela chave do assunto), que relê tudo o que mudou desde a última marca; nasce o evento de saúde "Muitos avisos do canal: conferindo tudo de uma vez" (teste: integração enchendo o teto e conferindo que nenhum recurso avisado fica sem ser relido; S-2).

### Nova tentativa e erros
16. **Dado** uma falha `Transient`, **quando** acontece, **então** o pedido volta a pendente com espera crescente e variação aleatória, até o número de tentativas configurado; esgotado, vira `DeadLettered`, abre o evento de saúde `CallFailed` e avisa quem tem `marketplaces.edit`, com a ação "Reenviar" (teste: integração).
17. **[Segurança]** **Dado** `Unauthorized` (erro **da conta**), **quando** acontece, **então** a fila pede a renovação à porta `IChannelTokens` e repete uma vez; se a conta vai a "Acesso vencido", o pedido fica pendente, sem contar tentativa; **dado** `AppUnauthorized` (erro **do aplicativo**), **então** a fila registra a recusa no catálogo (só canal, empresa e hora) e **só pausa o aplicativo com corroboração**: recusas de pelo menos N empresas distintas (padrão 3) dentro da janela (padrão 15 min); com a corroboração, a pausa é **escalonada** (começa em 15 min e dobra a cada repetição até 24 h), a plataforma é alertada com `tenantId` e `accountId`, os pedidos de **todas** as contas daquele canal ficam pendentes sem contar tentativa e **nenhuma conta muda de situação**; uma recusa **isolada** é tratada como erro da conta afetada (espera com tentativa, evento de saúde) e gera alerta, sem pausar ninguém (teste: integração com a porta de tokens de teste, nos dois casos e com dois tenants, mais o escalonamento e o teto; S-1; revisão de segurança I-2).
18. **[Segurança]** **Dado** `Rejected(code, safeMessage)`, **quando** acontece, **então** o pedido vira `Failed`, sem nova tentativa até mudar, e `last_error` guarda só o código e a mensagem segura, cortada em 300 caracteres; o corpo da resposta do canal nunca é gravado nem logado; **dado** `NotFound` numa reconsulta nascida de aviso, **então** o pedido é concluído sem efeito e o recurso entra na memória curta de recurso negado da MKT-00c2 (teste: integração com mensagem montada trazendo HTML e texto longo, e com recurso negado; S-2).
19. **Dado** o mesmo problema repetido, **quando** é registrado, **então** `health_events` soma `occurrences` na linha aberta (único parcial por conta, tipo e referência) e a linha fecha sozinha quando a causa some (teste: integração).
20. **[Segurança]** **Dado** `marketplaces.edit`, **quando** aciono "Reenviar" num pedido `Failed` ou `DeadLettered`, **então** ele volta a pendente com as tentativas zeradas, a ação é auditada e a rota tem limite de taxa por usuário; pedir "Reenviar" ou o detalhe de um pedido de outra conta ou de outra empresa responde 404 (teste: integração, inclusive de IDOR com dois tenants).
21. **Dado** o job diário de manutenção, **quando** roda (por tenant, com `tenantId`), **então** apaga pedidos `Done` com mais de 7 dias, `DeadLettered` com mais de 90 e eventos de saúde resolvidos há mais de 180; os prazos são configuração (teste: integração com o relógio controlado).
22. **[Segurança]** **Dado** o módulo, **quando** a varredura de arquitetura roda, **então** nenhuma tela, endpoint ou consumidor chama o conector direto: só o executor da fila e o fluxo de autorização (teste: arquitetura, com o caso que a regra acusa).

## Regras de negócio e técnicas
- **Toda chamada ao canal passa pela fila.**
- **A execução lê o valor do momento.** O pedido diz o que conferir, não o valor: por isso a junção não perde dado; e a serialização por chave garante que o último valor é o que fica no canal (A-1).
- **A fila não usa o retry do Hangfire** para a chamada: a nova tentativa é dela, com `not_before`.
- **Dois orçamentos:** o da conta e as cotas do aplicativo, reservadas no catálogo por bloco (o menor entre o bloco configurado, o saldo da conta na janela e os pedidos vencidos; a sobra não usada volta ao fim da execução). A pausa do aplicativo vale para todas as empresas e **satura** a cota da janela, em vez de apagá-la.
- **Um job por conta, com reserva própria (I-1).** "Reenviar", "Tentar agora" e a varredura só enfileiram o job se a reserva do lugar for conseguida; o job solta ou renova **só a própria** reserva. A chamada ao canal tem tempo máximo de no máximo um terço da reserva do pedido (M-3); o teto geral de pendentes por conta vale para qualquer origem e o assunto da varredura vem de lista fechada por executor (M-4); "Tentar agora" é auditado (M-6).
- **Um processo, dois trabalhadores** (premissa registrada): por isso lote e tempo máximos e rodízio (S-9).
- **Aviso não toma a fila** (S-2): fatia máxima do orçamento e teto que vira varredura, nunca descarte.
- **Erro do aplicativo não derruba conta** (S-1).
- **Token só na hora e só em memória**, pela porta de tokens; a fila nunca o grava.
- **Jobs sempre com `tenantId`**; o recorrente global filtra por módulo liberado e o job confere de novo.
- **Mensagem de erro é segura por construção**: código neutro e `safeMessage`, nunca resposta bruta.
- **Nenhum dado real**: conector de teste e respostas montadas ou saneadas.

## O que muda
- **Tabelas (tenant):** `marketplaces.sync_requests`, `marketplaces.channel_throttle` e `marketplaces.health_events` (modelo §2.3 e §2.6).
- **Tabela (catálogo, no módulo de plataforma):** `catalog.marketplace_app_quotas` (aplicativo, janela, reservado).
- **Jobs:** fila `channels` em `JobQueues`; executor da fila (`TenantJob`), com lote, tempo e rodízio; recorrente global que acorda as contas com pendência; expurgo diário.
- **Contratos internos:** `ISyncQueue` (enfileirar), `ISyncExecutor` (um por tipo de pedido, registrado pela história dona), `IChannelTokens` (porta de tokens, implementada pela MKT-00b2), `IChannelHealth` (registrar e fechar evento).
- **Catálogo** (`Platform.Contracts`): `IMarketplaceDirectory.ReserveQuotaAsync` e a leitura da pausa do aplicativo.
- **Ligação com a MKT-00c2:** a porta `IChannelNoticeSink` passa a enfileirar o pedido de reconsulta, com a fatia e o teto.
- **Endpoints:** "Reenviar" e "Tentar agora" (usados pela tela da MKT-00d2).
- **Configuração:** lote e tempo por execução, tamanho da cota, fatia de aviso, teto de pendentes de aviso, tentativas, piso e teto de espera.
- **ADR 0060:** registro da premissa de um processo e dois trabalhadores.

## Telas e estados
Não há tela nesta história. "Reenviar" e "Tentar agora" aparecem na **Saúde da integração** (MKT-00d2), com os estados de lá.

## Plano de testes
- **Unidade:** junção; esquema do `payload` por tipo; tipo desconhecido; cálculo da espera; piso e teto do tempo pedido pelo canal; fatia de aviso.
- **Integração (Testcontainers):** `ChannelQueueTests` com o conector de teste: junção, serialização por chave, concorrência, prioridade, situação da conta, lote e rodízio (dois tenants), orçamento da conta, cotas do aplicativo (dois tenants), pausa por conta e por aplicativo, fatia de aviso, teto que vira varredura, falha transitória até o registro morto, erro da conta e do aplicativo, recusado, recurso negado, saúde somando ocorrências, "Reenviar", IDOR, expurgo.
- **Regressão:** casos na varredura única; `JobRulesTests`.
- **Arquitetura:** job com `tenantId`; conector só chamado pelo executor; fila `channels` registrada; catálogo no módulo de plataforma.
- **Carga (fora do PR):** conta com milhares de pedidos pendentes e a espera das filas `outbox` e `fiscal`, marcada como carga; é a medição que decide o segundo processo de jobs.
- Sem Vitest (não há tela), sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- A tela "Saúde da integração", o cartão na Visão geral e os avisos por e-mail: **MKT-00d2**.
- Os executores de cada tipo de pedido (importar anúncios, publicar estoque e preço, buscar pedido e os demais): cada um na história dona.
- A varredura de cada assunto: **MKT-00e1** (anúncios), **MKT-00g2** (estoque), **MKT-00j1** (pedidos) e **MKT-01b** (avisos perdidos). Aqui só o pedido de varredura é garantido (CA 15).
- Renovação do acesso: **MKT-00b2** (aqui só a porta).
- Segundo processo de jobs: história de infraestrutura, se a carga pedir (revisão §8, item 6).
- E2E: **MKT-01z**.

## Pontos em aberto
- **Segundo processo de jobs (revisão §8, item 6).** Premissa: não entra agora; a carga desta história é a medição que decide.
- **A fila precisa do token da MKT-00b2, que não é dependência dela.** Premissa: a 00d1 define a porta `IChannelTokens` e testa com uma implementação de teste; a MKT-00b2 a implementa. As duas andam em paralelo, e quem chegar por último liga.
- **Varredura pedida antes de existir o executor.** O CA 15 garante o pedido de varredura; enquanto a história dona do assunto não registra o executor, ele fica pendente e visível na Saúde. Premissa: aceito, porque os avisos só vão a produção com as histórias donas (S-9).
- **Fechado (A-1) — como contar o orçamento do aplicativo entre empresas.** Cotas reservadas no catálogo, por bloco; a fração fixa por conta saiu.
- **Fechado (A-1) — fila própria com trabalhadores próprios (modelo §10, ponto 16).** Fila `channels` no processo único, com a premissa registrada.
- **Fechado (A-10) — `CHECK` de `kind`.** Texto conferido no domínio, sem `CHECK` fechado.
- **Fechado (S-2) — teto de pendentes vindos de aviso.** Vira varredura, nunca descarte.
- **Fechado (modelo §10, ponto 3) — limite por conta e por aplicativo.** Os dois.
- **Fechado — tamanho.** A MKT-00d foi dividida em 00d1 (fila) e 00d2 (saúde) (revisão §2.2, arquitetura 3).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00d, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00d foi dividida, e esta parte fica com a fila; serialização por conta, tipo e chave, cotas do orçamento do aplicativo no catálogo e premissa de um processo e dois trabalhadores (A-1); lote e tempo máximos com rodízio (S-9); fatia máxima para reconsulta de aviso e teto que vira varredura (S-2); erro do aplicativo não derruba conta (S-1); tipo sem `CHECK` fechado (A-10); casos na varredura única (A-13). 22 critérios. | Claude |
| 04/12/2026 | 0.3 | Achados da revisão de segurança do PR #355: reserva do job por conta e cota do aplicativo proporcional e devolvida (I-1), pausa do aplicativo corroborada e escalonada (I-2), cota saturada na pausa (M-1), upsert da cota dentro da transação (M-2), tempo da chamada menor que a reserva (M-3), tetos de pendentes e assunto fechado (M-4), regra de arquitetura só dentro do módulo (M-5) e auditoria de "Tentar agora" (M-6). | Claude |
