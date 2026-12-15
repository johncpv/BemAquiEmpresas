# MKT-00i2 — Pedido pago fora: entrega, frete e reserva do disponível

| Campo | Valor |
|---|---|
| ID | MKT-00i2 |
| Título | O pedido pago fora passa a entrar **sempre**, reservando o que houver e marcando a falta; ganha frete, endereço de entrega, prazo de despacho e forma de envio; pode nascer sem reserva e sem baixa quando a mercadoria não sai do estoque da empresa; e o job que expira reservas passa a ignorá-lo |
| Tamanho | M |
| Entrega | M2 — Pedidos e resultado previsto |
| Status | Done (08/12/2026; prazos de LGPD do M2 confirmados pelo PO em 08/12/2026, ADR 0037, adendo S-7) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, A-5, A-6 e U-3 · [Plano](../integracoes/marketplaces/00-plano.md) §1.3 (lacunas 3, 4 e 5), §2.2 (princípios 3 e 4) e §5 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §4, §5.2, §5.3 e §10 (pontos 5 e 12) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §8 · [telas](../integracoes/marketplaces/04-telas.md) §7.1 e §8 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §8 · [duvidas](../integracoes/marketplaces/duvidas.md) D-07, D-15 · [VND-02a](VND-02a-pedido-de-venda-nucleo.md) · VND-02b-1 · ADR 0023 |
| Dependências | MKT-000, MKT-00i1 (o contrato e o pedido pago fora), VND-02b-1 (coluna `shipping_method` e os estados `Picked`, `Shipped` e `Delivered`) |
| Bloqueia | MKT-00j1, MKT-00j2, MKT-00k2, MKT-00o |
| Repositórios | ERP |
| Ordem | 2 do M2 |

> **Só acréscimo, e sem nome de canal.** Aditivo no `Sales` e no `Inventory`. O `ReserveAsync` de hoje continua tudo ou nada para todos os chamadores de hoje.

## User story
Como **dono ou auxiliar de uma loja que vende em marketplace**, quero **que o pedido pago lá entre no sistema mesmo quando falta peça, segurando o que houver, e traga o frete, o endereço e o prazo para despachar**, para **nunca perder um pedido já vendido, saber na hora o que falta e separar sem abrir o site do canal**.

## Contexto (conferido no código em 03/12/2026)
- O pedido **não tem** frete, endereço de entrega, prazo de despacho nem forma de envio (`src/Modules/Sales/BemAqui.Sales.Domain/SalesOrder.cs:19-137`); o total é subtotal menos descontos (`:149-156`); o `CHECK` `ck_orders_totals` cobre só os quatro valores de hoje (`Sales.Infrastructure/SalesOrderConfigurations.cs:18`).
- A venda (VND-01) também **não tem frete**: `SaleIngestionRequest` só tem `ServiceFee` (`Sales.Contracts/SalesContracts.cs:122-141`).
- O job `sales-order-expiry` cancela pedido `Open` com `HoldUntil` vencido (`SalesOrderService.Payments.cs:411-453`).
- `ISalesReservations.ReserveAsync` é tudo ou nada (`Inventory.Contracts/Reservations.cs:90-94` e `:105-108`; `ReservationAllocator.cs:343-418`) e recusa item de kit: quem explode o kit nos componentes é o pedido (`SalesReservationsContract.cs:22-27`).
- A baixa da venda do pedido consome a própria reserva e, sem saldo, **estaciona como falta** em vez de falhar (`Sales.Application/SaleStockConsumer.cs:85-102`). O caixa tem a opção "vender sem saldo" (`pos.sell_without_stock`, `Identity.Contracts/TenantParameters.cs:31-35`), que não é tocada. **Não existe venda sem baixa de estoque** para item com estoque (só item do tipo Serviço fica fora, `SaleStockConsumer.cs:53-55`).
- No domínio do Sales, só o documento do consumidor é `[PersonalData]` (`Sales.Domain/SaleCustomerDocument.cs:20`).
- A MKT-00i1 cria o contrato `IExternallyPaidOrders`, com a reserva de hoje e a falta devolvida como resultado, sem gravar.

