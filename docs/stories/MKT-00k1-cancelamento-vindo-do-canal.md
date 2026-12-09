# MKT-00k1 — Cancelamento vindo do canal

| Campo | Valor |
|---|---|
| ID | MKT-00k1 |
| Título | O cancelamento que vem do canal cancela o pedido e libera a reserva; depois da nota, vira a tarefa "Cancelar ou devolver a nota", que mostra até quando dá para cancelar, sem desfazer nada sozinho. Devolução, reclamação e estorno aparecem no pedido como **Ocorrências**, com a saída ao lado, e o efeito no dinheiro fica para o repasse |
| Tamanho | M |
| Entrega | M2 — Pedidos e resultado previsto |
| Status | Done (09/12/2026; PR aberto, CI verde, aguardando merge) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, A-5, A-6, U-10, §6 e §7 · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 1, 4 e 5), §5 e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4 (`channel_order_incidents`), §5.2, §5.5 e §6 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §1.2 e §9 · [telas](../integracoes/marketplaces/04-telas.md) §9, §13 e §14 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §8 (item 7) · [duvidas](../integracoes/marketplaces/duvidas.md) decisão 5 · [VND-02a](VND-02a-pedido-de-venda-nucleo.md) CA 25 e 26 · VND-02b-1 e VND-02b-2 |
| Dependências | MKT-000, MKT-00i1 e MKT-00i2 (pedido pago fora), MKT-00j1 e MKT-00j2 (espelho, pendências), MKT-00l (título contra o canal, da mesma entrega). O ramo "depois da nota" só é exercitado de ponta a ponta com a VND-02b-2 e a MKT-00p (M4); aqui é testado por contrato |
| Bloqueia | MKT-00k2, MKT-01i |
| Repositórios | ERP |
| Ordem | 5 do M2 |

> **Texto de tela.** A aba e a lista chamam-se **Ocorrências**. A tarefa é **"Cancelar ou devolver a nota"**; a da devolução, **"Receber a devolução"**. O aviso do dinheiro é "O efeito no dinheiro aparece no próximo repasse". O que se resolve no painel do canal segue o padrão **"… no {canal} (abre em outra aba)"** e, na volta, **"Já fiz"** (U-10).

## User story
Como **dono ou auxiliar de uma loja que vende em marketplace**, quero **que o pedido cancelado no canal solte o estoque na hora e que devoluções e reclamações apareçam no pedido com o que eu preciso fazer e até quando**, para **não despachar pedido cancelado, não deixar peça presa e não perder o prazo de uma reclamação nem o de cancelar uma nota**.

## Contexto (conferido no código em 03/12/2026)
- Cancelar pedido hoje é ato de pessoa: em `Draft`, `Open` ou `AwaitingPayment` pede motivo de 3 a 200 caracteres; em `Paid` exige `sales.approve`, não pode ser aplicativo e exige a caixa "Já devolvi o valor ao cliente" (`src/Modules/Sales/BemAqui.Sales.Application/SalesOrderService.Payments.cs:182-217`). O cancelamento do pago estorna a venda (`:225`), devolve contra o título quando foi boleto (`:231-238`), libera a reserva (`:245`) e publica `OrderCancelled` (`:248`; contrato em `Sales.Contracts/SalesOrderContracts.cs:64-66`).
- A venda cancelada tem a baixa de estoque estornada pelo consumidor de `SaleCancelled` (`Sales.Application/SaleStockConsumer.cs:25-28`).
- **O pedido não tem estado depois de `Paid`:** `SalesOrderStatus` é `Draft`, `Open`, `AwaitingPayment`, `Paid`, `Cancelled` (`SalesOrderContracts.cs:10-18`). `Picked`, `Shipped` e `Delivered` são da VND-02b-1; `Invoiced`, da VND-02b-2.
- **Não há nota de pedido de venda:** `IOutgoingInvoices.ForSalesOrderAsync` devolve sempre nulo (`src/Modules/Fiscal/BemAqui.Fiscal.Application/Invoices/OutgoingInvoicesContract.cs:74`). A nota do pedido do canal chega no M4 (MKT-00p).
- **A devolução de venda que existe é só a do caixa:** o `SaleReturnService` filtra `SaleChannel.Pos`, a loja e o aparelho (`Sales.Application/SaleReturnService.cs:61`, `:75`, `:107`). A devolução de venda fora do caixa é a MKT-00k2 (M4).
- Existe o caso "pago depois de cancelado" com decisão de pessoa (`SalesOrder.PaidAfterCancel`, `Sales.Domain/SalesOrder.cs:104-105`): o padrão do produto é não desfazer nem refazer dinheiro sozinho.
- O título contra o canal (`IChannelReceivables`) é da MKT-00l, da mesma entrega.

