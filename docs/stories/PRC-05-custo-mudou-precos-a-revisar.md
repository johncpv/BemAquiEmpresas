# PRC-05 — Custo mudou: recálculo e "Preços a revisar"

| Campo | Valor |
|---|---|
| ID | PRC-05 |
| Título | Quando o custo muda (entrada de nota, custo médio, custo-hora do cargo, ficha salva, estrutura padrão liberada), um job por tenant recalcula o custo de referência, o sugerido e o mínimo (`pricing.item_prices`) dos itens afetados e abre "Preços a revisar"; aplicar o sugerido na tabela, um ou em lote, sempre com confirmação |
| Tamanho | M |
| Status | Done (30/11/2026) |
| Requisitos | [Proposta](../produto/produto-custo-preco.md) §4.4, §8, §9, §10, §11 e §14 · ADR 0055 (motor e política) · ADR 0006 (só por contratos) · ADR 0003 (ações) |
| Dependências | PRC-02 (ficha, `item_prices`, `IItemPricing`), CAT-03a (tabelas, `PriceListPrices`, `PriceService.ApplyManyAsync`, `PriceListRepriced`), CAT-08 ("Aplicar sugerido" de um produto), ENG-03 (`StandardBomReleased`, `IStandardBoms`), CAD-04a (`HourlyCostChanged`), EST-01a (motor de estoque e custo médio) |
| Bloqueia | MKT-00 (anúncio pelo preço revisado) |

## User story
Como **dono ou responsável pelo preço**, quero **saber quando o custo de um item mudou a ponto de o preço da tabela ficar abaixo da meta ou do mínimo, ou de o sugerido mudar além do limite, e aplicar o novo preço em lote com uma confirmação**, para **não vender no prejuízo sem perceber e nunca ter um preço mudado sozinho.**

## Contexto (conferido no código em 30/11/2026)
- O `item_prices` só é gravado quando a ficha daquele item é salva (PRC-02, decisão 6): as fichas que usam o item como componente e as mudanças de custo médio, custo-hora e estrutura padrão ficam com o resultado antigo.
- O motor de estoque (`StockLedger`) muda o custo médio do item em `PostLockedAsync` e `ReverseAsync`, sem evento.
- A ENG-03 publica `StandardBomReleased` sem consumidor; o HR publica `HourlyCostChanged(PositionId)` (consumido só pelo Commercial).
- A CAT-08 já tem "Aplicar sugerido" de um produto, com o preço esperado (409 `suggested_price_changed`); o `PriceService.ApplyManyAsync` grava vários produtos numa versão só e, em massa, publica um `PriceListRepriced`.
- A política já tem o limite do aviso (`cost_alert_pct`, padrão 5%).