## Glossário
- **Reserva do disponível:** reserva, por item, o mínimo entre o pedido e o disponível, e devolve as faltas.
- **Vendido sem saldo:** pedido pago fora que entrou com alguma falta (`sold_without_stock`).
- **Sem movimento de estoque:** pedido cuja mercadoria não sai do estoque da empresa (o centro de distribuição do canal despacha); não reserva e a venda não baixa.
- **Despachar até:** o prazo de despacho informado pela fonte (`ship_by`).

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "reserva e expiração de hoje": o `ReserveAsync` continua tudo ou nada, o job `sales-order-expiry` cancela os mesmos pedidos de hoje, a baixa da venda e o caixa (com e sem "vender sem saldo") não mudam, e o total dos pedidos existentes é o mesmo (teste: caso novo na varredura da MKT-00a, sem retrato próprio; testes da EST-02, da VND-02a e da PDV-05 sem alteração).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram colunas anuláveis ou com padrão em `sales.orders` e na tabela da venda; o `CHECK` de totais ganha `shipping_amount >= 0` sem invalidar linha existente; `shipping_method` é a coluna da VND-02b-1, reusada (teste: migration sobre cópia).

### Reserva do disponível
3. **Dado** `ISalesReservations.ReserveAvailableAsync`, **quando** é chamado, **então** reserva, por item, o mínimo entre o pedido e o disponível, devolve as faltas (pedido, reservado), usa as mesmas travas por item em ordem crescente e a mesma transação do `ReserveAsync`, é idempotente pelo documento e recusa item de kit como o método de hoje (teste: integração do Estoque: parcial, total, zero, repetido).
4. **Dado** saldo suficiente, **quando** importo um pedido pago fora, **então** a reserva cobre todas as linhas no local informado, com o kit explodido nos componentes (teste: integração com kit).
5. **Dado** falta de saldo em alguma linha, **quando** importo, **então** o pedido **é gravado mesmo assim** (D-07), reserva o que houver, marca `sold_without_stock = true` e devolve as faltas por item; a partir desta história o contrato **nunca** devolve `StockShortage` nem `insufficient_stock` (teste: integração).
6. **Dado** dois pedidos pagos fora disputando a última unidade ao mesmo tempo, **quando** importam, **então** os dois entram, um com a reserva e outro com a falta, sem bloqueio mútuo e sem reserva dobrada (teste: integração em paralelo).
7. **Dado** a venda de um pedido com falta, **quando** a baixa roda, **então** vale o comportamento de hoje do consumidor (estaciona como falta e baixa quando houver saldo); a venda não é desfeita (teste: integração).
8. **Dado** um pedido pago fora em `Open` (ainda não pago lá) com `HoldUntil` vencido, **quando** o job `sales-order-expiry` roda, **então** ele o **ignora** (A-6): não cancela, não libera a reserva e não registra tentativa; quem cancela é a fonte (MKT-00k1); pedidos de pessoa e de aplicativo seguem expirando como hoje (teste: integração com os dois tipos no mesmo lote).

### Sem movimento de estoque (A-6)
9. **Dado** `ImportAsync` com a opção "sem movimento de estoque" (a mercadoria é despachada do centro de distribuição do canal, D-15), **quando** importo, **então** o pedido nasce e vira venda **sem reserva e sem baixa**: nenhuma linha em reservas, nenhum movimento, nenhuma falta estacionada, e o disponível do local da empresa não muda; o custo da venda segue o custo médio do item no momento (para a margem), e a tela diz "Enviado pelo canal: não baixa o seu estoque" (teste: integração conferindo saldo, reservas e movimentos antes e depois; margem calculada).
10. **Dado** um pedido sem movimento de estoque, **quando** é cancelado ou devolvido depois, **então** o estorno da venda também **não movimenta estoque** (teste: integração do cancelamento pelo caminho da MKT-00k1 com um chamador de teste).

