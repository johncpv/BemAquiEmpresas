# MKT-00n — Resultado do canal: quanto sobra em cada pedido, produto e conta

| Campo | Valor |
|---|---|
| ID | MKT-00n |
| Título | A visão geral de Canais de venda abre com "Este mês no Mercado Livre: vendeu R$ X, sobrou R$ Y (Z%)", e a tela Resultado do canal mostra quanto sobrou por pedido, por produto e por conta: a margem da venda, que o Vendas calcula, menos as tarifas do canal e o imposto; "previsto" desde o pedido importado e "realizado" quando os repasses são importados |
| Tamanho | M |
| Status | Em revisão (implementada em 09/12/2026, PR aberto; premissas de duvidas.md valem como decisão do PO desde 05/12/2026) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §4 (A-8, A-9, A-13), §5 (U-4, U-5, U-6), §6 e §7 · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §2.3, §5 (Resultado do canal) e §8.1 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4, §6 e §7 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §12 e §13 · [telas](../integracoes/marketplaces/04-telas.md) §8, §11 e §17 (itens 11 e 12) · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §10 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §2 · [dúvidas](../integracoes/marketplaces/duvidas.md) D-14 · P-17 · stories VND-01, PDV-07, FIN-08 |
| Dependências | MKT-000 (preparação) · MKT-00l (tarifas esperadas) · MKT-00j1 (pedido importado) · MKT-00i1 (pedido pago fora, no Vendas) · MKT-00a (varredura "módulo desligado, nada muda"). O "realizado" aparece com a MKT-00m1; o imposto da nota, com a MKT-00p e a VND-02b-2 |
| Bloqueia | MKT-01z |
| Repositórios | ERP |
| Ordem / Marco | Entrega M2 — Pedidos e resultado previsto (vai a produção só com o "previsto") |

> **Texto de tela.** **Resultado do canal** (nunca "DRE do canal" nem "lucro"), **Previsto**, **Realizado**, **"62% já confirmado pelo repasse"** (no lugar de "cobertura"), **"Repasse ainda não conferido"**, **"Imposto estimado"** e **"Sem imposto: falta a nota"** (revisão §6). **Tarifas do canal** incluem a comissão: a fórmula mostra "− tarifas do canal (comissão, tarifa fixa, frete…)". É uma visão gerencial: não substitui nem altera o DRE.

## User story
Como **dono ou gerente**, quero **abrir o sistema e ver quanto vendi e quanto sobrou no canal neste mês, e descer até o pedido e o produto**, para **decidir preço, canal e produto pelo que sobra, e não pelo que fatura**.

## Contexto (conferido no código em 03/12/2026)
- **O DRE é só por conta e mês.** `DreService.LedgerAsync` soma receita, títulos a pagar, lançamentos bancários e encargos das baixas (`DreService.cs:132-168`). A receita das vendas chega com o canal (`SalesRevenueLine.Channel`, `Sales.Contracts/SalesContracts.cs:289`), mas o DRE a agrupa só por data (`SalesRevenueSource.cs:27`). Não há visão por canal, por produto nem por pedido.
- **A receita de venda é reconhecida na data de negócio da venda** (`ISalesRevenue`, `SalesContracts.cs:292-296`). É a regra que vale (A-9); a D-14 dizia "pela data da nota" e foi corrigida.
- **A margem de uma venda já tem dono: o Vendas.** A retaguarda calcula custo = soma de `UnitCost × Quantity` das linhas, e venda com linha de estoque sem custo **fica sem margem** (`SaleBackofficeService.cs:259-263`). Custo e margem só saem com `sales.view_cost` (`ModuleCatalog.cs:114`; `SaleBackofficeModels.cs:23`). O `UnitCost` é o custo da baixa de estoque (`SaleStockConsumer.cs:116` e `:326-331`). Hoje esse cálculo **não é contrato**: só a tela do Vendas o usa.
- **A margem de projeto** tem regra própria no Painel (`Dashboard.Application/ProjectResultRules.cs:80-91`): margem % com 1 casa, nula quando a receita é zero. É o arredondamento a seguir, e é a segunda fórmula de margem do sistema. **Não entra uma terceira** (A-8).
- **O imposto da nota sai no evento** `InvoiceAuthorized.Taxes`, sem o DIFAL (`Fiscal.Contracts/OutgoingInvoiceContracts.cs:14-25`; `OutgoingInvoiceEffects.cs:108-110`). O evento não tem `SaleId` hoje: entra com a VND-02b-2. Na entrega M2 **não há nota do pedido do canal**.
- O espelho `channel_orders` guarda `fees_expected` e `fees_final`; as linhas guardam `unit_price`, `list_price`, `minimum_price` e `sale_fee` (modelo §2.4).

