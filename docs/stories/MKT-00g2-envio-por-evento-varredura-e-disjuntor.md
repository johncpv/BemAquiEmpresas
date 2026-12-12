# MKT-00g2 — Estoque publicado: envio por evento, varredura e disjuntor

| Campo | Valor |
|---|---|
| ID | MKT-00g2 |
| Título | Com "Enviar estoque" ligada, o estoque publicado é enviado ao canal quando o disponível muda e conferido por varredura, que importa os pedidos antes de comparar e nunca devolve ao canal uma unidade vendida lá; alta de estoque acima do limite, ou lote acima de N anúncios, fica retido até alguém com `marketplaces.approve` confirmar |
| Tamanho | M |
| Entrega | M3 — Estoque e preço |
| Status | Done (09/12/2026, correções da revisão de segurança na versão 1.1; premissas de duvidas.md e a decisão M4 como premissas para o PO) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, S-4, S-9, A-1, A-2, A-10 e §6 · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 2, 3 e 6), §5 e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.3, §2.6, §6 e §10 (pontos 3 e 16) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §6 e §15.2 · [telas](../integracoes/marketplaces/04-telas.md) §5, §6 e §14 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §6 e §7 · [duvidas](../integracoes/marketplaces/duvidas.md) D-15, D-16 |
| Dependências | MKT-000, MKT-00g1 (cálculo, chaves e prévia), MKT-00f (evento), MKT-00d1 (fila de chamadas), MKT-00d2 (saúde), MKT-00j1 (importação de pedidos, que a varredura dispara antes de comparar) |
| Bloqueia | MKT-00h, MKT-01d |
| Repositórios | ERP |
| Ordem | 3 do M3 |

> **Texto de tela.** Chips do estoque: **"Em dia"**, **"Aguardando envio"**, **"Retido: aguarda aprovação"**, **"Erro: motivo curto"** e **"Fora do envio de estoque"**. A correção da varredura aparece como "Corrigido pela conferência em {data}: o canal tinha 12, foi para 8". Situações da conta: "Pausada", "Acesso vencido", "Canal não liberado" (revisão §6).

## User story
Como **dono de uma loja que vende no balcão e em marketplace**, quero **que o canal acompanhe o meu estoque sozinho, e que nenhuma subida estranha de estoque chegue lá sem alguém olhar**, para **não vender o que não tenho e não ter um erro de cadastro publicando centenas de unidades que não existem**.

## Contexto (conferido no código em 03/12/2026)
- O aviso de mudança é o `StockAvailabilityChanged(ItemId, LocationId)` da MKT-00f, publicado só para o item que tem interessado (`IStockAvailabilityInterest.WantsAsync(itemIds)`); hoje não existe: `ItemAverageCostChanged` é o único evento de posição do motor (`Inventory.Contracts/Stock.cs:154-158`).
- As filas do Hangfire são uma lista fixa (`BuildingBlocks/Jobs/GlobalRecurringJob.cs:48-57`: `default`, `outbox`, `email`, `fiscal`, `maintenance`); a fila `channels` é criada na MKT-00d1, serializada por (conta, tipo, chave) (A-1), com lote e tempo máximos por execução e rodízio entre contas (S-9).
- O vínculo guarda o **produto** (`listing_links.product_id`); o evento traz o **item de estoque**. Não há, no modelo, índice de item para vínculo, nem para os componentes de um kit vinculado.
- O alvo, as chaves da conta e a prévia são da MKT-00g1. A importação de pedido (`FetchOrder`, `ListOrdersAsync`) é da MKT-00j1, já em produção quando esta história entra (M2 antes do M3).
- O módulo declara `marketplaces.approve` (S-4); até aqui ela não tinha uso.

## Glossário
- **Alvo** e **Publicado:** como na MKT-00g1.
- **Varredura de conferência:** rotina periódica que importa os pedidos, recalcula os alvos e compara o publicado com o que o canal mostra.
- **Disjuntor de publicação:** a regra que **retém** um envio fora do comum até uma pessoa aprovar.
- **Retido:** envio calculado e não feito, à espera de `marketplaces.approve`.
- **Causa:** o que originou um conjunto de envios (um movimento, uma varredura, uma mudança de parâmetro, uma planilha de vínculos).

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "envio de estoque": sem `marketplaces` liberado, o interessado do evento devolve lista vazia, nenhum `StockAvailabilityChanged` é publicado, o job recorrente não enfileira para o tenant e as respostas de venda, pedido e estoque são as de hoje (teste: caso novo na varredura da MKT-00a, sem retrato próprio).
2. **Dado** "Enviar estoque" desligada, ou a conta "Pausada", com "Acesso vencido" ou com "Canal não liberado", **quando** o disponível muda, **então** o alvo é recalculado e fica `Pending` em `published_states`, e **nenhuma chamada sai** (teste: integração com o conector de teste contando chamadas, um caso por situação).