### Frete, entrega e forma de envio
11. **Dado** frete pago pelo comprador, **quando** importo, **então** `shipping_amount` entra no total do pedido (subtotal − descontos + frete), fica fora da base de desconto e da conta do mínimo, e a venda leva o mesmo valor em campo próprio de frete, de modo que o pagamento "Pago fora" fecha com o total; na receita por canal o frete aparece à parte da mercadoria (teste: unidade dos totais; integração).
12. **Dado** endereço de entrega, prazo de despacho e forma de envio, **quando** importo, **então** ficam no pedido (`ship_to_*`, `ship_by`, `shipping_method`); o endereço é **cópia no documento** e não altera o cadastro do cliente (teste: integração conferindo o terceiro antes e depois).
13. **Dado** `UpdateDeliveryAsync` (a fonte mudou o endereço ou o prazo, ou uma pessoa corrigiu o endereço pela MKT-00o), **quando** é chamado antes de `Shipped`, **então** atualiza só os campos de entrega, grava na linha do tempo quem mudou (sistema ou pessoa) sem o endereço no texto e é auditado com os valores mascarados; depois de `Shipped`, responde 409 `order_already_shipped` (teste: integração nos dois momentos).

### Segurança
14. **[Segurança]** **Dado** o endereço de entrega, **quando** é gravado e lido, **então** as colunas `ship_to_*` são `[PersonalData]` (mascaradas na auditoria), **não** entram em `OrderCreated`, `OrderConfirmed`, `OrderPaid`, `OrderCancelled`, em webhook de saída, em notificação nem em log; nas respostas da API e da tela saem **mascaradas** (só cidade e UF) para todos até a MKT-00o trazer as permissões (teste: retrato do contrato dos eventos; canário no log; resposta da API).
15. **[Segurança]** **Dado** o que o chamador passa (que veio de fora), **quando** importo ou atualizo a entrega, **então** é validado como não confiável: frete não negativo e com 2 casas, UF e CEP no formato, código do município com 7 dígitos, textos cortados no tamanho da coluna e sem HTML, prazo de despacho dentro de uma faixa plausível, local existente e ativo na empresa (senão a operação é recusada com erro de validação, sem gravar nada) (teste: integração com entradas malformadas).
16. **[Segurança]** **Dado** as opções "sem movimento de estoque" e a reserva do disponível, **quando** os testes de arquitetura rodam, **então** só são alcançáveis pelo contrato `IExternallyPaidOrders` (nenhuma rota HTTP, nenhum campo de corpo de requisição as liga) e o caixa, o backoffice e a API de integração não conseguem criar venda sem baixa nem pedido com falta; pedido de outra empresa responde 404 igual ao inexistente (teste: arquitetura; integração de IDOR).

### Telas, estados e ajuda
17. **Dado** a lista e o detalhe do pedido, **quando** abro, **então** vejo a coluna e o destaque "Despachar até" (faixa vermelha com "Atrasado", âmbar com "Vence hoje", sempre com texto), o bloco **Envio** com frete, forma de envio e cidade e UF, o selo "Vendido sem saldo" com as faltas por produto e, quando for o caso, "Enviado pelo canal: não baixa o seu estoque"; estados de carregando (esqueleto), vazio ("Sem frete" e "A fonte não informou o endereço de entrega") e erro por bloco com "Tentar de novo"; a 400 px a lista segue em cartões com "Despachar até" no topo; `Ajuda/loja-pedidos.md` e `Ajuda/loja-pedido.md` atualizadas no mesmo commit, com `<Dica>` em "Vendido sem saldo" e "Despachar até"; no pedido com falta, o próximo passo oferecido é "Ver o que falta" (leva às pendências do canal, MKT-00j2) e, sem falta, "Separar" (teste: Vitest; integração da listagem; cobertura de ajuda).

## Regras de negócio e técnicas
- **Nunca recusa por saldo.** O pedido já foi vendido; a falta vira marca e lista de faltas para o chamador.
- **`ReserveAsync` não muda.** O modo novo é outro método, alcançável só pelo pedido pago fora.
- **O job de expiração ignora pedido pago fora (A-6).** O prazo dele é da fonte, não do ERP.
- **Sem movimento de estoque é decisão do chamador, por pedido,** nunca de tela nem de corpo de requisição. É o que permite o pedido despachado pelo centro do canal virar venda e título sem tirar do estoque da empresa o que nunca saiu de lá.
- **Frete é valor do pedido e da venda**, em campo próprio, nunca somado ao preço da linha.
- **Sem dado pessoal em evento.** O endereço fica no documento e só no documento.
- **Migration só aditiva.**