## Glossário
- **Margem da venda:** receita líquida da venda menos o custo da baixa de estoque, **calculada pelo Vendas**.
- **Sobrou:** margem da venda − tarifas do canal − imposto. É o que este módulo acrescenta.
- **Previsto:** com as tarifas esperadas (`Expected`). **Realizado:** com as tarifas finais de um repasse importado (MKT-00m1).
- **Imposto estimado:** percentual informado pelo dono, aplicado à receita do pedido, enquanto não há nota do sistema.
- **Sem imposto: falta a nota:** não há nota do sistema nem percentual informado; o imposto não entra na conta.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: o DRE, o Painel, a retaguarda de vendas (com margem) e o resultado por projeto dão o mesmo resultado, e nenhuma fonte nova entra no DRE nem no Painel (teste: caso acrescentado à varredura da MKT-00a; A-13).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram colunas anuláveis em `marketplaces.channel_orders` (`tax_amount`, `tax_source`, `tax_invoice_id`) e o parâmetro do percentual de imposto na conta do canal; nenhum dado muda (teste: migration sobre cópia).

### Uma fórmula só (A-8)
3. **Dado** o contrato novo de leitura em `Sales.Contracts`, **quando** o módulo pede a margem de uma lista de vendas, **então** o Vendas devolve, por venda, receita líquida, custo, margem e a marca "sem custo", calculados **pelo mesmo código** que a retaguarda de vendas usa (o cálculo de `SaleBackofficeService` passa a ter um dono só e a tela o chama); a margem da venda no Resultado do canal é **igual** à da retaguarda de vendas, centavo a centavo (teste: integração de batimento entre as duas telas; unidade do cálculo único).
4. **Dado** o módulo `Marketplaces`, **quando** a varredura de arquitetura roda, **então** ele não multiplica custo por quantidade nem soma linha de venda: só subtrai tarifas e imposto da margem que o Vendas devolve (teste de arquitetura: o serviço de resultado não lê linha de venda nem custo unitário).
5. **Dado** um pedido do canal que virou venda, **quando** abro o resultado dele, **então** vejo **receita − custo − tarifas do canal (comissão, tarifa fixa, frete…) − imposto = sobrou**, em R$ e em %, com as tarifas abertas por tipo neutro ao expandir; a % é sobra ÷ receita, com 1 casa, e "—" quando a receita é zero (teste: unidade da composição; integração).
6. **Dado** uma venda com linha de estoque sem custo, **quando** o Vendas a marca "sem custo", **então** o pedido fica **sem margem** ("Sem custo", com "Ver o produto") e os totais dizem "N pedidos sem custo fora da conta"; nunca aparece margem como se o custo fosse zero (teste: unidade; integração).

### Previsto e realizado
7. **Dado** um pedido importado e pago, ainda sem repasse, **quando** abro, **então** o estado é **"Previsto"** e a conta usa as tarifas esperadas: o resultado existe **desde a entrega de pedidos**, sem esperar o repasse (teste: integração só com as histórias da entrega M2).
8. **Dado** o evento `ChannelPayoutImported` (MKT-00m1), **quando** chega, **então** o pedido passa a **"Realizado"** e a conta usa as tarifas finais; a tela mostra os dois lado a lado quando existem, com a diferença; a confirmação do repasse (MKT-00m2) **não muda** esses números (teste: integração nos dois estados e depois da confirmação).
9. **Dado** um pedido entregue cujo repasse ainda não foi importado ou conferido, **quando** aparece em qualquer visão, **então** leva **"Repasse ainda não conferido"**, com o texto "Usando as tarifas esperadas. Será ajustado quando o repasse chegar." e a ação "Ver repasses" (teste: integração; Vitest).
10. **Dado** o seletor "Previsto / Realizado / Os dois", **quando** escolho, **então** os números mudam de fonte e todo número previsto leva o chip "Previsto"; o padrão é "Os dois" no computador e, a 400 px, realizado quando houver e previsto com chip quando não (teste: Vitest).

