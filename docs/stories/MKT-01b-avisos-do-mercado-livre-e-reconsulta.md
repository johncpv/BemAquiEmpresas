# MKT-01b — Avisos do Mercado Livre e reconsulta

| Campo | Valor |
|---|---|
| ID | MKT-01b |
| Título | O conector do Mercado Livre lê os avisos do canal, traduz cada tópico para um pedido de reconsulta na fila e busca os avisos que o canal não conseguiu entregar; nenhum dado nasce do corpo do aviso |
| Tamanho | P |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípio 1), §6 e §10 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §3 (item 6), §4 (Avisos, Prazo do aviso, Limite de taxa) e §6 (o que ficou sem fonte) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §5.1 (avisos) e §10 (pontos 2 e 17) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §4 e §6.3 · [telas](../integracoes/marketplaces/04-telas.md) §12 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §4 e §5 · [ADR 0031](../adr/0031-recepcao-de-webhooks.md) §2 · MKT-00c, MKT-00d |
| Dependências | MKT-00c, MKT-00d |
| Bloqueia | MKT-01e |
| Repositórios | ERP |
| Ordem | 5 do marco M1 (em paralelo com a MKT-01a) |

> **Texto de tela.** Diz-se **"aviso do canal"**. A pessoa não vê tópico, recurso nem número de tentativas.

## User story
Como **dono de uma empresa que vende no Mercado Livre**, quero **que o sistema fique sabendo na hora do que muda na minha conta e vá conferir no canal antes de mexer em qualquer coisa**, para **receber as novidades sem atraso e sem que um aviso falso altere os meus dados**.

## Contexto (conferido no código em 03/12/2026)
- **O corpo do aviso nunca é verdade.** É regra de todo provedor (ADR 0031 §2) e está na interface do handler: ele "reconsulta a fonte antes de qualquer efeito" (`src/BuildingBlocks/BemAqui.BuildingBlocks/Webhooks/WebhookProcessing.cs:36-43`).
- **A base já recebe e roteia.** A MKT-00c entrega `POST /webhooks/{canal}` no domínio central, o validador "vendedor conhecido", a gravação em `shared.webhook_events` com o outbox e a porta `IChannelNoticeSink`; a MKT-00d entrega a fila (`ISyncQueue`), a junção de pedidos repetidos, o orçamento de chamadas e a saúde.
- **Dedupe.** O provedor pode declarar uma chave composta quando o canal não manda id de entrega (`Webhooks/WebhookProviders.cs:39-40`), como o Inter faz.
- **Processamento.** O `ProcessWebhookEventJob` é `TenantJob`, marca `Ignored` quando o módulo dono não está liberado (`WebhookProcessing.cs:138-141`) e para depois de 10 tentativas com aviso (`:73-77`).
- **Recorrentes.** Varredura periódica é um `GlobalRecurringJob` que enfileira um `TenantJob` por tenant com o módulo liberado (`Jobs/GlobalRecurringJob.cs:21-24`).
- **O que se levantou do canal, só por trecho de busca** (benchmark §4): tópicos `orders_v2`, `shipments`, `items`, `questions`, `messages` e `payments`; o aviso traz recurso, tópico e número de tentativas; resposta em até 500 ms; depois de 8 tentativas em 1 hora o aviso é dado como perdido e fica 2 dias numa lista de perdidos; o aviso não é assinado. **Ficou sem fonte** (benchmark §6): os endereços de origem dos avisos e o tópico de reclamações.
- **Executores de reconsulta.** Nesta altura do marco só existe o de anúncio (`FetchListing`, MKT-00e); os de pedido e de envio chegam no marco M3.