## O que muda
- **Colunas (aditivas) em `sales.orders`:** `shipping_amount` (`numeric(18,2)`, padrão 0), `ship_to_name`, `ship_to_zip`, `ship_to_street`, `ship_to_number`, `ship_to_complement`, `ship_to_district`, `ship_to_city`, `ship_to_ibge`, `ship_to_state`, `ship_to_notes` (todas null e `[PersonalData]`), `ship_by` (timestamptz null), `sold_without_stock` (bool, padrão `false`), `stock_handling` (texto null; nulo é o comportamento de hoje). `shipping_method` é da VND-02b-1.
- **Na venda:** valor de frete (`numeric(18,2)`, padrão 0) e a marca de sem movimento de estoque.
- **Contratos:** `Inventory.Contracts.ISalesReservations.ReserveAvailableAsync`; `Sales.Contracts.IExternallyPaidOrders` ganha `UpdateDeliveryAsync` e os campos de entrega, frete e `StockHandling` em `ExternallyPaidOrderImport`; a resposta passa a trazer as faltas.
- **Aplicação:** `SaleStockConsumer` pula a venda sem movimento de estoque; `sales-order-expiry` pula pedido pago fora.
- **Eventos:** os mesmos de hoje, com os mesmos campos.
- **Permissões:** nenhuma nova.
- **Front:** bloco Envio, "Despachar até", selos; OpenAPI e cliente gerado.

## Telas e estados
- **Pedidos** (`/app/loja/pedidos?canal=`): coluna "Despachar até"; selo "Vendido sem saldo".
- **Pedido** (`/app/loja/pedidos/$id`): bloco Envio com frete, forma de envio, "Despachar até" e cidade e UF; faltas por produto; "Enviado pelo canal: não baixa o seu estoque".

## Plano de testes
- **Unidade:** totais com frete; marca de saldo; decisão do job de expiração; decisão de baixa por `stock_handling`.
- **Estoque, `ReserveAvailableTests`:** parcial, total, zero, idempotente, concorrência, kit recusado, `ReserveAsync` inalterado.
- **Integração (Testcontainers), `ExternallyPaidOrderDeliveryTests`:** importar com e sem saldo; concorrência na última unidade; baixa com falta; expiração que ignora; sem movimento de estoque (importar, cancelar); frete no pedido e na venda; endereço e prazo; `UpdateDeliveryAsync` antes e depois do despacho; entradas malformadas; IDOR; canário de endereço em evento e log.
- **Regressão:** caso "reserva e expiração de hoje" na varredura única da MKT-00a; testes da EST-02, VND-02a e PDV-05.
- **Arquitetura:** alcance das opções novas só pelo contrato.
- **Vitest:** bloco Envio, "Despachar até", selos, estados e 400 px.