### Imposto (U-5)
11. **Dado** a conta do canal com o parâmetro **"Imposto estimado sobre a venda (%)"** preenchido, **quando** um pedido não tem nota autorizada emitida pelo sistema, **então** o imposto do pedido é a receita × o percentual, a linha e a sobra levam o chip **"Imposto estimado"**, com a dica "Percentual informado em {data} por {pessoa}"; o parâmetro exige `marketplaces.edit`, aceita de 0 a um teto da plataforma e é auditado com antes e depois (teste: unidade; integração).
12. **Dado** a conta do canal **sem** o parâmetro e um pedido sem nota do sistema, **quando** abro, **então** a linha do imposto mostra **"Sem imposto: falta a nota"**, a sobra leva o chip e o rodapé "Antes do imposto", e as ações são "Informar o imposto estimado" e, quando a entrega M4 existir, "Emitir nota"; **nenhum imposto aparece como zero** (teste: integração; Vitest).
13. **Dado** a nota do pedido autorizada em produção (a partir da MKT-00p), **quando** o evento chega, **então** o imposto passa a ser a soma dos tributos da nota, como o Fiscal publica, e o chip "Imposto estimado" some; nota cancelada devolve o pedido à regra dos CAs 11 e 12; nota de homologação não conta; o imposto lido do XML que o lojista envia (MKT-00p, U-8) entra com a origem "nota enviada pelo lojista" (teste: integração do consumidor de `InvoiceAuthorized` e `InvoiceCancelled`).

### Visão geral e as três visões
14. **Dado** a **visão geral** de Canais de venda (U-4), **quando** abro com `sales.view_cost`, **então** a primeira coisa na tela é, por conta do canal, **"Este mês no {canal}: vendeu R$ X, sobrou R$ Y (Z%)"**, com o chip "Previsto" enquanto nem tudo é realizado, a frase "N% já confirmado pelo repasse" e o link "Ver o resultado"; sem pedidos no mês: "Ainda não há vendas neste mês"; o nome do canal vem do conector (teste: integração; Vitest).
15. **Dado** as visões **Por pedido**, **Por produto** e **Por conta**, **quando** filtro período e conta, **então** vejo receita, custo, tarifas do canal, imposto, sobra em R$ e % e estado, paginado; na visão por produto, a tarifa que o canal informa por item fica no item e as demais são rateadas pelo valor da linha, com o resto de centavos na maior linha, de modo que a soma dos produtos é igual à dos pedidos; a visão por conta traz "N% já confirmado pelo repasse" e a comparação com o período anterior em texto (teste: unidade do rateio; integração do batimento entre as três).
16. **Dado** o período (A-9), **quando** filtro, **então** o pedido entra pela **data de negócio em que virou venda**; pedido cancelado antes de virar venda não entra; devolução concluída reduz a receita na data dela, como o `ISalesRevenue` (teste: integração com cancelamento e devolução).
17. **Dado** um período fechado, **quando** comparo, **então** a receita do Resultado do canal (todas as contas) é igual à receita do canal `Marketplace` no `ISalesRevenue`; e, depois da MKT-00m2, as tarifas dos repasses confirmados são iguais às despesas lançadas (teste: integração de batimento).
18. **Dado** um tenant sem o módulo `finance`, **quando** abro, **então** a tela mostra receita, custo e tarifas esperadas, com "O repasse exige o Financeiro"; sem o módulo `fiscal`, vale a regra do imposto estimado; nenhuma chamada a contrato de módulo desligado falha (teste: integração nos dois tenants).

