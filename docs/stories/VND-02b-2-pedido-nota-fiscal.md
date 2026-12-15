# VND-02b-2 — Pedido de venda: nota fiscal da venda (NF-e modelo 55)

| Campo | Valor |
|---|---|
| ID | VND-02b-2 |
| Título | Nota da venda: rascunho da NF-e no pagamento, "Emitir nota" humano, `Invoiced`, DANFE e XML, nota informada por fora, "Enviar sem nota" endurecido e frete (vFrete e modalidade) |
| Tamanho | M |
| Status | Done (08/12/2026) |
| Requisitos | [VND-02a](VND-02a-pedido-de-venda-nucleo.md) · [VND-02b-1](VND-02b-1-pedido-separacao-envio-entrega.md) · [ADR 0052](../adr/0052-integracoes-conecta-e-marketplaces.md) §1 · [FIS-03a](FIS-03a-nfe-saida-emissao.md) · [FIS-03b](FIS-03b-nfe-cancelamento-cce-inutilizacao.md) · ADR 0023 |
| Dependências | **VND-02b-1** (estados e eventos da separação), FIS-03a e FIS-03b (Done) |
| Bloqueia | MKT-00p, MKT-00k2, MKT-00n (imposto por pedido), MKT-01f, MKT-01g; DIFAL é pré-requisito à parte do marco de nota e envio dos marketplaces |
| Ordem | 1b-2 (F1 — Base no ERP, depois da VND-02b-1) |

## User story
Como **dono ou vendedor**, quero **emitir a nota fiscal do pedido pago, guardar o DANFE e o XML e saber o que fazer quando a nota é rejeitada ou cancelada**, para **ter a nota certa de cada venda sem receita dobrada nem pedido enviado sem nota por engano**.

## Contexto
- A VND-02b-1 leva o pedido de `Paid` a `Picked`, `Shipped` e `Delivered` sem fiscal. Esta story acrescenta o estado `Invoiced` e toda a nota: `Paid → Picked → Invoiced → Shipped → Delivered`.
- **NF-e nunca é automática na v1:** o Fiscal prepara o rascunho e uma pessoa clica "Emitir nota". A emissão automática para volume de marketplace é da MKT-00p.
- **A ligação nota ↔ venda hoje é um stub:** `IOutgoingInvoices.ForSalesOrderAsync` devolve sempre nulo (`OutgoingInvoicesContract.cs`, perto da linha 74). Esta story o **implementa** (não cria `BySaleAsync`); os eventos da nota ganham `SaleId`.
- **Frete absorvido:** a antiga VND-02b-3 (frete na venda e na nota) virou critério desta story (CAs 28 a 30). O id VND-02b-3 só permanece como referência nas stories de marketplaces (MKT) que o citam: "VND-02b-2 (frete absorvido)".
- A receita da venda vem do `ISalesRevenue`; a nota da venda não pode contar de novo (CAs 7 e 8).

## Critérios de aceite

### Rascunho e emissão
1. **Dado** o `OrderPaid` e o módulo `fiscal` liberado, **quando** o Fiscal reage, **então** o handler **relê a venda e o pedido** e ignora os cancelados (M3); cria **só o rascunho** da NF-e a partir da venda (`ISaleLookup`, `IParties.FiscalInfoAsync`), com `Idempotency-Key` `nfe-sale-{saleId}` e índice único parcial de nota ativa por venda; **nunca emite sozinho**. Dado fiscal faltando (documento, IBGE, regra por item) gera o rascunho **com pendência** visível, não falha o evento.
2. **Dado** o `OrderPaid` de pedido **entregue pelo centro do canal** (MKT-00i2, venda sem baixa de estoque), **quando** o Fiscal reage, **então** **não** cria rascunho (filtro por origem; a regra de quem é entregue pelo canal vem da MKT-00i2).
3. **[Segurança]** **Dado** um pedido `Picked` com o rascunho pronto, **quando** quem tem `fiscal.create` clica "Emitir nota", **então** **o Fiscal recusa emitir nota de venda com o pedido fora de `Picked`** (M2: 409 "Separe o pedido antes de emitir a nota."); segue `Draft → Processing → Authorized` da FIS-03a com as mesmas pré-condições; enquanto a SEFAZ responde, o pedido mostra "Nota em processamento".
4. **[Segurança]** **Dado** o `IssueAsync`, **quando** trava a nota para emitir, **então** **relê o pedido e a venda depois do travamento** (A3): se foram cancelados no intervalo, não emite e devolve 409.
5. **[Segurança]** **Dado** uma nota de venda, **quando** é salva ou emitida, **então** **quantidade, preço e desconto dos itens ficam travados nos da venda** e a **soma da nota é igual ao total da venda** (M1); divergência de centavo é 422 e o texto aponta a linha. O que a pessoa pode editar na nota é só o que a regra fiscal permite (transporte, informações adicionais).