## Glossário
- **Ocorrência:** registro de reclamação, devolução, mediação ou estorno do canal ligado a um pedido (`channel_order_incidents`).
- **Tarefa:** o que a pessoa precisa fazer por causa de uma ocorrência ou de um cancelamento (`CancelOrReturnInvoice`, `ReceiveReturn`).
- **Origem do cancelamento:** quem cancelou no canal (comprador, vendedor ou o próprio canal).
- **Prazo de cancelamento da nota:** até quando a nota ainda pode ser cancelada, informado pelo Fiscal; depois dele, só nota de devolução.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "cancelamento de hoje": cancelar pedido pelo backoffice (antes e depois de pago), pela API de integração e cancelar venda no caixa mantêm regras, permissões, mensagens e efeitos; o cancelamento de pedido que **não** é pago fora continua exigindo `sales.approve` e "Já devolvi o valor ao cliente" quando pago; a migration só cria `marketplaces.channel_order_incidents` e colunas anuláveis no espelho (teste: caso novo na varredura da MKT-00a, sem retrato próprio; `SalesOrderTests` sem alteração; migration sobre cópia).

### Cancelamento vindo do canal
2. **Dado** o pedido relido com a situação "cancelado", **quando** só existe o espelho ("Aguardando vínculo", ou pedido que nunca chegou a ser importado), **então** a reserva feita em nome do espelho é liberada, as pendências dele fecham e o espelho fica `Cancelled`, sem criar pedido de venda (teste: integração nos dois casos).
3. **Dado** pedido de venda `Open`, **quando** o canal cancela, **então** o pedido vai a `Cancelled` com o motivo "Cancelado no canal ({origem})", o autor "Integração {canal} (conta {apelido})" na linha do tempo, a reserva é liberada na mesma transação e `OrderCancelled` é publicado; o disponível volta a subir para os outros canais pelo evento do Estoque, quando o envio de estoque existir (teste: integração).
4. **Dado** pedido `Paid` (virou venda) **sem nota autorizada**, até a separação (`Picked`; enviado, entregue ou devolvido segue a tarefa "Confirmar cancelamento / receber a devolução", ver Pontos em aberto), **quando** o canal cancela, **então** o pedido vai a `Cancelled`, a venda é estornada pelo caminho de hoje (a baixa de estoque é estornada) e o título contra o canal é cancelado **sem baixa**; por ser pedido pago fora, não se exige `sales.approve` nem "Já devolvi o valor ao cliente", porque o reembolso é do canal; **nenhum dinheiro é movimentado** no ERP (teste: integração conferindo receita zerada, estoque de volta e nenhum lançamento de caixa).
5. **Dado** um pedido despachado pelo centro do canal (venda sem movimento de estoque, MKT-00i2), **quando** o canal cancela, **então** a venda é estornada e o título cancelado **sem movimento de estoque**: nada volta ao local da conta, porque nada saiu de lá (teste: integração conferindo o saldo).
6. **Dado** o título contra o canal **já baixado** (à mão ou por repasse), **quando** o canal cancela, **então** a baixa **não é estornada**: o pedido é cancelado, o espelho ganha a pendência "Repasse a acertar" e o acerto fica para a linha de estorno do repasse (MKT-00m1 e 00m2) (teste: integração com o contrato de título devolvendo "já liquidado").
7. **Dado** pedido com **nota autorizada**, **quando** o canal cancela, **então** **nada muda sozinho**: o pedido fica como está, o espelho ganha `CancelOrReturnInvoice`, nasce a tarefa "Cancelar ou devolver a nota" na Minha pauta, e a nota **nunca** é cancelada pelo módulo (teste: contrato com um Vendas de teste devolvendo `NeedsInvoiceAction`; ponta a ponta quando a VND-02b-2 e a MKT-00p existirem).
8. **Dado** a tarefa "Cancelar ou devolver a nota" (U-10), **quando** abro, **então** ela mostra **até quando dá para cancelar a nota** ("Dá para cancelar até 14/12 às 10h32. Depois disso, só com nota de devolução."), com o prazo lido do Fiscal e nunca calculado pelo módulo de canais; dentro do prazo a ação principal é "Cancelar a nota"; vencido, o texto muda para "O prazo para cancelar acabou em 14/12" e a ação principal passa a "Emitir nota de devolução"; as duas levam ao Fiscal (teste: integração com o prazo dentro e vencido; Vitest).
9. **Dado** nota **em processamento** na SEFAZ, **quando** o canal cancela, **então** a reconsulta é reagendada e reavalia depois da resposta; **dado** a nota cancelada por pessoa (`InvoiceCancelled`), **quando** o evento chega, **então** a tarefa é fechada e o cancelamento do pedido é reaplicado pelo CA 4 (teste: integração dos dois casos).
10. **Dado** cancelamento repetido, ou junto de outra ação no mesmo pedido (pagamento, separação), **quando** processam, **então** cancelar pedido já cancelado não faz nada e, na corrida, só uma ação vence (pelo `xmin`), com a outra reavaliada na próxima reconsulta; o espelho guarda `cancelled_at` e `cancel_origin` (comprador, vendedor ou canal) e a linha do tempo diz "Cancelado pelo comprador no canal" (ou o equivalente) (teste: reentrega; concorrência).
11. **Dado** cancelamento **parcial** (o canal cancela ou reembolsa só um item, ou um membro de carrinho), **quando** relido, **então** o pedido de venda **não é editado**: vira ocorrência com o valor e a pendência "Cancelamento parcial no canal", para a pessoa decidir (teste: integração).
12. **Dado** um pedido de canal **cancelado no ERP por pessoa** (`OrderCancelled`), **quando** o módulo consome o evento, **então** abre o alerta com a saída **"Cancelar no {canal} (abre em outra aba)"** e, na volta, **"Já fiz"** (grava quem e quando); a reconsulta seguinte fecha o alerta se o canal mostra o cancelamento ou o reabre se não; o ERP não cancela venda no canal (teste: integração do consumidor e dos dois desfechos).