### Segurança e isolamento
19. **[Segurança]** **Dado** um usuário com `marketplaces.view` e **sem** `sales.view_cost`, **quando** chama as rotas do resultado ou abre a visão geral, **então** a resposta **não traz** custo, margem, sobra, tarifas nem imposto: só pedidos, unidades e receita, e a tela diz "Os valores de resultado exigem permissão de custo e margem"; a frase do CA 14 vira "Este mês no {canal}: vendeu R$ X"; a exportação segue a mesma regra, coluna por coluna (teste: resposta da API nos dois perfis).
20. **[Segurança]** **Dado** as rotas do resultado, **quando** recebem conta do canal ou produto que não existe no tenant, **então** respondem 404; o período tem teto configurável e a paginação é obrigatória; **nenhuma resposta nem exportação traz dado do comprador**; texto exportado que começa por `=`, `+`, `-` ou `@` é neutralizado; o resultado **só lê**: não grava título, lançamento, preço nem tarifa (teste: integração; varredura dos campos; teste de arquitetura: o serviço não referencia contrato de escrita).

### Alertas, telas, estados e ajuda
21. **Dado** o topo da tela Resultado do canal, **quando** há o que apontar, **então** aparecem no máximo três alertas, em ordem de valor ("12 produtos vendem com sobra abaixo de 5% neste canal", "As tarifas do canal subiram de 11,5% para 13,1% da venda", "Vendido abaixo do mínimo: 4 pedidos"), cada um abrindo a visão filtrada; o limite do alerta é parâmetro (teste: integração; Vitest).
22. **Dado** `/app/canais/resultado`, o bloco "Quanto sobrou" no detalhe do pedido e o cartão da visão geral, **então** há carregando (esqueleto), vazio ("Ainda não há pedidos no período. Depois do primeiro pedido, o resultado aparece aqui.") e erro ("Não foi possível calcular o resultado. Tentar de novo"); o gráfico tem rótulo direto e "Ver como tabela"; a 400 px as tabelas viram cartões e só uma visão aparece por vez; números com `tabular-nums`; `Ajuda/canais-resultado.md` e `Ajuda/canais-visao-geral.md` no mesmo commit, com `<Dica>` em "Previsto × realizado", "Imposto estimado", "Sem imposto: falta a nota" e "Repasse ainda não conferido"; com milhares de pedidos no período, a resposta vem no tempo do padrão do Painel (teste: Vitest; cobertura de ajuda; carga marcada `LoadTest`, fora do CI do PR).

## Regras de negócio e técnicas
- **A margem tem um dono** (A-8): receita, custo e margem vêm do Vendas, num contrato; este módulo só acrescenta tarifas e imposto. Sem terceira fórmula.
- **Sem custo, sem margem**, e custo e margem só com `sales.view_cost` (revisão §7).
- **Receita pela data da venda** (A-9).
- **Imposto tem três estados, e nenhum é zero calado:** da nota, estimado (com chip) ou "Sem imposto: falta a nota".
- **Não entra no DRE.** O batimento do CA 17 garante que as duas visões contam a mesma história.
- **Calculado na leitura**, sem tabela de saldos; o imposto é o único valor copiado, porque chega por evento ou por parâmetro.
- **Rateio por produto é gerencial**, documentado na ajuda. Não gera lançamento.
- **Mão única:** `Marketplaces.Application → Sales.Contracts`, `Fiscal.Contracts`. Ninguém referencia o módulo.

## O que muda
- **Contrato** (`Sales.Contracts`): margem por venda em lote (receita líquida, custo, margem, "sem custo"); o cálculo sai de `SaleBackofficeService` para um ponto único que a retaguarda e o contrato usam.
- **Colunas** (aditivas) em `marketplaces.channel_orders`: `tax_amount`, `tax_source` (`Invoice`, `ExternalXml` ou `Estimated`), `tax_invoice_id`. **Coluna** em `channel_accounts`: `estimated_tax_percent` (`numeric(5,2)` null).
- **Consumidores:** `ChannelPayoutImported`; `InvoiceAuthorized` e `InvoiceCancelled` (com o `SaleId` da VND-02b-2, quando existir).
- **Endpoints** (`/api/v1/marketplaces/results`): resumo do mês (visão geral), por conta, por produto, por pedido, alertas e exportação.
- **Parâmetros:** imposto estimado por conta do canal; limite do alerta; teto do período.
- **Front:** cartão da visão geral, `pages/channels/results`, bloco "Quanto sobrou" no pedido; Recharts com tokens; OpenAPI e cliente gerado.