### Estados da nota
6. **Dado** a nota autorizada, **quando** o `InvoiceAuthorized` (com `SaleId`, campo novo e aditivo) chega, **então** o pedido passa a `Invoiced`, publica `OrderInvoiced` e mostra número, chave e "Baixar DANFE" e "Baixar XML". **Os consumidores relêem a situação atual da nota por `ForSalesOrderAsync`** em vez de seguir só o evento (A4), com teste de entrega invertida (cancelada chegando antes da autorizada).
7. **[Segurança]** **Dado** o `InvoiceAuthorized` de uma nota com `SaleId`, **quando** o Fiscal o processa, **então** **não grava o corte de tributos do projeto** (`FiscalSettings.StartProjectTaxCutover`, hoje chamado em `OutgoingInvoiceEffects.PublishAuthorizedAsync` para qualquer nota) e **não entra em `RevenueAsync` nem em `CutoverOnAsync`** (A1); teste: tenant sem corte emite NF-e de pedido e a receita por título não muda.
8. **[Segurança]** **Dado** a NF-e de uma venda, **quando** o DRE e o faturamento são montados, **então** ela fica fora da receita por nota do `IOutgoingInvoices.RevenueAsync` (a receita vem do `ISalesRevenue`) e **não baixa estoque** (a baixa foi na venda).
9. **Dado** a nota rejeitada (`InvoiceRejected` com `SaleId`), **quando** chega, **então** o pedido fica `Picked` com a faixa "Nota rejeitada", o motivo e "Corrigir nota"; **denegada** (`InvoiceDenied` com `SaleId`): faixa "Nota denegada" e o pedido permite **cancelar e estornar** (M6).
10. **Dado** a NF-e cancelada (`InvoiceCancelled` com `SaleId`, FIS-03b) com o pedido `Invoiced`, **quando** chega, **então** o pedido volta a `Picked`; **depois de cancelada**, "Nova nota" cria nova tentativa numerada sobre a venda (M4).
11. **Dado** a NF-e cancelada com o pedido já `Shipped` ou `Delivered`, **quando** chega, **então** o pedido **não volta de estado**: mostra a faixa **"Nota cancelada depois do envio"** e abre a tarefa para quem tem `fiscal.approve` decidir (nova nota, devolução) (M5, P9).

### Cancelamento do pedido
12. **[Segurança]** **Dado** um pedido `Picked` com rascunho, **quando** o pedido é cancelado, **então** o **rascunho é descartado de forma síncrona pelo contrato do Fiscal, na mesma transação do cancelamento** (A3).
13. **[Segurança]** **Dado** a nota `Processing`, `ContingencyPending` ou `Authorized`, **quando** tento cancelar o pedido, **então** é recusado com "Cancele a NF-e {número} antes." (FIS-03b); em `Invoiced` em diante vale a mesma recusa.
14. **[Segurança]** **Dado** o `InvoiceAuthorized` chegando para um pedido já `Cancelled` (corrida), **quando** o consumidor processa, **então** gera o alerta **"Nota autorizada de pedido cancelado"** para quem tem `fiscal.approve`, com a ação para cancelar a nota; nada muda no pedido.

### Arquivos da nota
15. **Dado** `AuthorizedAsync`, **quando** guarda o DANFE, **então** guarda também para **nota de venda** (M7: hoje só guarda quando há `ShipmentId`); o XML e o DANFE ficam como arquivos do sistema (dono `OutgoingInvoice`) e a rota do arquivo serve nota de venda.
16. **[Segurança]** **Dado** a aba **Nota** do pedido, **quando** abro "Baixar DANFE", **então** exige **`fiscal.view`** além de `sales.view` (o DANFE traz CPF e endereço); sem a permissão, o botão vem escondido e a rota responde 403 `forbidden`.

### Nota informada por fora
17. **Dado** uma nota emitida fora do sistema (outro emissor, nota do marketplace), **quando** quem tem `fiscal.create` aciona "Nota informada por fora" no pedido `Picked` com número, série, chave e a data (e o XML opcional), **então** o pedido segue como `Invoiced`, a nota fica registrada sem emissão pelo sistema, a ação vai para a **auditoria** e não há receita por nota (CA 8) nem baixa de estoque; chave repetida em outra venda é 409 (P5).