## Glossário
- **Tópico:** o assunto do aviso, como o canal o chama.
- **Tópico neutro:** o assunto traduzido pelo conector (`Order`, `Shipment`, `Listing`…), que o núcleo entende.
- **Recurso:** o que o aviso manda reler; dele o conector extrai só o id.
- **Avisos perdidos:** os que o canal desistiu de entregar e guarda por pouco tempo numa lista consultável.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant com `marketplaces` ou `marketplace_mercadolivre` desligado, **quando** chega um aviso do Mercado Livre para o vendedor dele, **então** o aviso é gravado como **ignorado** com o motivo, nenhum pedido de reconsulta nasce, nenhum token é decifrado e a busca de avisos perdidos não roda para ele; para os demais tenants nada muda (teste: integração desligando cada módulo).

### Ler o aviso
2. **Dado** um aviso montado no formato do canal, **quando** o conector o lê (`ParseNotification`), **então** devolve o vendedor, o aplicativo, o tópico neutro, o id do recurso e o instante de envio; campos a mais são ignorados (teste: unidade com um aviso montado por tópico).
3. **[Segurança]** **Dado** um corpo com JSON quebrado, campo ausente, tipo errado ou recurso fora do formato esperado do tópico (endereço completo, `..`, texto longo), **quando** chega, **então** o conector o declara inválido e o roteador responde 200 e descarta; o recurso **nunca é usado como endereço**: só o id extraído e validado segue adiante (teste: unidade com corpos montados maliciosos).
4. **[Segurança]** **Dado** um aviso cujo aplicativo não é o nosso, ou cujo vendedor não está ativo no índice, **quando** chega, **então** é descartado com a mesma resposta do aceito, sem revelar se a conta existe (teste: integração; a comparação das respostas é a da MKT-00c, repetida com o corpo deste canal).
5. **Dado** dois avisos iguais (mesmo tópico, recurso e instante de envio), **quando** chegam, **então** existe um evento só; **dado** vários avisos do mesmo recurso em instantes diferentes, **então** existe **um** pedido de reconsulta pendente (teste: integração).

### Do tópico à reconsulta
6. **Dado** um aviso aceito, **quando** o handler roda, **então** o tópico vira pedido de chamada na fila: anúncio → `FetchListing`, pedido → `FetchOrder`, envio → `FetchShipment`, com a chave de junção pelo recurso e a origem `Webhook`; tópico que o ERP não usa (perguntas, mensagens) ou desconhecido fica `Ignored` com "Tópico não usado"; tópico cujo executor ainda não existe nesta versão fica `Ignored` com "Sem reconsulta para este tópico nesta versão" (teste: integração por tópico).
7. **[Segurança]** **Dado** um aviso com o vendedor de A apontando um recurso que é de B, **quando** a reconsulta roda, **então** ela usa o token da conta de A, o canal nega ou devolve recurso de outro vendedor, o conector devolve erro neutro e **nada é gravado** em A nem em B; em nenhum caso um dado é gravado a partir do corpo do aviso (teste: integração com dois tenants e o servidor falso do canal).
8. **[Segurança]** **Dado** uma rajada de avisos forjados para um vendedor conhecido, **quando** chegam, **então** o limite de taxa do roteador corta por IP, a fila mantém no máximo um pedido pendente por recurso e, acima do teto de pedidos pendentes originados de aviso por conta (configuração), os novos são descartados com um evento de saúde; o orçamento de chamadas da conta nunca é ultrapassado (teste: integração contando as chamadas ao servidor falso).

### Avisos perdidos
9. **Dado** uma conta `Connected`, **quando** o recorrente de conferência dispara, **então** um `TenantJob` por tenant (com `tenantId`) enfileira a consulta dos avisos perdidos desde a última marca (`ListMissedNoticesAsync`), e cada um vira o mesmo pedido de reconsulta do CA 6; a janela, a paginação e a frequência vêm de `Limits` (teste: integração com a lista montada).
10. **Dado** a consulta de perdidos trazendo algo que nenhum aviso entregou, **quando** termina, **então** nasce o evento de saúde `WebhookGap` com a contagem, e a marca avança só depois de enfileirar tudo (teste: integração, inclusive com falha no meio).