## Telas e estados
- **Canais de venda → Visão geral** (`/app/canais`): a frase do mês, por conta, no topo.
- **Resultado do canal** (`/app/canais/resultado`), conforme [telas](../integracoes/marketplaces/04-telas.md) §11.
- **Pedido do canal:** "Quanto sobrou", só para quem vê custo e margem.
- **Conta do canal → Parâmetros:** "Imposto estimado sobre a venda (%)".

## Plano de testes
- **Unidade:** cálculo único da margem da venda; composição da sobra; %; rateio por produto; imposto estimado.
- **Integração (Testcontainers):** `ChannelResultTests`: batimento com a retaguarda de vendas, previsto sem repasse, realizado na importação e intocado na confirmação, os três estados do imposto, sem custo, cancelamento e devolução, batimento com `ISalesRevenue`, sem `finance`, sem `fiscal`, sem `view_cost`, IDOR, exportação, frase do mês.
- **Carga:** `[Trait(LoadTest.Trait, LoadTest.Value)]`, milhares de pedidos.
- **Regressão:** o caso na varredura da MKT-00a; `DreTests`, `SaleBackofficeTests` (sem mudança de resultado), `ProjectResultTests`.
- **Arquitetura:** o serviço de resultado só usa contratos de leitura e não calcula margem de venda.
- **Vitest:** frase do mês, visões, seletor, chips, estados, tabela alternativa ao gráfico.

## Fora do escopo
- Quebra do DRE por canal ou por centro de custo: **FIN-11**.
- Simulação de margem **antes** da venda (calculadora): épico futuro.
- Rateio de despesa indireta (embalagem, mão de obra de separação).
- Sugerir ou mudar preço sozinho.
- Margem por canal das vendas do PDV e da loja própria (o contrato do Vendas já serve; a tela é outra história).
- Unificar a margem de projeto com a de venda.
- E2E: **MKT-01z**.