## Critérios de aceite
1. **[Regressão `factory`] Sem política, nada muda.** **Dado** um tenant sem política de preço (a Konebras), **quando** entra nota, muda o custo médio, o custo-hora ou se libera uma estrutura padrão, **então** nada é gravado em `pricing.*` (fila, `item_prices`, revisões), nenhum job é agendado e nenhuma notificação sai; a rota "Preços a revisar" responde 409 `pricing_not_configured` e o menu continua sem a Precificação.
2. **Evento do custo médio.** **Dado** um movimento de estoque (entrada, saída com custo, estorno) que muda o custo médio do item, **então** o motor publica `ItemAverageCostChanged(ItemId)` no outbox, na mesma transação; movimento que não muda o custo médio não publica.
3. **Gatilhos.** Com a política configurada, entram na fila de recálculo: o item do `ItemAverageCostChanged`; os itens cujas fichas usam o cargo do `HourlyCostChanged`; o item do `StandardBomReleased`; o item da ficha salva. A fila (`pricing.price_recalc_queue`) guarda só o id do item, uma linha por item (repetir não duplica).
4. **Job agrupado, por tenant, idempotente.** O recálculo roda num job Hangfire com o `tenantId`, agendado 2 minutos depois do primeiro gatilho (os gatilhos desse intervalo vão no mesmo job: `pricing.price_recalc_schedule`); o job tira os itens da fila em lotes de 200 (`FOR UPDATE SKIP LOCKED`), recalcula e apaga na mesma transação; rodar duas vezes dá o mesmo resultado; dois jobs juntos não processam o mesmo item.
5. **Fichas que usam o item.** O recálculo inclui as fichas que usam o item como componente (linha de material ou estrutura padrão liberada da ficha com "Usar a estrutura padrão"), subindo até o limite de níveis da ficha (5).
6. **Resultado gravado.** Para cada item afetado, o custo de referência, o sugerido, o mínimo e a margem saem da mesma conta da aba "Custo e preço" (`IItemPricing`) e vão para `item_prices` (revisão da ficha, ou 0 sem ficha); item sem custo de referência e sem resultado anterior não ganha linha; resultado igual não regrava.
7. **Abre "Preço a revisar".** **Dado** o recálculo de um item, **então** abre (ou atualiza) uma revisão quando: o preço da tabela padrão está **abaixo do mínimo**; está **abaixo do sugerido** (margem abaixo da meta); ou o sugerido mudou **mais que o limite** da política em relação ao anterior. Uma revisão aberta por item; o motivo é o mais grave. Revisão aberta cujo motivo sumiu (o preço foi corrigido à mão, o custo voltou) fecha sozinha como "Resolvida".
8. **"Manter preço" vale até o custo mudar de novo.** Depois de "Manter preço" ou "Aplicar", o item só volta para a lista se o sugerido mudar mais que o limite em relação ao da decisão, ou se o preço ficar abaixo do mínimo sem estar antes.
9. **A tabela nunca muda sozinha.** O job só grava `item_prices` e revisões; nenhum preço de tabela, orçamento, contrato, pedido, venda ou assinatura muda por causa do custo.
10. **Lista "Preços a revisar".** **Dado** `pricing.view`, **quando** abro Precificação → Preços a revisar, **então** vejo as revisões abertas (paginadas, até 200 por página), com o item, o motivo, o preço atual na tabela (lido na hora), o sugerido anterior e o novo, o mínimo, a margem com o preço atual e a margem com o sugerido; filtros por motivo; estados de carregando, vazio ("Nenhum preço a revisar") e erro.
11. **Aplicar sugerido, um ou em lote, com confirmação.** **Dado** `catalog.edit_price` (e `pricing.view`), **quando** marco revisões e clico "Aplicar sugerido", **então** vejo a prévia (quantos itens, preço atual → sugerido e a margem antes → depois) e confirmo com "Aplicar"; o servidor grava todos numa versão só da tabela (com histórico por produto e `PriceListRepriced` quando houver mais de um), marca as revisões "Aplicada" com quem e quando, tudo numa transação; no máximo 500 por chamada (422).
12. **Concorrência.** **Dado** que o sugerido ou o preço da tabela mudou depois que eu abri a lista, ou a revisão já foi decidida por outra pessoa, **então** nada é gravado e a resposta é 409 (`price_review_changed`), com a lista de revisões que mudaram; a tela recarrega e pede para conferir.
13. **Manter preço.** **Dado** `catalog.edit_price`, **quando** escolho "Manter preço" (um ou em lote, até 500), **então** as revisões ficam "Mantida" com quem e quando, sem mexer na tabela.
14. **Item sem produto no Catálogo.** A revisão mostra "Sem preço de tabela" e só oferece "Manter preço"; aplicar responde 422 `no_list_price`.
15. **Sino.** Quando o job abre revisões novas, quem tem `catalog.edit_price` e `pricing.view` recebe uma notificação por dia ("N preços a revisar"), que leva à lista.
16. **Auditoria.** A decisão (aplicar, manter) é auditada (`IAuditable` na revisão, antes/depois); a mudança do preço já fica no histórico da tabela (CAT-01 CA 8).

## Permissões, eventos e tabelas
- Sem ação nova (ADR 0003): ver com `pricing.view`; aplicar e manter com `catalog.edit_price` (a decisão de preço é do Catálogo, proposta §9), conferida no serviço (a rota fica no grupo do módulo `pricing`).
- Evento novo: `Inventory.Contracts.ItemAverageCostChanged(ItemId)`. Consumidores na Precificação: `ItemAverageCostChanged`, `HourlyCostChanged`, `StandardBomReleased`.
- Contrato novo no Catálogo: `IItemListPrices` (preço da tabela padrão por item, só leitura e sem criar a "Balcão"; aplicar em lote com o preço atual esperado, sob a trava da tabela).
- Tabelas novas no schema `pricing` (migration aditiva `PriceReviewsPrc05`): `price_recalc_queue`, `price_recalc_schedule`, `price_reviews`.

## Telas e estados
- Aba "Preços a revisar" na Precificação (`/app/precificacao/revisar`): tabela com seleção (cartões a 400 px), filtro por motivo, barra de ação "Aplicar sugerido (N)" e "Manter preço (N)", diálogo de confirmação com a prévia e o verbo ("Aplicar" → "Aplicados"). Próximo passo depois de aplicar: "Ver a tabela de preço"; lista vazia: "Ajustar a política" e "Abrir uma ficha".
- `<Dica>` em "Motivo", "Margem com o preço atual" e "Sugerido".
- Ajuda `Ajuda/precificacao-revisar.md`.