### Envio sem nota
18. **[Segurança]** **Dado** o parâmetro `sales.order_ship_without_invoice` (**padrão desligado**), **quando** ligo, **então** exige `sales.approve`, a mudança é **auditada** e **avisa os Proprietários** por notificação.
19. **[Segurança]** **Dado** o parâmetro ligado, **quando** aciono "Enviar sem nota" ou "Entregar sem nota" no pedido `Picked` (`sales.approve`), **então** o **motivo é obrigatório** e fica na auditoria e em `shipped_without_invoice_reason`; o **rascunho é descartado na mesma transação**; o pedido entra no relatório **`/sales/reports/non-fiscal`**.
20. **[Segurança]** **Dado** o parâmetro ligado, **quando** o pedido tem **nota que não seja rascunho** (`Processing`, `Authorized`, `Rejected` em tentativa, etc.), **então** "Enviar sem nota" é **recusado** com "Há uma nota deste pedido: cancele ou conclua a nota antes."; e **nunca vale para pedido de origem `Marketplace`** (o canal exige a nota; resposta 409 "Pedido de canal não envia sem nota.") (P7).
21. **Dado** o parâmetro desligado, **quando** o pedido está `Picked`, **então** só avança pela nota (ou pela nota informada por fora); sem o módulo `fiscal`, o pedido mostra "Libere o Fiscal ou ative 'Enviar sem nota' em Configurações → Parâmetros.". **Nota:** o parâmetro entra aqui; na VND-02b-1 o `Picked` segue sem nota, sem parâmetro (P1); ao ligar a VND-02b-2, **o tenant passa a seguir o parâmetro** e quem não emite nota precisa ligá-lo.

### Contrato e eventos
22. **Dado** `IOutgoingInvoices.ForSalesOrderAsync(orderId)`, **quando** consultado, **então** devolve a situação da nota (inclusive `Processing`), a tentativa atual e o **prazo de cancelamento** que a MKT-00k1 usa; sem nota, nulo.
23. **Dado** `OrderInvoiced`, **quando** acontece, **então** vai ao outbox na mesma transação, sem dado pessoal, como na VND-02a CA 27; `sales_order.invoiced` já está no catálogo da INT-02.
24. **Dado** `InvoiceAuthorized`, `InvoiceCancelled`, `InvoiceRejected` e `InvoiceDenied`, **quando** a nota é de venda, **então** o evento carrega `SaleId` (campo novo, **aditivo**; consumidores antigos ignoram).
25. **[Segurança]** **Dado** a lista de notas do Fiscal, **quando** abro `fiscal.view`, **então** a nota de venda aparece com a origem "Pedido {PV}" e o filtro por origem (Romaneio, Pedido) funciona.

### Tributos
26. **Dado** a nota da venda, **quando** o imposto sai no `InvoiceAuthorized.Taxes`, **então** os tributos ficam **como hoje**: sem nova dedução no DRE da venda (P8); a pergunta à contadora é a decisão D5.

### Frete (absorve a antiga VND-02b-3)
27. **Dado** o pedido com frete (`shipping_amount`, MKT-00i2), **quando** o rascunho é criado, **então** o valor entra como **`vFrete`** da nota e o total da nota continua igual ao da venda (CA 5).
28. **Dado** a nota, **quando** preencho o transporte, **então** a **modalidade do frete (`modFrete`)** vem da forma de envio do pedido (`shipping_method`) pela tabela: entrega própria e correio por conta do emitente, transportadora conforme o contratante informado, retirada como "sem frete"; a pessoa pode ajustar antes de emitir.
29. **Dado** o frete na venda (`SaleView` hoje sem frete), **quando** o pedido é convertido, **então** a venda ganha o valor do frete para o total e a receita baterem com a nota; sem frete, tudo igual a hoje.