### Interesse e envio por evento (A-2)
3. **Dado** o contrato `IStockAvailabilityInterest`, **quando** o Estoque pergunta, **então** o módulo devolve **só os itens** que estão em `link_stock_items` de vínculo confirmado, com `publish_stock`, em conta "Conectada" com "Enviar estoque" ligada; vínculo confirmado ou desfeito, chave ligada ou desligada e conta que muda de situação pedem a invalidação do cache de interesse (teste: integração: item vinculado publica, item sem vínculo não; invalidação ao vincular).
4. **Dado** o `StockAvailabilityChanged` de um item num local, **quando** o consumidor roda, **então** ele acha os vínculos daquele item (direto ou como componente de kit) nas contas daquele local e enfileira `PublishStock` com `coalesce_key = stock:<link_id>`; **não calcula nem chama o canal** no consumidor; o `StockAvailabilityBulkChanged` de um local enfileira **uma** varredura de estoque por conta daquele local, e não um pedido por vínculo (teste: integração dos dois eventos).
5. **Dado** dez eventos seguidos do mesmo item, **quando** a fila executa, **então** sai **uma** chamada por vínculo, com o valor do momento da execução; e dois `PublishStock` do mesmo vínculo nunca rodam ao mesmo tempo (fila serializada por conta, tipo e chave, A-1) (teste: coalescência e concorrência com o conector de teste).
6. **Dado** a execução, **quando** o alvo é igual ao publicado, **então** grava `InSync` e **não chama o canal**; diferente, e dentro dos limites do disjuntor, chama `SetStockAsync` com o **valor absoluto** e, aceito, grava `stock_published` e a hora (teste: repetir a execução não gera segunda chamada).
7. **Dado** a prioridade da fila, **quando** há pedido para importar e estoque para enviar, **então** o pedido sai antes do estoque, e o estoque antes do preço e da varredura (teste: ordem de retirada).
8. **Dado** um movimento de estoque gravado de item vinculado, com a fila livre e o canal respondendo, **quando** o caminho inteiro roda, **então** a chamada `SetStockAsync` sai em até `Marketplaces:StockPublishTargetSeconds` do movimento (padrão proposto 60 s, no percentil 95); o tempo do movimento à chamada é medido por conta e aparece na Saúde ("Estoque chega ao canal em cerca de 20 s"); acima do alvo por uma janela, a Saúde mostra "Envio de estoque atrasado" (teste: integração com relógio de teste, do movimento à chamada; `LoadTest` com 500 movimentos).

### Varredura de conferência
9. **Dado** o job recorrente global, **quando** dispara, **então** enfileira um job **por tenant com `marketplaces` liberado** (com `tenantId`), que confere de novo os módulos, as chaves e a situação de cada conta, trabalha em janelas com lote e tempo máximos por execução e rodízio entre contas (S-9), na menor prioridade, e guarda o cursor em tabela própria, fora da linha auditada da conta (A-10) (teste: `GlobalRecurringJob.ShouldEnqueueAsync`; tenant suspenso ou sem módulo não roda; retomada pelo cursor depois de falha; conta grande não impede a vez da pequena).
10. **Dado** a varredura de uma conta, **quando** começa, **então** ela **importa os pedidos antes de comparar**: lista os pedidos do canal desde o cursor de pedidos, enfileira os `FetchOrder` que faltam e só segue para o estoque depois de eles terminarem; não é condição "se houver pendente", é a ordem fixa da varredura (teste: integração conferindo a ordem das chamadas ao conector).
11. **Dado** o anúncio no canal com 7, o publicado 8 e um pedido de 1 unidade ainda não importado, **quando** a varredura roda, **então** o resultado é 7: o ERP **nunca devolve ao canal a unidade de uma venda feita lá** (teste: integração com esse caso exato).
12. **Dado** que a importação dos pedidos da conta falha, está atrasada ou tem pedido em fila morta, **quando** a varredura compara, **então** as correções **para cima** daquela conta esperam (ficam "Aguardando envio" com o motivo "Aguardando importar os pedidos") e as correções **para baixo** seguem, porque baixar é a direção segura (teste: integração com falha injetada na importação).
13. **Dado** o anúncio no canal com quantidade diferente do publicado (alguém mexeu lá, ou uma chamada se perdeu) e os pedidos em dia, **quando** a varredura compara, **então** reenvia o alvo e registra `StockDivergenceFixed` com o valor que o canal tinha e o enviado, somando em `occurrences` para o mesmo anúncio (teste: integração).
14. **Dado** a conta que volta a "Conectada" (retomar, reautorizar, canal religado) ou "Enviar estoque" que é ligada, **quando** isso acontece, **então** a varredura completa roda **antes** de qualquer envio por evento (teste: integração).

