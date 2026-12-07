# VND-02b-1 — Pedido de venda: separação, envio e entrega (sem fiscal)

| Campo | Valor |
|---|---|
| ID | VND-02b-1 |
| Título | Depois do pagamento: lista de separação, envio e entrega do pedido de venda, com cancelamento do pedido separado, sem nota fiscal |
| Tamanho | M |
| Status | Done (07/12/2026) |
| Requisitos | [VND-02a](VND-02a-pedido-de-venda-nucleo.md) (Done) · [ADR 0052](../adr/0052-integracoes-conecta-e-marketplaces.md) §1 · [ADR 0003](../adr/0003-acoes-especificas-por-modulo.md) · [Revisão do marketplaces](../integracoes/marketplaces/05-revisao.md) §2.1 e §2.2 |
| Dependências | VND-02a (Done) |
| Bloqueia | VND-02b-2, MKT-00i1, MKT-00i2, MKT-00k2, MKT-01g (e o marco M2 do épico de marketplaces); ECM-04 |
| Ordem | 1b-1 (F1 — Base no ERP, logo depois da VND-02a) |

## User story
Como **dono ou vendedor**, quero **separar o pedido pago, informar o envio e confirmar a entrega**, para **acompanhar cada pedido até o cliente sem depender da nota fiscal**.

## Contexto
- A VND-02a leva o pedido até `Paid` e converte em venda. Esta story cobre `Paid → Picked → Shipped → Delivered`, mais a entrega no balcão e o cancelamento do pedido separado. **Não há fiscal aqui:** o estado `Invoiced`, o rascunho da NF-e e o "Emitir nota" são da [VND-02b-2](VND-02b-2-pedido-nota-fiscal.md).
- **Separar não mexe em estoque.** A baixa do estoque já aconteceu na venda, ao pagar (VND-02a). A separação só registra que o pedido foi reunido e imprime a lista.
- **Por que sem nota nesta etapa (P1):** sem a VND-02b-2, `Picked` segue para `Shipped` ou `Delivered` direto, sem parâmetro. Quando a VND-02b-2 entra, o parâmetro `sales.order_ship_without_invoice` passa a controlar esse caminho (ver a story).
- A divisão da antiga VND-02b em duas histórias nasce da revisão de 07/12/2026: a primeira é pré-requisito do M2 de marketplaces e não depende do Fiscal.
- **Pedido entregue pelo centro do canal** (MKT-00i2, venda sem baixa de estoque) **não recebe "Separar"**: o filtro por origem fica registrado aqui como gancho; quem o aplica é a MKT-00i2.

## Critérios de aceite

### Separação
1. **Dado** um pedido `Paid`, **quando** aciono "Separar" (`sales.edit`), **então** vejo a lista de separação (produto, variação, quantidade, local), posso imprimi-la (QuestPDF) e confirmo "Separado"; o pedido passa a `Picked` e publica `OrderPicked`. **Nenhum movimento de estoque é gravado** (a baixa foi na venda).
2. **Dado** uma linha com "Reserva com falta" (VND-02a CA 14), **quando** separo, **então** a linha mostra a falta e o pedido pago tem prioridade na próxima entrada; "Separado" fica desabilitado com o motivo até haver saldo.
3. **[Segurança]** **Dado** a lista de separação (`GET /api/v1/sales/orders/{id}/picking-list.pdf`, `sales.view`), **quando** é gerada, **então** traz só número do pedido, produto, variação, quantidade e local (o `sale.StockLocationId`, um por pedido); **não traz CPF, telefone nem endereço** do cliente (LGPD: quem separa não precisa); pedido de outro tenant responde 404, igual ao pedido inexistente.
4. **[Segurança]** **Dado** duas pessoas acionando "Separar" no mesmo pedido ao mesmo tempo, **quando** os dois pedidos chegam, **então** só um passa a `Picked` e o outro recebe 409 `invalid_order_transition` ("Este pedido está Separado e não pode ser separado."); a transição é gravada sobre o `xmin` do pedido, com teste de concorrência.
5. **Dado** um pedido de origem `Marketplace` entregue pelo centro do canal (venda sem baixa), **quando** o pedido está `Paid`, **então** "Separar" não é oferecido nem aceito para ele (filtro por origem registrado como gancho; a regra de quem é "entregue pelo canal" vem da MKT-00i2).