### Configuração do canal
11. **Dado** os números e nomes do canal (nomes dos tópicos, prazo de resposta do aviso, tentativas, permanência dos perdidos, formato do recurso por tópico), **quando** procuro por eles, **então** estão só no conector, em `Limits` e no mapa de tópicos, marcados **"a confirmar na documentação oficial"**; o prazo de resposta declarado é o usado na medição da MKT-00c, repetida com o corpo deste canal e registrada nesta história (teste: varredura do nome de canal; carga fora do PR).
12. **[Segurança]** **Dado** o repositório, **quando** a varredura roda, **então** os avisos de teste são montados, com ids fictícios, sem id de vendedor, de pedido ou de anúncio reais (teste: varredura de dado real da MKT-01a).

### Tela e ajuda
13. **Dado** a tela "Eventos recebidos" e a Saúde da integração, **quando** abro, **então** os avisos aparecem com o provedor "Mercado Livre" e a Saúde mostra, em "Números do dia", os avisos recebidos e os recuperados pela conferência, com carregando, vazio ("Nenhum aviso recebido ainda.") e erro; a 400 px os números ficam em uma coluna; `Ajuda/canais-saude.md` explica "aviso do canal" e a conferência no mesmo commit; o evento `WebhookGap` oferece o próximo passo "Ver o que foi recuperado" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Aviso só dispara reconsulta.** O handler entrega conta, tópico neutro e id; a fila relê o canal com o token da conta dona.
- **O recurso é um id, não um endereço.** O conector monta a chamada a partir do id validado, nos hosts fixos do canal.
- **Mapa de tópicos é do conector.** O núcleo só conhece tópicos neutros; tópico novo do canal não quebra nada: fica ignorado.
- **A conferência cobre o que se perde.** Aviso descartado, atrasado ou nunca enviado é recuperado pela lista de perdidos e, depois, pela varredura de cada assunto (anúncios na MKT-00e; pedidos no marco M3).
- **Jobs sempre com `tenantId`**, conferindo os dois módulos e a situação da conta no início.
- **Sem migration.** Usa `shared.webhook_events`, `sync_requests` e `health_events`.
- **Nenhum dado real** e nenhum número de canal fora do conector.

## O que muda
- **Conector do Mercado Livre:** `ParseNotification`, o mapa tópico → tópico neutro, `ListMissedNoticesAsync`, a capacidade `MissedNotifications` e os limites do aviso.
- **Webhooks:** provedor `mercadolivre` no registro, com o validador "vendedor conhecido", a chave composta de dedupe, o handler da base e o dono `marketplaces`.
- **Fila:** ligação tópico neutro → tipo de pedido; teto de pedidos pendentes originados de aviso.
- **Jobs:** recorrente de conferência dos avisos perdidos e o `TenantJob` dele; marca da última conferência por conta (em `connector_settings`).
- **Saúde:** eventos `WebhookGap` e o contador de avisos do dia.
- **Tabelas, contratos entre módulos e permissões:** nenhum novo.

## Telas e estados
- **Eventos recebidos** (Configurações → Integrações): avisos do Mercado Livre na lista existente.
- **Saúde da integração:** "Números do dia" com avisos recebidos e recuperados.

## Plano de testes
- **Unidade:** leitura do aviso por tópico; corpos inválidos; extração e validação do id; mapa de tópicos.
- **Integração (Testcontainers):** `MercadoLivreNoticeTests` com avisos montados e servidor HTTP falso: dedupe, junção, cada tópico, tópico sem executor, vendedor trocado (dois tenants), rajada, perdidos com e sem falha no meio, módulos desligados.
- **Segurança:** nenhum dado gravado a partir do corpo; resposta uniforme; varredura de dado real.
- **Carga (fora do PR):** tempo de resposta da recepção com o corpo do canal.
- **Vitest:** números do dia na Saúde.
- Sem teste de padrão repetido. **Sem E2E** (MKT-01z).

## Fora do escopo
- O que a reconsulta de pedido e de envio grava: **MKT-00j**, **MKT-01e** e **MKT-01g**. Anúncio: **MKT-00e** e **MKT-01c**.
- Reclamações e devoluções: **MKT-01i**.
- Perguntas e mensagens do comprador (não fazem parte do plano).
- A varredura de estoque e de pedidos por data: **MKT-00g** e marco M3.
- E2E e homologação: **MKT-01z**.