### Devolução, reclamação e estorno
13. **Dado** as ocorrências relidas do canal, **quando** gravo, **então** cada uma entra ou é atualizada pelo único `(pedido, tipo, id no canal)`, com tipo (`Claim`, `Return`, `Mediation`, `Chargeback`, texto conferido no domínio), situação, resultado, valor, datas, prazo de resposta e motivo **em código**; o **texto** escrito pelo comprador não é guardado (teste: integração; varredura das colunas).
14. **Dado** devolução aprovada no canal, **quando** gravo, **então** nasce a tarefa "Receber a devolução"; **nenhuma entrada de estoque acontece sozinha** e o pedido de venda não muda de estado; até a MKT-00k2 (M4), a tarefa só oferece "Marcar como recebida" com o aviso "A entrada no estoque é feita pelo ajuste de estoque, por enquanto"; com a MKT-00k2, passa a levar à devolução da venda (teste: integração conferindo o saldo).
15. **Dado** reclamação ou mediação aberta, **quando** abro a ocorrência, **então** vejo o prazo de resposta em destaque (faixa vermelha com "Atrasada", âmbar com "Vence hoje", sempre com texto) e a saída **"Responder no {canal} (abre em outra aba)"** seguida de **"Já fiz"**; o ERP não responde pelo lojista (teste: Vitest; integração do "Já fiz").
16. **Dado** qualquer ocorrência com valor (reembolso, estorno, devolução de tarifa), **quando** é gravada, **então** **nenhum lançamento financeiro** nasce aqui; a tela diz "O efeito no dinheiro aparece no próximo repasse" (teste: integração conferindo que não há título, baixa nem movimento).
17. **Dado** uma tarefa, **quando** a pessoa a conclui ("Marcar como recebida", "Marcar como resolvida", "Já fiz"), **então** ficam gravados quem e quando; concluir a tarefa **não** movimenta estoque, não emite nem cancela nota (teste: integração).
18. **Dado** ocorrência nova ou perto do prazo, **quando** acontece, **então** sai `ChannelOrderNeedsAction` e o aviso agrupado vai a quem tem a permissão da ação; o texto do aviso não traz nome nem dado do comprador (teste: integração dos avisos).