### Envio e entrega
6. **Dado** um pedido `Picked`, **quando** aciono "Informar envio" (`sales.edit`) com a forma (entrega própria, transportadora, correio) e o código de rastreio opcional, **então** passa a `Shipped` e publica `OrderShipped`; "Confirmar entrega" leva a `Delivered` e publica `OrderDelivered`.
7. **Dado** um pedido `Picked` retirado pelo cliente, **quando** aciono "Entregar no balcão", **então** vai direto a `Delivered` e publica `OrderDelivered` (P2).
8. **Dado** `Picked` sem nota fiscal nesta etapa, **quando** informo o envio ou a entrega, **então** o motivo é opcional e, se informado, fica em `shipped_without_invoice_reason` e na auditoria (P1: sem parâmetro; o endurecimento da VND-02b-2 não vale aqui).
9. **[Segurança]** **Dado** o código de rastreio, **quando** `OrderShipped` é publicado, **então** o **código de rastreio não vai no payload do evento** (nem outro dado pessoal); quem precisa lê pela API do pedido, com `sales.view`.

### Cancelamento
10. **[Segurança]** **Dado** um pedido `Picked`, **quando** quem tem `sales.approve` aciona "Cancelar pedido e estornar venda", **então** vale a mesma regra do `Paid` (VND-02a CA 26: "Já devolvi o valor ao cliente", devolução contra o título, DRE e caixa coerentes); sem `sales.approve`, 403 `forbidden`. Depois da entrega (`Delivered`) é devolução, fora de escopo (P3).
11. **[Segurança]** **Dado** `SalesOrderService.CancelAsync` e `IntegrationOrderEndpoints` (cancelamento por aplicativo), **quando** o pedido está pago ou separado, **então** a regra de "cancelamento depois do pagamento" vale para **"pago em diante" (`Paid` e `Picked`)**, não mais só para `Paid`; o `Shipped` e o `Delivered` recusam com 409 ("Este pedido já foi enviado: faça a devolução.").
12. **Dado** o cancelamento vindo do canal (MKT-00k1 CA 4), **quando** é aplicado por **caminho de sistema**, **então** o contrato de cancelamento aceita o chamador de sistema do canal **sem exigir `sales.approve` e sem a caixa "Já devolvi"** (o dinheiro é do canal), com `origin`/autor de sistema na auditoria e na linha do tempo; pessoa e aplicativo comum continuam presos ao CA 10.
13. **[Segurança]** **Dado** uma venda nascida de pedido (`SourceType == "SalesOrder"`), **quando** alguém chama `POST /api/v1/sales/{id}/cancel` (`SalesEndpoints`, `SaleService.CancelAsync`), **então** responde 409 `cancel_via_order` com "Cancele pelo pedido {PV}." e nada muda (A2: hoje a rota não testa a origem e deixaria cancelar a venda sem passar pelo pedido).

### Eventos e escopos
14. **Dado** `OrderPicked`, `OrderShipped` e `OrderDelivered`, **quando** acontecem, **então** vão ao outbox na mesma transação, **sem dado pessoal e sem rastreio** (CA 9), como na VND-02a CA 27; a INT-02 traduz para `sales_order.picked|shipped|delivered`.
15. **Dado** os escopos de aplicativo conectado (`ConnectedAppScopes.cs`) e o catálogo de avisos (`OutboundWebhookCatalog.cs`), **quando** a story entra, **então** os eventos `sales_order.picked|shipped|delivered` (escopo `sales.view`) já esperados pelo catálogo são **conferidos** e cobertos por teste de tradução; qualquer divergência vira ajuste aditivo, nunca renomeação. `sales_order.invoiced` continua do catálogo e só dispara com a VND-02b-2.