## Fora do escopo
- O contrato, a origem, o preço e o pagamento: **MKT-00i1**.
- As pendências "Vendido sem saldo" com as saídas ("Ajustar estoque", "Comprar"): **MKT-00j2**.
- Ver o endereço completo, corrigi-lo pela tela e eliminá-lo: **MKT-00o**.
- `Picked`, `Shipped`, `Delivered` e o rastreio: VND-02b-1. Etiqueta: **MKT-01g**.
- Frete na nota: VND-02b-3.
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (A-6): pedido `Open` e o job de expiração.** O job ignora pedido pago fora; só a fonte cancela.
- **Fechado (A-6) [PO]: pedido do centro do canal (D-15).** Vira venda e título, sem baixa de estoque; o Vendas ganha aqui a venda sem movimento de estoque. Aguarda a confirmação do PO em duvidas.md.
- **Fechado (revisão §2.2): onde entra a reserva "o que houver" (02 §10, ponto 5; D-07).** Aqui, com `ReserveAvailableAsync`.
- **Fechado (revisão §2.2): `shipping_method`.** É da VND-02b-1, pré-requisito do M2; esta história a reusa.
- **Frete na venda.** A venda só tem taxa de serviço. Premissa: campo próprio de frete na venda, mostrado à parte na receita por canal. Precisa da contadora: frete cobrado do comprador entra ou não na receita. Não está em duvidas.md.
- **Custo da venda sem movimento de estoque.** Premissa: custo médio do item no momento da venda, para a margem (A-8). Alternativa: custo informado na remessa ao centro do canal, que o ERP ainda não controla.
- **Estoque que a empresa mandou ao centro do canal.** Fora: o ERP não controla esse saldo nesta fase (D-15); a remessa é uma saída comum feita por pessoa.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3), como parte da MKT-00i, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): MKT-00i dividida em 00i1 e 00i2 (esta); entrega passa a M2 e depende da VND-02b-1; o job que expira reservas ignora o pedido pago fora e o pedido do centro do canal vira venda sem baixa de estoque (A-6); contrato neutro, sem nome de canal (A-5); correção do endereço por pessoa prevista para a MKT-00o (U-3); retrato trocado por um caso na varredura única da MKT-00a (A-13). | Claude |
| 08/12/2026 | 1.0 | Implementada com chamador de teste. `ReserveAvailableAsync` reserva o que houver (travas por item em ordem); a falta não desfaz a importação: o pedido entra com "Vendido sem saldo" e a lista do que falta. Venda sem baixa (`StockHandling = NoMovement`): sem reserva, sem baixa, custo da venda = custo médio do item no momento e sem rascunho fiscal automático (e a emissão pelo ERP não vale para pedido de marketplace até a MKT-00p, que traz o intermediador: a nota é informada por fora). Frete no pedido, na venda, na receita (Net) e na nota (vFrete), fechando os CAs 27 e 29 da VND-02b-2. Endereço com cidade/UF visíveis e o resto mascarado para todos (ver completo é da MKT-00o); `UpdateDeliveryAsync` corrige endereço, prazo e forma até o envio (409 `order_already_shipped` depois). Prazo de despacho aceito de 30 dias atrás a 120 à frente; o hash da idempotência cobre frete, forma de envio e tratamento de estoque, não o endereço nem o prazo. Provedor LGPD do Vendas: exporta o endereço e o anula em pedido encerrado (entregue ou cancelado). O job de expiração já ignorava o pedido pago fora desde a MKT-00i1; agora tem teste. "Ver o que falta" leva às faltas no bloco Envio até a MKT-00j2. Pendente com a contadora: frete dentro da receita. | Claude |
| 08/12/2026 | 1.1 | Revisão de segurança. **A1:** a baixa da venda do pedido pago fora segue a do caixa: sai o reservado e o disponível, o resto vira falta aberta no Estoque (Divergências) e, com "Aplicar baixa", a venda fica baixada e "Separar" libera. **M1:** o pedido enviado pelo canal (sem movimento) fica em Paid; a transição Paid → Shipped/Delivered vinda do canal é da **MKT-00k**; até lá, sem "Despachar até", "Atrasado" nem faixa de parado (back e front), a entrega só muda até 30 dias do pagamento (409 `order_delivery_closed`) e, na LGPD, conta como encerrado 90 dias depois do pagamento. **M2 (confirmado pelo PO em 08/12/2026; ADR 0037, adendo S-7):** na LGPD, também encerrado o pedido enviado há mais de 90 dias e o parado em pago/separado/faturado há mais de 180. **M2b:** entrega igual à gravada não grava nada; a linha do tempo registra só o que mudou. **M3:** a entrega é validada só no pedido novo (a reentrega não); prazo vencido é aceito e aparece atrasado. **Baixos:** forma de envio fora do hash (B1); `[PersonalData]` e ToString sem endereço nos records (B2); exportação LGPD com cidade, UF e IBGE (B3); "Frete acima do valor dos itens" só marca (B4); IBGE da mesma UF (B5); modalidade do frete recalculada pela forma de envio ao salvar a nota e vFrete com modalidade 9 recusado (B6); grupo de entrega da NF-e fica para a MKT-00p (B7); custo médio zero deixa a venda "Sem custo", fora da margem (B8); `MarkSoldWithoutStock` (B9); a mudança de entrega exige fonte e conta além da chave (B10). | Claude |