## Plano de testes
- Unidade (`PriceReviewRulesTests`): motivos (abaixo do mínimo, abaixo do sugerido, sugerido mudou acima/abaixo do limite), mais grave vence, "Manter" vale até o limite, margem.
- Integração (`PricingPriceReviewTests`, perfil Comércio): regressão sem política (evento de custo médio não grava nada e a rota dá 409); entrada de estoque → evento → fila → job → `item_prices` e revisão; componente recalculado; idempotência (job duas vezes); aplicar em lote (preço na tabela, revisões aplicadas); 409 com preço mudado; manter; sem `catalog.edit_price` 403; limite de 500 (422).
- Vitest: `price-reviews.test.ts` (prévia do lote e textos).
- E2E: não (por feature, CLAUDE.md).

## Tarefas
1. Inventory: `ItemAverageCostChanged` no contrato e no `StockLedger`.
2. Pricing Domain/Infrastructure: `PriceReview`, `PriceRecalcRequest`, `PriceRecalcSchedule`, configurações, auditoria, migration.
3. Pricing Application: `PriceReviewRules` (puro), `PriceRecalcQueue` (fila e agendamento), `PriceRecalcConsumers`, `PriceRecalcJob`/`PriceRecalcProcessor`, `PriceReviewService` (lista, aplicar, manter), notificação.
4. Catalog: `IItemListPrices` (`ItemListPricesContract`).
5. Host: registrar os consumidores.
6. Endpoints `/pricing/price-reviews` (+ `apply`, `keep`), OpenAPI e cliente.
7. Front: aba, tela, confirmação, ajuda, Vitest.
8. Docs 03 e 04.

## Dev Notes
- Fila em vez de job por evento: uma entrada de nota com 300 itens gera 300 eventos, mas um job só (o `price_recalc_schedule` guarda até quando já há um agendado; quem chega depois que ele passou agenda outro).
- O job usa o `IItemPricing.ResultForItemAsync` (a mesma conta da aba e do Catálogo), item a item, sem fórmula nova.
- A expansão para cima lê só `pricing.cost_sheet_lines` e `pricing.cost_sheets`; a estrutura padrão vem do `IStandardBoms` só para as fichas com "Usar a estrutura padrão".
- O preço comparado é o da **tabela padrão** (o mesmo que o Catálogo mostra por padrão na CAT-08), lido pelo `IItemListPrices`.
- Aplicar confere o preço esperado sob a trava da tabela (`SELECT … FOR UPDATE`, a mesma do `PriceService`) e a revisão pelo `xmin`.