## Pontos em aberto
- **Aviso sem assinatura (modelo §10, ponto 2).** Premissa: validador "vendedor conhecido" e reconsulta sempre.
- **Prazo de resposta (modelo §10, ponto 17; ADR 0060, ponto 4).** Premissa: medir com o corpo deste canal; a caixa de entrada no catálogo só entra se a medição reprovar.
- **Cadastro do aplicativo (D-01).** Os tópicos são marcados no cadastro do aplicativo no canal; sem ele, tudo é testado com avisos montados.
- **Novo — aviso de pagamento.** O levantamento lista o tópico `payments`, e o plano não diz o que fazer com ele. Premissa: tratado como "reler o pedido" só se o aviso trouxer o pedido de forma inequívoca; senão, ignorado, e a mudança de pagamento chega pelo aviso do pedido e pela varredura.
- **Novo — tópico de reclamações sem fonte** (benchmark §6). Premissa: fora desta história; entra na MKT-01i com a documentação conferida.
- **Novo — teto de pedidos pendentes vindos de aviso.** Não está no modelo. Premissa: configuração por conta, com evento de saúde ao atingir, para aviso forjado não lotar a fila.
- **Novo — endereços de origem** (benchmark §6). Premissa: sem lista de IP; se o canal publicar as faixas, viram configuração do conector.
- **Novo — onde guardar a marca da última conferência.** O modelo não tem a coluna. Premissa: em `channel_accounts.connector_settings`, que já é o lugar do que é só daquele canal.