## Pontos em aberto
- **Receita pela data da nota (D-14) × código.** **Decidido pela A-9:** data de negócio da venda; a D-14 foi corrigida.
- **Margem sem imposto pode induzir a erro (telas §17 item 11).** **Decidido pela U-5 [PO]:** imposto estimado por percentual informado, com chip; sem o parâmetro, "Sem imposto: falta a nota".
- **Qual visão no celular (telas §17 item 12).** Premissa mantida: realizado quando houver, previsto com chip quando não.
- **"Sem custo".** **Decidido pela A-8 e pela revisão §7:** vale a regra do Vendas; sem custo não há margem.
- **Quem vê o resultado.** **Decidido pela revisão §7:** `marketplaces.view` e `sales.view_cost`.
- **Quando o resultado vira "realizado".** **Decidido pela U-6:** na importação do repasse.
- **(novo) Onde fica o percentual do imposto estimado [PO].** Premissa: por conta do canal, informado pelo dono. Alternativa: um por empresa.
- **(novo) Base do imposto estimado.** Premissa: a receita do pedido (com o frete repassado). A confirmar com a contadora.
- **Contrato para o imposto por pedido.** Premissa mantida: o valor é copiado do evento e a varredura confere pelo Fiscal; o que faltar é pedido à VND-02b-2.
- **DIFAL fora do imposto.** Premissa mantida: depende da D-03; quando o DIFAL for liberado, ele entra como imposto do pedido.
- **Tributo que não entra no custo** (`IsCost` falso). Premissa mantida: a conta desconta todos os tributos da nota; a confirmar com a contadora.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M5), com o Contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): sobe para a entrega M2 (previsto desde os pedidos; realizado na importação do repasse, U-6); A-8 (o Vendas expõe a margem por venda; aqui só tarifas e imposto, sem terceira fórmula); A-9 (data da venda); U-4 (a visão geral abre com "vendeu R$ X, sobrou R$ Y (Z%)"); U-5 ("Imposto estimado" por percentual informado; "Sem imposto: falta a nota"); `sales.view_cost` e sem custo não há margem; vocabulário §6; caso na varredura da MKT-00a (A-13); ids novos das dependências. | Claude |
| 09/12/2026 | 1.0 | Implementada. Desvios: (1) **realizado sem consumidor de `ChannelPayoutImported`** (o evento ainda não existe): o pedido é "Realizado" quando tem tarifas finais, calculado na leitura, e a MKT-00m1 só precisa gravar as tarifas finais; (2) o canal não informa tarifa por item, então **todas** as tarifas são rateadas pelo valor da linha na visão por produto; (3) o imposto estimado é **calculado na leitura** (não copiado), e só o imposto da nota é gravado no pedido; o valor `Estimated` de `tax_source` fica reservado; (4) além das colunas do CA 2, entram `estimated_tax_percent_at` e `estimated_tax_percent_by` (para a dica "informado em … por …") e o índice de `channel_orders.sale_id`, todos aditivos; (5) a devolução reduz receita e margem na data dela, mas o custo dos itens devolvidos não é estornado aqui (conservador; o Vendas não devolve o custo da devolução no contrato); a devolução fica coberta por teste de unidade, sem integração; (6) os alertas vêm no resumo (`GET /marketplaces/results`), sem rota própria; (7) "Ver repasses" e "Emitir nota" aparecem desabilitados até a MKT-00m1 e a entrega M4; (8) o teste de carga `LoadTest` não foi escrito (fica para a MKT-01z, com o E2E). Contrato novo `ISaleMargins` em `Sales.Contracts`, com o cálculo único em `SaleMarginRules` (a retaguarda de vendas passa a usá-lo). | Claude |
| 09/12/2026 | 1.1 | Revisão de segurança (correções no mesmo PR). **A1:** nota sem tributo (informada por fora, `RegisteredOutside`) não grava imposto; o pedido segue no estimado ou em "Sem imposto: falta a nota". **A2:** `IItemCosts.KnownAverageCostsAsync`: item sem entrada com custo fica sem custo conhecido; a baixa com falta grava `UnitCost` nulo e a venda fica "Sem custo" (no Resultado, na retaguarda e no PDV) até a divergência ser aplicada, que grava o custo real; "Sem custo" passa a ser toda venda com linha de estoque sem custo. **M1:** a composição fecha sobre a receita dos pedidos com custo e tarifas (`composedRevenue`), com a receita de fora à parte (`noCostRevenue`, "dos quais R$ X sem custo, fora da conta"), e os chips "Sem custo" e "Antes do imposto" na frase do mês. **M2:** tarifa não buscada não vale zero: sobra nula, chip "Tarifas a confirmar", `feesToConfirmOrders` no topo e na frase do mês. **M3:** `ISaleMargins` devolve o custo que volta com a devolução (item devolvido ao estoque; zero na perda) e a margem é estornada por valor menos custo devolvido; imposto estimado sobre a receita líquida das devoluções (a devolução de venda de outro período estorna o estimado). **M4:** na visão por produto, a devolução fica no produto devolvido, pelas linhas da devolução. **B1** % nula com receita ≤ 0; **B2** "Ver o produto" aponta a linha sem custo; **B3** só nota com situação Autorizada; **B4** só venda de pedido de venda; **B5** IPI e ICMS-ST fora do imposto do pedido (premissa a confirmar com a contadora: são cobrados por fora do preço); **B6** dica e ajuda avisam que mudar o percentual muda o estimado já calculado; **B7** o bloco do pedido mostra as devoluções de todas as datas; **B8** filtro "abaixo do mínimo" só com `sales.view_cost`; **B9** registrado, sem mudança de código; **B10** teto padrão do período 92 dias (`Marketplaces:Results:MaxPeriodDays`). | Claude |