### Disjuntor de publicação (S-4)
15. **Dado** um alvo que **sobe** em relação ao publicado mais do que o limite da conta (em unidades e em proporção; padrões propostos: mais de 50 unidades ou mais que o dobro), **quando** a execução roda, **então** o envio fica **retido** (`stock_status = Held`, com o publicado, o alvo e a causa), nenhuma chamada sai para aquele anúncio e nasce o alerta "N envios de estoque retidos: confira antes de publicar" para quem tem `marketplaces.approve`; alvo que **cai** nunca é retido (teste: integração com alta acima e abaixo do limite e com queda grande).
16. **Dado** uma mesma causa (varredura, mudança de parâmetro, planilha de vínculos da MKT-00e2, `StockAvailabilityBulkChanged`) que mudaria o estoque de **mais de N anúncios** da conta (parâmetro, padrão proposto 50), **quando** a execução roda, **então** o **lote inteiro** fica retido, com a mesma prévia agrupada da MKT-00g1; a confirmação da prévia daquela história conta como aprovação só quando quem confirmou tem `marketplaces.approve` (teste: integração com lote acima e abaixo do limite).
17. **Dado** envios retidos, **quando** alguém com `marketplaces.approve` abre "Retidos", **então** vê, por anúncio, "No canal", "Seria publicado", a diferença e a causa, e pode "Aprovar" (um, vários ou todos) ou "Descartar" (o anúncio fica com o publicado e o vínculo sai do envio de estoque até alguém religar); aprovar **recalcula o alvo na hora** e envia o valor do momento; aprovação e descarte são auditados com quem, quando e os números; sem a ação, a API responde 403 `forbidden` (teste: integração; saldo que muda entre a retenção e a aprovação).

### Falha e limite
18. **Dado** falha na chamada, **quando** acontece, **então** vale a nova tentativa da fila (MKT-00d1) e, esgotada, `stock_status = Failed`, alerta com "Reenviar estoque" (`marketplaces.edit`) e o evento de saúde; anúncio recusado pelo canal por estar pausado, encerrado ou em revisão vira `Skipped` com o motivo e não repete até o anúncio mudar (teste: conector de teste devolvendo `Transient`, `Rejected` e `NotFound`).

### Segurança
19. **[Segurança]** **Dado** as rotas de "Reenviar estoque", "Retidos", "Aprovar", "Descartar" e os limites do disjuntor, **quando** recebem o id de conta, vínculo ou anúncio de **outra empresa** ou de **outra conta** que não a da rota, **então** respondem 404 igual ao de id inexistente; mudar os limites do disjuntor exige `marketplaces.approve`, é auditado, e o limite não pode ser desligado (tem teto de configuração), só ajustado (teste: integração de IDOR entre contas e entre empresas; tentativa de limite acima do teto).
20. **[Segurança]** **Dado** o que o canal devolve (quantidade do anúncio, mensagem de recusa), **quando** é lido, **então** é tratado como não confiável: número fora de faixa, negativo ou não numérico é descartado com registro e o anúncio não é corrigido naquela rodada; a mensagem guardada é a `safeMessage` do conector, com tamanho limitado e sem HTML; `sync_requests.payload` e `health_events.data` levam só ids e números, **sem dado do comprador**; nada desta história cria efeito fiscal, financeiro ou de estoque no ERP (teste: respostas montadas malformadas; varredura dos campos gravados).