### Segurança
19. **[Segurança]** **Dado** as rotas de ocorrências e tarefas, **quando** recebem o id de pedido, ocorrência ou conta de **outra conta** ou de **outra empresa**, **então** respondem 404 igual ao de id inexistente; concluir tarefa exige `marketplaces.edit`; a tarefa "Cancelar ou devolver a nota" **só é vista e só é concluída por quem tem `fiscal.approve`** (revisão §7), na tela, na API e na Minha pauta; quem não tem vê "Há uma nota a cancelar ou devolver: avise quem cuida do fiscal" sem as ações (teste: integração de IDOR com dois tenants e duas contas; resposta nos dois perfis).
20. **[Segurança]** **Dado** o que o canal devolve, **quando** é lido, **então** é não confiável: o cancelamento só vale depois da **reconsulta** com a credencial da conta dona (nunca pelo corpo do aviso); valor negativo, tipo desconhecido, id fora do tamanho e pedido de outro vendedor são descartados com registro; um aviso forjado de cancelamento não cancela nada; os links "… no {canal}" saem do modelo de endereço do conector, só `https` e no endereço do canal (teste: aviso forjado com pedido não cancelado no canal; respostas malformadas).
21. **[Segurança]** **Dado** qualquer caminho desta história, **quando** roda, **então** o módulo **nunca** cancela nota, emite nota de devolução, dá entrada em estoque por devolução, estorna baixa de título nem lança despesa ou reembolso sozinho: esses efeitos são sempre de pessoa, com a confirmação do módulo dono; os únicos efeitos automáticos são soltar a reserva e, antes da nota, cancelar o pedido e estornar a venda do que o canal já cancelou (teste: integração percorrendo os estados e conferindo o que não foi tocado).