## Decisões da implementação
| # | Tema | Decisão |
|---|---|---|
| 1 | Tópicos | Decisão (pendente de confirmação do PO): `items` → anúncio (`listings.fetch`), `orders_v2` → pedido (`orders.fetch`), `shipments` → envio (`shipments.fetch`). Pedido e envio ainda não têm quem busque (M2 e M4): o aviso é registrado como "Sem reconsulta para este tópico nesta versão". `payments`, `questions`, reclamações e todo tópico desconhecido viram o tópico neutro `other`, registrados como "Tópico não usado". O corpo nunca vira dado. |
| 2 | Repetição | Decisão: a mesma chave da MKT-00c2 (linha pendente única por canal, vendedor, tópico e recurso) e a junção do pedido pendente da fila (MKT-00d1). O instante de envio é lido, mas não é guardado (sem migration). |
| 3 | Marca da última conferência | Decisão (pendente de confirmação do PO): em `sync_cursors` (tipos `MissedNotices` e `MissedNoticesRun`), que já guarda cursores por conta, e não em `channel_accounts.connector_settings`, que não existe. Sem migration. |
| 4 | Conferência dos perdidos | Decisão (pendente de confirmação do PO): recorrente a cada 10 minutos (por tenant, com `tenantId`) enfileira `notices.missed` por conta quando a última conferência passou de 30 minutos; o executor lê uma página por execução (10 itens, até 30 páginas, tópicos `orders_v2`, `items` com `site_id=MLB`, `shipments`). Cada aviso passa pela mesma conferência da rota (formato, vendedor da conta, nosso aplicativo, janela de 2 dias) e é registrado como aviso da conta com id `missed:` + impressão digital: a repetição e a nova tentativa depois de falha não registram duas vezes. A marca só anda no fim. |
| 5 | Saúde | Decisão: causa `webhook_gap` com gravidade informativa, fora da contagem do chip; some na próxima conferência que não recupera nada. Botão "Ver o que foi recuperado" abre a aba Avisos da conta. Bloco "Números do dia" na Saúde (rota `GET /marketplaces/health/notices`, só contagens). |
| 6 | Teto de pedidos vindos de aviso (CA 8) | Decisão: o teto e a varredura da MKT-00d1 (`NoticePendingCeiling` e `too_many_notices`), sem regra nova. |
| 7 | Endereços de origem | Pendente do PO: `Marketplaces__Notices__AllowedSources__mercadolivre__N` documentado em `docs/infra/host-integracoes.md`; nenhum endereço no código. Em produção a recepção só liga com a lista. |
| 8 | Reconsulta do anúncio (CA 7) | O conector ainda não lê o anúncio (MKT-01c): o pedido `listings.fetch` é criado, mas a execução falha como recusa e nada é gravado até a MKT-01c. |
| 9 | Conferência por conta desligada (revisão de segurança M1) | Decisão: **não reescrever agora**. A lista `/missed_feeds` é do **aplicativo inteiro**: lê-la uma vez por conta custa O(contas), e o teto de páginas fazia tópicos do fim (`items`, `shipments`) nunca serem lidos. (a) A conferência por conta fica **desligada por padrão** (`Marketplaces:Queue:MissedNoticesEnabled=false`, variável `Marketplaces__Queue__MissedNoticesEnabled`): desligada, o recorrente não enfileira `notices.missed`, o executor não chama o canal e a causa `webhook_gap` não aparece. (b) No teto de páginas a conferência fecha e a posição do canal fica na marca (`sync_cursors`, tipo `MissedNotices`); a próxima continua dali e só recomeça do início depois do último tópico. (c) **Desenho definitivo:** uma conferência por aplicativo, num job de plataforma com o token do dono do aplicativo, roteando cada aviso pelo índice de vendedores para a caixa de entrada — story de acompanhamento **MKT-01b2** no backlog (marco M1, depois da 01c), que só liga depois de a MKT-000b confirmar, com usuário de teste, quem pode ler `/missed_feeds`. |
| 10 | Recusa permanente da lista (M2) | Decisão: recusa 4xx do canal (autorização, escopo ou não encontrado) conta como **tentativa**: grava `sync_cursors` tipo `MissedNoticesAttempt` com o instante, conclui o pedido sem falha aberta na Saúde e o recorrente respeita o intervalo de 30 minutos contado da marca ou da tentativa, o que for mais recente. 401 segue para a renovação da conta. Em `MercadoLivreLimits`, a linha `MissedFeedsAccess` fica "a confirmar (MKT-000b)". |
| 11 | Impressão digital (B1) | Decisão: o id do aviso no canal (`_id` da lista, a confirmar) quando vem no formato de id; sem ele, o instante de envio; sem os dois, o dia (UTC) em que a conferência achou o aviso. Avisos diferentes do mesmo recurso não se juntam mais por 90 dias. |
| 12 | Resposta sem aviso legível (B2) | Decisão: lista com itens e nenhum legível é erro (o formato mudou), não "ok com zero": a conferência não fecha e o evento `webhook_gap` não é resolvido. |
| 13 | Cursor gravado inválido (B4) | Decisão: quando o conector recusa o cursor gravado (valor fora da forma), o executor apaga a conferência em andamento e a posição guardada na marca e devolve a falha; a nova tentativa recomeça do zero, sem travar a conta. |
| 14 | Lista de origens (B3) | Conferido, sem mudança: em produção, `Marketplaces:Notices:AllowedSources:{canal}` continua obrigatória para ligar a recepção (validação na subida, `NoticeOptionsValidator`). |

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), com o contexto conferido no código. | Claude |
| 06/12/2026 | 1.0 | Implementada: leitura dos avisos do Mercado Livre (quatro campos, formatos por tópico), avisos viram só pedido de reconsulta na fila, conferência dos avisos perdidos com cursor e marca, causa `webhook_gap` e "Números do dia" na Saúde, ajuda. Decisões acima, pendentes de confirmação do PO. | Claude |
| 07/12/2026 | 1.1 | Revisão de segurança: conferência por conta desligada por padrão e retomada da posição no teto de páginas (M1, decisão 9, com a MKT-01b2 no backlog); recusa permanente conta como tentativa (M2); impressão digital com o id do aviso ou o dia achado (B1); resposta sem aviso legível é erro (B2); cursor inválido recomeça do zero (B4); lista de origens conferida (B3). | Claude |