### Telas, ajuda e acessibilidade
21. **Dado** o detalhe do anúncio, a lista de anúncios e a visão geral do módulo, **quando** abro, **então** vejo o chip da situação com texto e ícone, a última correção da varredura, o histórico de envios do anúncio e, na visão geral, o cartão "Retidos (N)" com "Conferir" (só para quem tem `marketplaces.approve`; os demais veem "Aguarda aprovação de quem administra"); estados de carregando (esqueleto), vazio ("Nenhum envio retido. O estoque do canal está em dia.") e erro ("Não foi possível carregar os envios", com "Tentar de novo"); a 400 px as linhas viram cartões com "Aprovar" como botão de 44 px; `Ajuda/canais-estoque-preco.md` e `Ajuda/canais-saude.md` atualizadas no mesmo commit, com `<Dica>` em "Retido" e em "Corrigido pela conferência"; aprovado um lote, o próximo passo oferecido é "Ver o estoque publicado" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Calcula na execução, envia valor absoluto.** Repetir não soma; evento fora de ordem não importa.
- **Só chama quando o alvo difere do publicado.**
- **Pedidos antes de estoque, sempre.** A varredura importa os pedidos antes de comparar (CA 10 a 12). É a regra que impede a correção de desfazer uma venda, e é por isso que "Enviar estoque" exige "Importar pedidos" (MKT-00g1).
- **Subir é a direção perigosa.** O disjuntor retém alta acima do limite e lote acima de N; queda nunca é retida.
- **Aprovar não é efeito fiscal, financeiro nem de estoque do ERP**, mas muda o que o canal vende: por isso a ação própria (`marketplaces.approve`) e a auditoria.
- **Nada sai** com a chave desligada, conta "Pausada", "Acesso vencido" ou "Canal não liberado": o alvo fica `Pending`.
- **Jobs sempre com `tenantId`**, na fila `channels`; o recorrente global só enfileira para tenant com o módulo liberado.
- **A correção de divergência dentro dos limites não pede confirmação**, mas fica sempre visível no histórico do anúncio e na Saúde.
- **Índice de item para vínculo.** Para achar os vínculos pelo item do evento e responder ao interesse por item, o módulo mantém `link_stock_items` (o item do produto ou os componentes do kit), recomposta ao confirmar o vínculo e ao consumir `ProductChanged`.
- **Migration só aditiva**, no schema `marketplaces`.

## O que muda
- **Tabelas (schema `marketplaces`):** `link_stock_items` (link_id, item_id), de apoio; `account_sweep_cursors` (conta, tipo, cursor, quando), fora da linha auditada (A-10); em `published_states`: valor `Held` em `stock_status` (texto conferido no domínio, sem `CHECK` fechado), `stock_held_cause` e `stock_held_at`; em `channel_accounts`: `stock_rise_limit_units`, `stock_rise_limit_factor` e `publish_batch_limit` (com padrão).
- **Contratos:** `IStockAvailabilityInterest` implementado aqui; consumidos: `IStockBalances`, `IKits`, `KitStock`, `ISellableProducts`.
- **Eventos consumidos:** `StockAvailabilityChanged`, `StockAvailabilityBulkChanged`, `ProductChanged`. **Publicados:** nenhum novo (saúde em `health_events`: `StockDivergenceFixed`, `StockPublishHeld`, `StockPublishLate`, `CallFailed`).
- **Jobs:** varredura de conferência (recorrente global que enfileira por tenant), fila `channels`.
- **Endpoints (`/api/v1/marketplaces`):** "Reenviar estoque", lista de retidos, aprovar, descartar, limites do disjuntor, histórico de envios do anúncio.
- **Permissões (existentes do módulo):** `marketplaces.view` (ver), `marketplaces.edit` (reenviar), `marketplaces.approve` (aprovar, descartar e ajustar os limites).
- **Front:** chips, histórico, "Retidos", limites na aba Parâmetros; OpenAPI e cliente gerado.

## Telas e estados
- **Anúncios e vínculos** (`/app/canais/anuncios`) e **detalhe do anúncio** (`/app/canais/anuncios/$id`): chip de situação, "Corrigido pela conferência em {data}: o canal tinha 12, foi para 8", histórico de envios, "Reenviar estoque".
- **Retidos** (`/app/canais/retidos`): lista por conta e causa, com "Aprovar", "Aprovar todos (N)" e "Descartar".
- **Conta do canal → Parâmetros** (`/app/canais/contas/$id`): limites do disjuntor, com a dica "Acima disto, o envio espera alguém conferir".
- **Visão geral** (`/app/canais`): cartão "Retidos (N)" e o tempo do envio de estoque.