### Telas
16. **Dado** a lista de pedidos, **quando** abro, **então** os grupos "Para separar" e "Para enviar" passam a valer (o "Para emitir nota" é da VND-02b-2); o pedido ganha a aba **Entrega** e o próximo passo em destaque ("Separar", "Informar envio", "Confirmar entrega"); com a faixa lateral âmbar ou vermelha para parado.
17. **Dado** o menu e a ajuda, **quando** a story entra, **então** `docs/04-fluxos-estados.md` traz a máquina completa desta story (incluindo `Picked → Cancelled`) e a ajuda do pedido está escrita (seção "Ajuda").

## Regras de negócio e técnicas
- **Máquina (complemento da VND-02a):** `Paid ──Separar──> Picked ──Informar envio──> Shipped ──Confirmar entrega──> Delivered`; `Picked ──Entregar no balcão──> Delivered`; `Picked ──Cancelar pedido e estornar venda──> Cancelled` (`sales.approve`). Transição fora da máquina: 409 `invalid_order_transition`; toda transição grava `sales.order_transitions` sobre o `xmin` do pedido.
- **Tabelas (migration só aditiva):** `sales.orders` ganha `shipping_method`, `tracking_code`, `shipped_without_invoice_reason` (anuláveis). `SalesOrderStatus` ganha `Picked`, `Shipped`, `Delivered`.
- **Local da separação:** vem de `sale.StockLocationId`; um local por pedido.
- **Eventos novos:** `OrderPicked`, `OrderShipped`, `OrderDelivered`. Nenhum consumido.
- **Cancelamento generalizado:** `SalesOrderService.CancelAsync` (hoje testa `== Paid`) e `IntegrationOrderEndpoints` passam a "pago em diante".
- **Datas:** transições em `timestamptz` (UTC), exibidas em `America/Sao_Paulo`.

## Permissões, escopos e auditoria
- **Permissões (existentes, nenhuma nova):** `sales.view` (lista de separação, ler rastreio), `sales.edit` (separar, informar envio, entregar), `sales.approve` (cancelar pedido pago ou separado). Sem ação nova no `ModuleCatalog`.
- **Escopos de aplicativo:** nenhum novo; leitura dos eventos por `sales.view` (CA 15).
- **Auditoria:** `IAuditable` no pedido grava quem, quando e antes/depois (inclui `shipping_method`, `tracking_code` e o motivo opcional); a linha do tempo registra cada transição.

## Telas e estados
- **Pedido:** nova aba **Entrega** (forma, rastreio, datas, motivo) e diálogos "Separar" (com a lista e "Imprimir lista"), "Informar envio", "Confirmar entrega", "Entregar no balcão".
- **Estados:** carregando, vazio (pedido sem separação: "Nada separado ainda. Separe o pedido para começar." com o botão "Separar") e erro (o que houve e como resolver, ex.: falta de reserva).
- **Verbos:** "Separar" / "Separado"; "Informar envio" / "Envio informado"; "Confirmar entrega" / "Entrega confirmada"; "Entregar no balcão" / "Entrega confirmada".
- **Propositivo:** pago, oferece "Separar"; separado, oferece "Informar envio" (ou "Entregar no balcão" se a forma do pedido for retirada); enviado, "Confirmar entrega".
- **Ajuda:** criar `Ajuda/pedido-entrega.md` (aba **Entrega**, `modulo: sales`) e atualizar `Ajuda/pedidos.md` e `Ajuda/pedido.md`; `<Dica>` em "Separar não mexe no estoque" e "Código de rastreio". O teste de cobertura da ajuda precisa passar.

## Plano de testes
- **Unidade:** todas as transições da máquina (válidas e inválidas); filtro por origem do CA 5.
- **Integração (Testcontainers):** `Paid → Picked → Shipped → Delivered`; entrega no balcão; separar duplo (CA 4, `xmin`); cancelamento em `Picked` com DRE e caixa; recusa em `Shipped`; cancelar a venda do pedido direto (CA 13, 409); caminho de sistema do canal (CA 12); lista de separação sem dado pessoal e 404 entre tenants (CA 3); evento sem rastreio (CA 9).
- **Acesso:** só as regras próprias (CA 3, 10, 12, 13); a varredura das três camadas já cobre as rotas.
- **Front:** Vitest dos diálogos e estados; E2E fica para o fechamento da feature.