## Fora do escopo
- Faixa "O custo de N itens mudou" no orçamento em rascunho com "Atualizar custos" (backlog PRC-05, item 3): fica para uma story própria (PRC-05b), porque mexe no editor do orçamento e no diálogo da COM-01a CA 13; fora do escopo pedido nesta rodada.
- Revisão nas outras tabelas (canal, cliente, derivadas pelo custo): só a padrão nesta story; a derivada de outra tabela já acompanha sozinha e a derivada pelo custo tem "Gerar pelo custo" (CAT-03a).
- Recálculo quando a política ou a exceção por categoria muda (é decisão de quem mudou; a aba e o Catálogo mostram o valor vivo; o `item_prices` acompanha no próximo gatilho do item).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 30/11/2026 | 0.1 | Rascunho a partir do backlog e da proposta §8. | Claude |
| 30/11/2026 | 0.2 | **Revisão antes de codar.** (a) **Arquitetura** — o gatilho do Estoque é evento de contrato (`ItemAverageCostChanged`, só o id, outbox na transação do movimento); a Precificação consome eventos do Estoque, do HR e da Engenharia e lê o custo só pelos contratos (`IItemPricing`, `IStandardBoms`); o preço da tabela e a gravação no Catálogo passam pelo contrato novo `IItemListPrices` (o Catálogo continua o único a escrever `catalog_products.*`, pelo `PriceService`, com versão, histórico e evento); nenhuma SQL fora do schema `pricing`; migration só com tabelas novas. (b) **Segurança** — lista com `pricing.view` (custo e margem); aplicar e manter conferem `catalog.edit_price` no serviço (403 antes de ler qualquer revisão); lote de 1 a 500 ids distintos (422); IDOR: revisão é do schema do tenant e o produto vem da revisão, nunca do corpo; corrida: o preço atual e o sugerido esperados são conferidos sob a trava da tabela e a revisão pelo `xmin` (409 `price_review_changed`, nada gravado); job sempre com `tenantId` (`TenantJob`), `FOR UPDATE SKIP LOCKED` na fila; auditoria da decisão; a notificação não leva custo nem preço; `Cache-Control: no-store` do grupo. Sem 2FA: o efeito é o mesmo do "Aplicar sugerido" da CAT-08 (que não pede). (c) **UX** — aba só com a Precificação configurada; estados de carregando, vazio com ação e erro; prévia do lote com margem antes → depois e confirmação com o mesmo verbo; 409 recarrega e explica; item sem produto só com "Manter"; sino uma vez por dia; ajuda e `<Dica>`. (d) **Benchmark (30/11/2026)** — Omie recalcula o CMC em toda entrada e tem tabela com base no CMC e "atualizar os produtos da tabela", além de alteração de preço em massa ([tabelas](https://ajuda.omie.com.br/pt-BR/articles/1399985-tabelas-de-preco), [CMC](https://ajuda.omie.com.br/pt-BR/articles/6597224-como-e-feito-o-calculo-do-cmc), [em lote](https://ajuda.omie.com.br/pt-BR/articles/4136279-atualizando-em-lote-os-precos-de-venda-dos-produtos)); Bling recalcula o custo médio a cada compra, sem fila de revisão nem markup na entrada documentados ([margem](https://ajuda.bling.com.br/hc/pt-br/articles/35658275718551-Dashboard-Margem-por-Pedido)); Tiny/Olist: atualizar o custo na importação, sem fonte oficial de revisão de preço. Nenhum dos três tem lista de preços a revisar por motivo (abaixo do mínimo, da meta, sugerido mudou) com prévia de margem: **acima do piso**; a alteração em lote (piso do Omie) é atendida. | Claude |
| 30/11/2026 | 1.0 | **Implementada.** Migration aditiva `20261130050416_PriceReviewsPrc05` (só tabelas novas no schema `pricing`: `price_reviews`, `price_recalc_queue`, `price_recalc_schedule`); sem permissão nova (`pricing.view` e `catalog.edit_price`, que já existem; nada no `ModuleCatalog` nem no seed). Evento novo `ItemAverageCostChanged` (Estoque); consumidores `PriceRecalcConsumers` (custo médio, custo-hora, estrutura padrão); contrato novo `IItemListPrices` (Catálogo); job `PriceRecalcJob` (`TenantJob`). Testes: `PriceReviewRulesTests` (6), `PricingPriceReviewTests` (4: regressão `factory` sem política, fila → job → `item_prices` e revisão com ficha que usa o item e idempotência, aplicar em lote com 403/422/409 e "Manter preço"), `OpenApiDocumentTests`, `EndpointAuthorizationTests`; Vitest `price-reviews.test.ts` e `pricing.test.ts` (aba nova) e cobertura da ajuda; lint, tsc e build. **Decisões tomadas sem o PO (a opção mais segura; o PO pode rever):** (1) a comparação é com a **tabela padrão** só (as de canal, cliente e derivadas ficam fora; a derivada de outra tabela já acompanha); (2) **aplicar é tudo ou nada**: qualquer revisão com sugerido, preço de tabela ou situação diferente do que a pessoa viu dá 409 e nada é gravado; (3) "Manter preço" exige `catalog.edit_price` (a mesma decisão de preço que aplicar), não `pricing.edit`; (4) "Manter" e "Aplicar" valem até o sugerido mudar além do limite em relação ao da decisão ou o preço cair abaixo do mínimo sem estar antes (evita a mesma revisão voltar a cada nota); (5) revisão aberta cujo motivo sumiu fecha sozinha como "Resolvida" (sem quem); (6) "abaixo da meta" = preço da tabela abaixo do sugerido (o sugerido é o preço na meta); (7) item sem ficha ganha `item_prices` com `sheet_revision` 0 quando tem custo (revenda pelo custo médio), para o aviso do sugerido funcionar na revenda; (8) a mudança de política ou de exceção por categoria não dispara recálculo (decisão deliberada de quem mudou; a aba e o Catálogo mostram o valor vivo); (9) sino uma vez por dia para quem tem `catalog.edit_price` **e** `pricing.view`, sem custo nem preço no texto; (10) a faixa "O custo de N itens mudou" no orçamento em rascunho fica para uma story própria (PRC-05b), fora do escopo pedido; (11) o evento sai a cada movimento que muda o custo médio (não uma vez por gravação com vários itens): a fila deduplica. | Claude |