### Telas, ajuda e acessibilidade
22. **Dado** a aba **Ocorrências** do pedido e a lista `/app/canais/ocorrencias` (filtros "Abertas", "Aguardando você", "Resolvidas"), **quando** abro, **então** cada linha mostra o tipo, a situação, o prazo, o valor e a saída; estados de carregando (esqueleto), vazio ("Nenhuma ocorrência aberta.") e erro ("Não foi possível carregar as ocorrências", com "Tentar de novo"); a 400 px vira cartão com prazo e situação no topo; `Ajuda/canais-ocorrencias.md` escrita e `Ajuda/canais-pedido.md` atualizada no mesmo commit, com `<Dica>` em "Ocorrência" e em "Cancelar ou devolver a nota"; resolvida a tarefa, o próximo passo oferecido é "Ver repasses" (quando houver valor) ou "Voltar para a fila" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O canal é a verdade do cancelamento;** o aviso só dispara a reconsulta.
- **Antes da nota, o cancelamento é automático; depois, é tarefa.** A fronteira é a nota autorizada, não o estado do envio.
- **A tarefa da nota é de quem tem `fiscal.approve`** e diz até quando dá para cancelar; o prazo é do Fiscal.
- **O pedido de venda nunca é editado** por cancelamento parcial.
- **Dinheiro não se move aqui.** Reembolso, estorno e devolução de tarifa chegam como linha do repasse (MKT-00m1 e 00m2).
- **Caminho próprio no Vendas, neutro (A-5):** `IExternallyPaidOrders.CancelFromSourceAsync(orderId, reason)` devolve `Cancelled` ou `NeedsInvoiceAction`; só vale para pedido pago fora, e não reaproveita a rota de cancelamento de pessoa.
- **Estoque de devolução é de pessoa.** Esta história aponta a tarefa; a entrada é da MKT-00k2.
- **Toda saída que acontece no canal segue o mesmo padrão (U-10):** abre em outra aba, depois "Já fiz", e a reconsulta confere.
- **Jobs com `tenantId`**, fila `channels`. **Migration só aditiva.**

## O que muda
- **Tabela (schema `marketplaces`):** `channel_order_incidents` (02 §2.4), mais `respond_by` (timestamptz null) e `reason_code` (texto curto null); colunas `cancelled_at` e `cancel_origin` no espelho; marca de "Já fiz" (quem e quando) nas tarefas e nos alertas.
- **Contratos:** `Sales.Contracts.IExternallyPaidOrders.CancelFromSourceAsync` (novo, com o resultado `Cancelled` ou `NeedsInvoiceAction`); consumidos: `IOutgoingInvoices` (inclusive o prazo de cancelamento da nota, aditivo no contrato do Fiscal) e `IChannelReceivables.CancelAsync` (MKT-00l).
- **Eventos consumidos:** `OrderCancelled`, `InvoiceCancelled`. **Publicados:** `ChannelOrderNeedsAction`.
- **Endpoints (`/api/v1/marketplaces`):** lista e detalhe de ocorrências, concluir tarefa, "Já fiz".
- **Permissões:** `marketplaces.view` (ver), `marketplaces.edit` (concluir tarefa, "Já fiz"); a tarefa da nota exige `fiscal.approve` para ver e para concluir; as ações fiscais continuam no Fiscal.
- **Front:** aba Ocorrências do pedido, lista de ocorrências, avisos; OpenAPI e cliente gerado.

## Telas e estados
- **Ocorrências** (`/app/canais/ocorrencias`) e **aba Ocorrências** de `/app/loja/pedidos/$id`, conforme telas §9: o que o sistema fez sozinho ("Cancelado pelo comprador no canal. Reserva liberada.") e o que a pessoa faz ("Cancelar a nota", com o prazo; "Emitir nota de devolução"; "Receber a devolução"; "Responder no {canal} (abre em outra aba)" e "Já fiz").
- **Minha pauta:** "Cancelar ou devolver a nota" (só para `fiscal.approve`, com o prazo) e reclamação perto do prazo (para o dono).

## Plano de testes
- **Unidade:** decisão do cancelamento por estado do pedido e da nota; texto e ação da tarefa pelo prazo; mapa de ocorrência para tarefa.
- **Integração (Testcontainers, conector de teste), `ChannelCancellationTests` e `ChannelIncidentTests`:** só espelho; `Open`; `Paid` sem nota; centro do canal; título já baixado; nota autorizada; prazo dentro e vencido; nota em processamento; nota cancelada depois; repetição e concorrência; parcial; cancelado no ERP e "Já fiz"; ocorrências (cada tipo); tarefa concluída; IDOR; tarefa da nota sem `fiscal.approve`; aviso forjado; nenhum efeito fiscal, financeiro ou de estoque indevido.
- **Regressão:** caso "cancelamento de hoje" na varredura única da MKT-00a.
- **Vitest:** aba e lista de Ocorrências, prazo em destaque, padrão "abre em outra aba" e "Já fiz", estados e 400 px.