## Tarefas
- [x] Sales Domain/Application: transições, separação (PDF QuestPDF), envio, entrega, generalização do cancelamento, caminho de sistema do canal, bloqueio de `POST /sales/{id}/cancel` para venda de pedido.
- [x] Endpoints `/{id}/pick`, `/ship`, `/deliver`, `/picking-list.pdf`; OpenAPI e Orval.
- [x] Eventos `OrderPicked`, `OrderShipped`, `OrderDelivered` e conferência de `ConnectedAppScopes.cs` e `OutboundWebhookCatalog.cs`.
- [x] Migration aditiva (`shipping_method`, `tracking_code`, `shipped_without_invoice_reason`).
- [x] Front: aba Entrega, diálogos, grupos da lista; Vitest.
- [x] Docs: `docs/04-fluxos-estados.md` (máquina) e ajudas.
- [x] Integração conforme o plano de testes.

## Dev Notes
- **Cancelamento:** `src/Modules/Sales/BemAqui.Sales.Application/` (`SalesOrderService.CancelAsync`, hoje com `== Paid` perto da linha 199) e `IntegrationOrderEndpoints` (perto da linha 178); `SalesEndpoints.cs` (rota `POST /sales/{id}/cancel`, perto da linha 69) e `SaleService.CancelAsync`.
- **Catálogo de eventos:** `ConnectedAppScopes.cs` e `OutboundWebhookCatalog.cs` (perto da linha 80).
- **Cancelamento do canal:** [MKT-00k1](MKT-00k1-cancelamento-vindo-do-canal.md) CA 4.
- Referência de formato de lista em PDF: romaneio da Produção (QuestPDF).

## Fora de escopo
- Nota fiscal, `Invoiced`, "Enviar sem nota" como parâmetro e frete (VND-02b-2). Etiqueta e Correios (ECM-04, MKT-01g). Envio parcial. Devolução depois da entrega.

## Decisões (D1 a D7)
- **D1.** Separar não mexe em estoque; a baixa foi na venda. Corrige `docs/integracoes/marketplaces/04-telas.md` (a ação em lote "Marcar N como separados" não confirma efeito de estoque).
- **D2.** Cancelar em `Picked` exige `sales.approve`, a mesma regra do `Paid` — **pendente de confirmação do PO (P3).** Recomendação: manter, porque o estorno mexe em caixa e DRE.
- **D3.** `Picked → Shipped/Delivered` sem nota e sem parâmetro nesta story — **pendente de confirmação do PO (P1).** Recomendação: aceitar; o parâmetro entra com a VND-02b-2.
- **D4.** "Entregar no balcão" entra aqui, de `Picked` direto a `Delivered` — **pendente de confirmação do PO (P2).** Recomendação: aceitar, é o caso comum do varejo.
- **D5.** ATD-02 e ATD-05a ganham `picked|shipped|delivered` com esta story; `invoiced` e a 2ª via da nota ficam para depois da VND-02b-2 — **pendente de confirmação do PO (P6).** Recomendação: aceitar; nota registrada nas duas stories.
- **D6.** Rastreio fora do payload dos eventos e lista de separação sem dado pessoal (decisão de segurança da revisão de 07/12/2026).
- **D7.** Pedido de origem Marketplace pode ser enviado/entregue sem nota na -1 (P1); a trava "nunca sem nota em Marketplace" entra na -2 — pendente de confirmação do PO.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 26/11/2026 | 0.1 | Story original VND-02b (separação, nota, envio e entrega). | Claude (planejamento) |
| 07/12/2026 | 1.0 | Dividida da VND-02b: separação, envio e entrega sem fiscal. Revisões de segurança (A2, cancelamento em `Picked`, caminho de sistema do canal, LGPD da lista, `xmin`, rastreio fora do evento), arquitetura e UX. | Claude (planejamento) |
| 07/12/2026 | 1.1 | Implementada: migration `SalesOrderFulfillmentVnd02b1` (aditiva, com `picked_at`/`shipped_at`/`delivered_at`), contrato `ISalesOrderChannelCancellation` para o CA 12, ajuda `loja-pedido-entrega.md`. Mensagem do CA 4 em minúscula ("separado"), como as demais da máquina. | Claude (dev) |