## Regras de negócio e técnicas
- **Máquina (complemento da VND-02b-1):** `Picked ──NF-e autorizada──> Invoiced ──Informar envio──> Shipped ──Confirmar entrega──> Delivered`; `Invoiced ──Entregar no balcão──> Delivered`; `Invoiced ──NF-e cancelada──> Picked`; `Picked ──nota informada por fora──> Invoiced`; com `sales.order_ship_without_invoice` (CA 18 a 20): `Picked ──Enviar sem nota──> Shipped` e `Picked ──Entregar sem nota──> Delivered`; `Picked ──Cancelar pedido e estornar venda──> Cancelled`. `Invoiced` em diante recusa cancelar pedido enquanto a nota estiver ativa.
- **Tabelas (migration aditiva):** `fiscal.outgoing_invoices.sale_id` (anulável, índice único parcial de nota ativa por venda), `attempt`; `SalesOrderStatus` ganha `Invoiced`.
- **Contratos:** `IOutgoingInvoices.ForSalesOrderAsync` (implementação); `InvoiceAuthorized`/`InvoiceCancelled`/`InvoiceRejected`/`InvoiceDenied.SaleId` (aditivo). Evento novo: `OrderInvoiced`. Consumidos pelo Sales: os quatro eventos da nota (relendo a situação atual por `ForSalesOrderAsync`, CA 6).
- **Parâmetro novo:** `sales.order_ship_without_invoice` (Configurações → Parâmetros → Pedidos de venda).

## Permissões, escopos e auditoria
- **Permissões (existentes, nenhuma nova):** `fiscal.create` (emitir, nota informada por fora, corrigir), `fiscal.view` (DANFE e XML, lista de notas), `fiscal.approve` (tarefas de nota cancelada depois do envio e de nota de pedido cancelado), `sales.edit` (envio e entrega), `sales.approve` (ligar o parâmetro, enviar sem nota, cancelar).
- **Auditoria:** nota informada por fora, ligar/desligar o parâmetro, cada "Enviar sem nota" (com o motivo) e a emissão/cancelamento da nota gravam quem, quando e antes/depois.

## Telas e estados
- **Lista (VND-02a):** o grupo "Para emitir nota" passa a valer.
- **Pedido:** aba nova **Nota** (situação, tentativa, "Nota em processamento", DANFE/XML com `fiscal.view`, faixas "Nota rejeitada", "Nota denegada" e "Nota cancelada depois do envio", "Corrigir nota", "Nova nota", "Nota informada por fora"); próximo passo em destaque "Emitir nota".
- **Verbos:** "Emitir nota" / "Nota enviada"; "Enviar sem nota" / "Envio informado sem nota"; "Nota informada por fora" / "Nota registrada".
- **Propositivo:** separado, oferece "Emitir nota" com o rascunho pronto; autorizada, oferece "Informar envio".
- **Configurações → Parâmetros → Pedidos de venda:** "Enviar sem nota" (desligado), `<Dica>` "Só para quem não emite NF-e. Cada envio sem nota pede o motivo e avisa os Proprietários.".
- **Estados:** carregando, vazio ("Sem nota ainda. A nota nasce quando o pedido é pago.") e erro (motivo da SEFAZ e como corrigir).
- **Ajuda:** criar `Ajuda/pedido-nota.md` (aba **Nota**); atualizar `Ajuda/pedidos.md`, `Ajuda/pedido.md` e a ajuda dos parâmetros; `docs/04-fluxos-estados.md` com as transições da nota.

## Plano de testes
- **Unidade:** máquina da nota; CA 5 (soma igual ao total); CA 28 (tabela de `modFrete`).
- **Integração (Testcontainers + emissor falso):** `Paid → Invoiced → Delivered`; rejeitada, denegada e cancelada (antes e depois do envio); entrega invertida de eventos (CA 6); corrida autorizada × cancelamento (CA 14); receita por título inalterada sem corte (CA 7); DRE sem receita dobrada (CA 8); envio sem nota ligado e desligado, recusa com nota, recusa em `Marketplace`, relatório não fiscal (CA 18 a 20); nota informada por fora (CA 17); DANFE exigindo `fiscal.view` (CA 16); filtro por origem do rascunho (CA 2).
- **Acesso:** só regras próprias; a varredura de três camadas já cobre as rotas.
- **Front:** Vitest da aba Nota; E2E no fechamento da feature.

## Tarefas
- [x] Fiscal: rascunho pelo `OrderPaid` (relendo e filtrando por origem), `sale_id`, `SaleId` nos quatro eventos, `ForSalesOrderAsync`, travas de M1 e M2, corte de tributos e receita (A1), DANFE de venda (M7), descarte síncrono, alerta da nota de pedido cancelado, nota informada por fora, `modFrete` e `vFrete`.
- [x] Sales: `Invoiced`, consumidores relendo a situação, faixas e tarefas (M5, M6), "Nova nota" (M4), parâmetro com auditoria e aviso, "Enviar sem nota" endurecido, relatório `/sales/reports/non-fiscal`, frete na venda.
- [x] Endpoints, OpenAPI e Orval.
- [x] Front: aba Nota, diálogos, parâmetro; Vitest.
- [x] Docs: `docs/04-fluxos-estados.md` e ajudas.
- [x] Integração conforme o plano de testes.