## Fora do escopo
- Ler reclamações e devoluções do Mercado Livre: **MKT-01i**.
- Devolução de venda fora do caixa, com a entrada no estoque: **MKT-00k2** (M4).
- Linha de estorno e conferência no repasse: **MKT-00m1** e **MKT-00m2**.
- Cancelar a nota e emitir nota de devolução (Fiscal, FIS-03b).
- Cancelar venda e responder reclamação no canal pelo ERP.
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (revisão §2.2): tamanho e a devolução.** A MKT-00k foi dividida em 00k1 (esta, M2) e 00k2 (devolução de venda fora do caixa, M, M4): a devolução só existia para o caixa.
- **Fechado (revisão §7): permissão da tarefa da nota.** `fiscal.approve`, para ver e para concluir.
- **Fechado (U-10): tarefa da nota e saídas no canal.** Mostra até quando dá para cancelar; padrão "… no {canal} (abre em outra aba)" e "Já fiz".
- **Fechado (U-10): "Cancelar no canal" pela API** (telas §17, item 8). Fora; o ERP abre o pedido no canal em outra aba.
- **Fechado (A-6): pedido do centro do canal cancelado.** Estorna venda e título, sem movimento de estoque.
- **Estorno automático só até a separação (decisão do PO interino na revisão de segurança do PR #439, a confirmar com o John).** O cancelamento vindo do canal estorna sozinho só até `Picked` (`Draft`, `Open`, `AwaitingPayment`, `Paid`, `Picked`). Em `Shipped` ou `Delivered`, o Vendas devolve `NeedsReturn`: só sai o que ainda for reserva, e nasce a tarefa "Confirmar cancelamento / receber a devolução". O estorno da venda (e a entrada no estoque, uma vez só, pelo estorno) acontece só com o clique "Confirmar cancelamento" da pessoa, que precisa de `marketplaces.edit` e `sales.edit`; o título contra o canal cai depois do estorno. Pedido **devolvido** no canal (`Returned`) depois de pago segue o mesmo fluxo, com "Devolvido no canal: confira a devolução", e o título não é cancelado antes do estorno. Substitui a premissa anterior (estorno automático até a entrega).
- **De onde vem o prazo de cancelamento da nota.** Premissa: o Fiscal o expõe no contrato da nota (o prazo legal depende do tipo de nota e da UF); o módulo de canais só mostra.
- **Prazo e motivo da ocorrência.** As telas (§9) mostram os dois; o modelo (02 §2.4) não tem as colunas. Premissa: `respond_by` e `reason_code` (código, nunca o texto do comprador).
- **Cancelamento depois da nota (decisão 5 de duvidas.md).** Premissa: vira tarefa, sem estorno automático.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3), como MKT-00k, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): MKT-00k dividida em 00k1 (esta, M2) e 00k2 (devolução de venda fora do caixa, M4); a tarefa da nota mostra até quando dá para cancelar e segue o padrão "… no {canal} (abre em outra aba)" e "Já fiz" (U-10); tarefa da nota só para `fiscal.approve` (revisão §7); contrato neutro do Vendas (A-5); pedido do centro do canal sem movimento de estoque (A-6); retrato trocado por um caso na varredura única da MKT-00a (A-13); dependências com os ids novos. | Claude |
| 09/12/2026 | 1.0 | Implementada. Contrato neutro `IExternallyPaidOrders.CancelFromSourceAsync` (Vendas: cancela até a entrega sem nota ativa, estorna a venda com `CapturedRefundedOutside`, libera a reserva, linha do tempo "cancel_source" com o autor "Integração {canal} (conta {apelido})"; nota autorizada, em processamento ou em contingência devolve `NeedsInvoiceAction`). `ChannelOrderCancellation` na reconsulta (CA 3 a 9), `ChannelIncidentRecorder` (CA 13, 14, 18, 20), `ChannelIncidentService` e as rotas `/marketplaces/incidents` e `/orders/{id}/incidents` (CA 8, 15, 17, 19, 22), consumidores de `OrderCancelled` (CA 12) e `InvoiceCancelled` (CA 9), fonte da Minha pauta (`marketplaces.invoice_tasks`, `marketplaces.claims_due`), tabela `marketplaces.channel_order_incidents` e colunas `cancelled_at`/`cancel_origin` no espelho (migration aditiva). Telas: Canais de venda → Ocorrências, aba Ocorrências do pedido, estado "Cancelado no canal" na lista de pedidos; ajuda nova e atualizada. **Desvios:** (1) o PR inclui a MKT-00j2 (#435), da qual depende, até ela entrar na main; (2) CA 1: o caso da varredura confere os consumidores, a ausência de ocorrências e de tarefas e que o cancelamento da fonte não alcança pedido que não é de fonte externa; o cancelamento pelo backoffice, pela API de integração e no caixa fica coberto pelas suítes de sempre, sem alteração; (3) as tarefas "Cancelar ou devolver a nota", "Cancelamento parcial no canal" e "Cancelar no canal" são pendências do espelho (com "Já fiz" das Pendências); "Receber a devolução" e "Responder no canal" ficam na linha da ocorrência; (4) a pendência "Cancelado no canal" (MKT-00j1) deixa de nascer: sem nota o pedido é cancelado sozinho e o membro do carrinho cancelado vira "Cancelamento parcial no canal"; o título da pendência de título baixado passa a "Repasse a acertar"; (5) "Ver repasses" leva a Contas a receber até a tela de repasses (MKT-00m1); (6) a nota cancelada por pessoa enfileira a reconsulta, mas se já houver uma reconsulta agendada para depois (nota em processamento), vale a agendada (até 15 min). | Claude |
| 09/12/2026 | 1.1 | Revisão de segurança do PR #439. **A1/A2:** estorno automático só até `Picked`; `Shipped`, `Delivered` e `Returned` depois de pago viram a tarefa "Confirmar cancelamento / receber a devolução" (`ConfirmCancellation`), com a ação "Confirmar cancelamento" (rota `POST /marketplaces/incidents/tasks/{id}/confirm-cancel`, `marketplaces.edit` + `sales.edit`, com limite de taxa); o contrato ganha `ExternallyPaidCancel.ConfirmedBy` e o desfecho `NeedsReturn`; o título só é cancelado depois do estorno. **M1:** a parcial abre só quando a ocorrência nasce ou passa a ter valor, nunca com o pedido de venda cancelado, e a decidida por pessoa não volta; o título já cancelado não é pedido de novo. **M2:** a nota cancelada no Fiscal sempre traz a releitura (antecipa a agendada) quando o espelho está cancelado e o pedido de venda não. **M3:** falha ao tirar a nota do caminho relê a nota (em processamento reagenda; autorizada vira tarefa). **B1:** a pendência da nota é mascarada no detalhe do pedido do canal e nas tarifas. **B2:** aviso e Minha pauta da nota para quem tem `fiscal.approve` e `marketplaces.view`. **B3:** concluir passa pela conta liberada, conectada e importando, com limite de taxa. **B4:** origem desconhecida vira nula; `cancelled_at` e a abertura da ocorrência não ficam antes do pedido, nem o prazo e o fechamento antes da abertura. **B5:** Ocorrências paginadas no banco e notas em lote (`IOutgoingInvoices.ForSalesOrdersAsync`); a ordem passa a prazo de resposta e depois a mais recente. **Desvio:** o caso da M3 (a emissão vence a corrida entre a leitura e a liberação da nota) não tem teste de integração próprio, por depender de intercalar duas transações; a releitura da nota é a mesma do CA 9. | Claude |