## Plano de testes
- **Unidade:** decisão do disjuntor (alta, queda, lote); ordem da varredura; direção da correção com pedidos atrasados.
- **Integração (Testcontainers, conector de teste), `StockPublishTests`, `StockSweepTests` e `PublishBreakerTests`:** interesse por item e invalidação; evento → fila → envio; coalescência e serialização; alvo igual ao publicado; chave desligada e cada situação da conta; varredura (pedidos antes, caso 7/8/1, importação com falha, divergência, retomar, cursor, rodízio); disjuntor (alta, lote, aprovar com saldo novo, descartar, sem a ação); falhas do conector; IDOR; respostas malformadas; dois tenants (a varredura de um não toca o outro).
- **Carga (`LoadTest`):** 500 movimentos e o tempo do movimento à chamada.
- **Regressão:** caso "envio de estoque" na varredura única da MKT-00a.
- **Arquitetura:** nada de nome de canal fora da pasta do conector; `Marketplaces` só fala com Estoque e Catálogo por `*.Contracts`.
- **Vitest:** chips, histórico, "Retidos" nos dois perfis, estados e 400 px.

## Fora do escopo
- O cálculo, as chaves e a prévia (**MKT-00g1**). O evento do Estoque (**MKT-00f**). A fila e a saúde (**MKT-00d1**, **MKT-00d2**).
- Preço publicado e o disjuntor de preço (**MKT-00h**). O conector do Mercado Livre (**MKT-01d**).
- Importar o pedido (**MKT-00j1**); a varredura só dispara e espera.
- Pausar o anúncio no canal quando o estoque zera (o canal decide).
- Estoque do centro do canal (Full): só lido (D-15).
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (revisão §2.1 e U-1): varredura corrigindo para cima.** Pedidos vêm antes de estoque na ordem das entregas e na ordem da varredura; "Enviar estoque" só liga com "Importar pedidos" ligada.
- **Fechado (A-2): interesse por item** e critério de latência do movimento à chamada.
- **Fechado (A-10): cursor da varredura** em tabela própria, fora da linha auditada.
- **Fechado (A-1 e S-9): dois orçamentos de chamadas** e fila `channels`: são da MKT-00d1; a varredura respeita o lote, o tempo e o rodízio.
- **Limites do disjuntor.** A revisão (S-4) decide a regra e não os números. Premissa: alta acima de 50 unidades ou acima do dobro; lote acima de 50 anúncios; os três por conta, com teto de configuração. A confirmar com o PO.
- **Alvo de latência.** Premissa: 60 s do movimento à chamada (percentil 95), de configuração, a calibrar na MKT-01z.
- **"Descartar" um retido.** Premissa: tira o vínculo do envio de estoque até alguém religar. Alternativa: só adiar e reter de novo na próxima mudança.
- **Índice de item para vínculo** (`link_stock_items`) não está no modelo. Premissa: tabela de apoio do módulo.
- **Estoque no centro do canal (D-15).** Premissa: nunca recebe estoque.
- **Premissa para o PO (revisão de segurança da MKT-00g2, M4, decisão conservadora).** Na conferência acima do lote, além das altas e das idas a zero, ficam retidas as **quedas grandes** (o grupo "caem mais da metade" da prévia da MKT-00g1, `DropPercent`, padrão 50%). As quedas pequenas seguem. Substitui o desvio "quedas parciais seguem com o lote retido" da versão 1.0. Queda nascida de movimento de estoque (evento) nunca é retida, nem a zero (A2).
- **Vindo da revisão de segurança da MKT-00g1 (09/12/2026).** O envio **recalcula o alvo na hora** pelo `IStockBalances`/`IKits`; nunca confia no `stock_target` gravado em `published_states` (ele é só o retrato do último cálculo). O limite de lote da MKT-00g1 (`Marketplaces:PublishedStock:BatchLimit`) conta os vínculos que passam a receber estoque numa janela de 24 h por conta (`published_states.sending_since`); ao trazer o disjuntor, use a mesma janela. "Não lido" fica fora do envio até haver leitura válida.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M2), como parte da MKT-00g, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): MKT-00g dividida em 00g1 e 00g2 (esta); entrega passa a M3; disjuntor de publicação com retenção até `marketplaces.approve` (S-4); interesse por item e critério de latência (A-2); a varredura importa os pedidos antes de comparar e nunca devolve unidade vendida no canal; cursor em tabela própria (A-10), fila serializada (A-1) e rodízio (S-9); vocabulário da revisão §6; retrato trocado por um caso na varredura única da MKT-00a (A-13). | Claude |
| 09/12/2026 | 0.3 | Requisitos vindos da revisão de segurança da MKT-00g1: o envio recalcula o alvo na hora (não confia no alvo gravado), o lote conta numa janela de 24 h por conta e o "Não lido" fica fora do envio. | Claude |
| 09/12/2026 | 1.1 | Correções da revisão de segurança. **A1:** a prévia confirmada por quem tem `marketplaces.approve` aprova só os vínculos que ela mostrou mudando, só ao ligar, ao aprovar a ligação e no "Aplicar e reenviar"; nunca retido, erro ou recusa do canal; cada aprovado tem a linha "Aprovado" no histórico e o evento de auditoria `PreviewApproved`; desligar e religar vínculo não aprovam nada. **A2:** queda por evento nunca é retida, nem a zero; a rajada conta só as altas. **M1:** a aprovação grava o alvo aprovado (`stock_approved_target`); acima dele, retém de novo; falha, recusa e reenvio limpam a aprovação; o aprovado continua esperando os pedidos. **M2:** retido cujo alvo caiu abaixo do publicado solta e envia a queda (envio e conferência). **M3:** execução sem chamada devolve o custo ao orçamento da conta (`SyncExecution.CallsUnused`, `ChannelBudget.RefundAsync`); a espera pelos pedidos não se reenfileira a cada minuto: retomam a conferência e o `ChannelOrderImported` (`StockOrdersImportedConsumer`). **M4:** ver Pontos em aberto (premissa para o PO). **B1:** o teste "nada chama o canal" da MKT-00g1 só tolera o `stock.sweep` com a chave ligada. **B2:** o `ProductChanged` só recompõe e pede conferência quando o item, a composição do kit ou a situação do produto mudam. **B3:** `published_states` com token de concorrência (`xmin`); o recálculo em segundo plano relê e refaz no conflito (até três vezes), a fila tenta de novo o envio e a API responde 409. **B4:** o cursor da releitura só anda até o último vínculo que entrou na fila; fila cheia vira evento de saúde `stock_sweep_queue_full`. **B5:** a fase da conferência vale 30 min (`SweepPhaseValidMinutes`); vencida, recomeça pelos pedidos. **B6:** "Aprovar todos" leva `heldUntil` (o `latestHeldAt` da lista); retenção nova depois dela responde 409 `held_changed`. Migration aditiva `PublishedStockApprovalMkt00g2`. | Claude |
| 09/12/2026 | 1.0 | Implementada. Fila: `stock.publish` (um por vínculo, junta os avisos, calcula na execução e envia o valor absoluto; com releitura do canal quando vem da conferência) e `stock.sweep` (pedidos antes, depois compara e enfileira; janela de releitura em rodízio). Interesse pelo índice `link_stock_items` (item do produto ou componentes do kit). Disjuntor: alta acima de unidades ou proporção (a proporção só para altas de 10 ou mais), conferência acima do lote (retém altas e idas a zero; quedas parciais seguem, trocado na 1.1 pela decisão M4) e rajada de movimentos acima do lote em 10 min; retido só sai por aprovação ou quando o alvo volta ao publicado. Alta espera a importação de pedidos em falta (também no evento). Marca de conferência completa ao ligar a chave e ao voltar a "Conectada". Tela Retidos, cartão na visão geral, histórico, correção e "Reenviar estoque" no anúncio, limites na aba Parâmetros. Desvios: cursor em `sync_cursors` (kinds `stock.gate`, `stock.sweep`, `stock.verify`) em vez de `account_sweep_cursors`; histórico e tempo em `stock_send_logs` (90 dias); recusa do canal grava `RejectedByChannel` com o motivo (não `Skipped`), para o chip "Erro" e o "Reenviar estoque"; o alvo de tempo lê `Marketplaces:StockPublishTargetSeconds` e `Marketplaces:PublishedStock:TargetSeconds`; o `LoadTest` de 500 movimentos fica para a MKT-01z (calibração). | Claude |