## Dev Notes
- **Fiscal:** `src/Modules/Fiscal/BemAqui.Fiscal.Contracts/OutgoingInvoiceContracts.cs` e `OutgoingInvoicesContract.cs` (stub de `ForSalesOrderAsync`, perto da linha 74); `OutgoingInvoiceEffects.PublishAuthorizedAsync`; o rascunho hoje nasce do romaneio em `OutgoingInvoiceService.cs`; a rota do arquivo em `OutgoingInvoiceService.Issue.cs` só serve romaneio ou NFS-e.
- Pendências do ECM-04 (lacuna 25 e dívida E14 do EmissorFiscal): conferir antes de emitir NF-e de pedido para tenant novo.
- Consumidores: [MKT-00p](MKT-00p-nota-do-pedido-do-canal.md), [MKT-00k1](MKT-00k1-cancelamento-vindo-do-canal.md), [MKT-00n](MKT-00n-resultado-do-canal.md).

## Fora de escopo
- Emissão automática da NF-e (MKT-00p). Envio parcial e pedido com várias notas ativas. Etiqueta e Correios (ECM-04, MKT-01g). DIFAL (pré-requisito à parte). Nota de devolução e devolução depois da entrega (MKT-00k2, PDV-06).

## Decisões (D1 a D6)
- **D1.** A VND-02b-3 (frete) é absorvida como critério desta story (CAs 27 a 29) — **pendente de confirmação do PO (P4).** Recomendação: aceitar; evita uma story pequena que depende desta.
- **D2.** "Nota informada por fora" fica nesta story, com `fiscal.create` e auditoria — **pendente de confirmação do PO (P5).** Recomendação: aceitar.
- **D3.** "Enviar sem nota" exige `sales.approve`, nunca vale para origem `Marketplace` e é endurecido pelos CAs 18 a 20 — **pendente de confirmação do PO (P7).** Recomendação: aceitar.
- **D4.** Tributos da nota de venda ficam como hoje, sem nova dedução no DRE — **pendente de confirmação do PO (P8).** Recomendação: manter até conversar com a contadora; pergunta aberta: "O imposto da nota de venda deve reduzir a receita no DRE do pedido?".
- **D5.** Nota cancelada depois do envio não volta o pedido de estado: faixa "Nota cancelada depois do envio" e tarefa para `fiscal.approve` — **pendente de confirmação do PO (P9).** Recomendação: aceitar.
- **D6.** Regras de segurança da revisão de 07/12/2026 (A1, A3, A4, M1 a M7, DANFE com `fiscal.view`, filtro por origem) adotadas sem alternativa.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 26/11/2026 | 0.1 | Story original VND-02b (separação, nota, envio e entrega). | Claude (planejamento) |
| 08/12/2026 | 1.0 | Implementada. Decisões conservadoras: a chave do envio ao Emissor segue `nfe-{nota}-{tentativa}` (a idempotência do rascunho vem do índice único por venda e da inbox); a corrida emitir × cancelar fecha pela versão (`xmin`) da nota; o frete do pedido (`shipping_amount`, CA 27 e 29) espera a MKT-00i2 (a nota nasce com frete zero e o `vFrete` já entra na soma); o XML da nota informada por fora fica para depois (arquivo do usuário pede antivírus); a "tarefa" de `fiscal.approve` é o aviso no sino e a faixa no pedido; `indPres` da nota da venda = internet (balcão: presencial); "Enviar sem nota" recusa também a nota rejeitada ou denegada. | Claude |
| 08/12/2026 | 1.1 | CAs 27 e 29 fechados pela MKT-00i2: a nota da venda leva o frete do pedido em `vFrete`; o pedido vendido sem baixa (enviado pelo canal) não ganha rascunho automático (CA 2). | Claude |
| 07/12/2026 | 0.2 | Dividida da VND-02b: nota da venda. Revisões de segurança e arquitetura (A1, A3, A4, M1 a M7), `ForSalesOrderAsync` em vez de `BySaleAsync`, DANFE com `fiscal.view`, "Enviar sem nota" endurecido, frete (VND-02b-3) absorvido. | Claude (planejamento) |
