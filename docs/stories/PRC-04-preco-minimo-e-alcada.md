# PRC-04 — Preço mínimo e alçada

| Campo | Valor |
|---|---|
| ID | PRC-04 |
| Título | O mínimo da Precificação é gravado na linha do orçamento, do pedido e da venda do PDV; abaixo dele (líquido de desconto), o documento só segue com aprovação de outra pessoa (`quotes.approve`, `sales.approve`, supervisor do PDV); o aplicativo nunca confirma abaixo do mínimo; contrato pronto para o marketplace |
| Tamanho | M |
| Status | Draft |
| Requisitos | [Proposta](../produto/produto-custo-preco.md) §4.4, §7, §9 e §14 (decisão 3) · ADR 0055 (motor e política; reavaliar 2FA) · ADR 0003 (ações) · ADR 0006 (só por contratos) · `SoleOwnerRule` (ADR 0023 §5) · VND-02a CA 5 e 7 (desconto do pedido) · PDV-04 (supervisor) |
| Dependências | PRC-01 (política, margem mínima), PRC-02 (ficha, mínimo fixo, `IItemPricing.ResultForItemAsync`), PRC-03 (orçamento traz a ficha), CAT-08, CAT-03a (`IPriceResolver`: tabela, versão e origem gravadas no documento) |
| Bloqueia | PRC-05 (lista "abaixo do mínimo" e recálculo do mínimo do PDV quando o custo muda), MKT-00 (recusa publicar abaixo do mínimo) |
| Ordem de execução | Bloco "Produto, custo e preço, continuação": depois da CAT-03a, antes da PRC-05 |

## User story
Como **dono do negócio**, quero que **nenhuma venda saia abaixo do preço mínimo que eu defini sem que outra pessoa autorizada aprove**, para que **o desconto do vendedor não coma a margem sem eu saber, e a auditoria mostre quem vendeu, por quanto, qual era o mínimo e quem aprovou.**

## Contexto (conferido no código em 29/11/2026)
- O mínimo já é calculado pela Precificação (PRC-01/02): margem mínima da política, com exceção por categoria e por item, ou valor fixo na ficha (`CostSheetRules.Result`). Sem margem mínima nem mínimo fixo, não há mínimo. Sem política, nada (`IItemPricing` devolve nulo).
- O orçamento (`commercial.quote_items`) grava tabela, versão e nome da tabela (CAT-03a); não tem desconto (o preço da linha é o líquido). Enviar: `QuoteService.SendAsync` e `QuoteDocumentService.SendAsync` (`quotes.edit`); aprovar: `QuoteApprovalService.ApproveAsync` (`quotes.approve`).
- O pedido de venda (`sales.orders`, VND-02a) tem desconto por linha e no pedido, o limite de desconto (`sales.approve` para confirmar acima) e, para aplicativo, `DiscountNeedsApproval` (só rascunho, "para aprovar"). O preço vem do `IPriceResolver` e é relido na confirmação.
- O PDV (PDV-04) refaz a venda no servidor (`PosSaleReplay`): desconto acima do limite da loja e troca de preço pedem `pos.discount`/`pos.change_price` do operador ou do supervisor por PIN (`pos.supervisor_approvals`). O feed offline (`pos.catalog_items`) não tem custo.
- A regra da casa para "quem fez não aprova" é a `SoleOwnerRule`: autoaprovação só quando não existe outro aprovador elegível (marca "Autoaprovado" e aviso ao Proprietário).

## Critérios de aceite
1. **[Regressão Konebras] Sem política, nada muda.** **Dado** um tenant sem política de preço (ou com política sem margem mínima e sem mínimo fixo em nenhuma ficha), **quando** crio, edito, envio e aprovo orçamento, crio, edito e confirmo pedido (pessoa e aplicativo) e vendo no PDV, **então** tudo fica como hoje: `minimumPrice` nulo nas linhas, nenhum chip, nenhum bloqueio, nenhuma notificação, feed do PDV sem mínimo.
2. **Mínimo gravado na linha.** **Dado** um item com mínimo, **quando** ele entra numa linha de orçamento (ligada a item do Estoque) ou de pedido, **então** a linha grava o mínimo do momento (`minimum_price`, `numeric(18,2)`), ao lado da tabela, da versão e da origem; no envio/aprovação do orçamento e na confirmação do pedido o mínimo é relido e regravado (vale o do momento do compromisso). Linha sem item (orçamento "Digitar à mão") não tem mínimo.
3. **Abaixo do mínimo = líquido de desconto.** Preço líquido da unidade = (quantidade × preço − desconto da linha − parte do desconto do pedido) ÷ quantidade, com o desconto do pedido rateado pelo líquido das linhas (maior resto). Abaixo do mínimo quando o líquido é menor que o mínimo (igual passa). A regra é pura, única e fica no `SharedKernel.PriceFloor`, usada pelos três documentos e pelo marketplace.
4. **Chip e resumo.** A linha abaixo do mínimo mostra o chip "Abaixo do mínimo" (alerta) com `<Dica>` "Mínimo R$ Y. Para enviar/confirmar, alguém com aprovação precisa aprovar."; o documento mostra a faixa "N itens abaixo do mínimo" com o próximo passo ("Pedir aprovação" para quem não aprova; "Aprovar preço" para quem aprova). O valor do mínimo aparece para quem vê o documento; **o custo nunca** (o mínimo não revela custo sem `view_cost`, porque não traz a margem).
5. **Orçamento: enviar e aprovar exigem aprovação.** **Dado** um orçamento com linha abaixo do mínimo e sem aprovação vigente, **quando** envio (marcar como enviado ou por e-mail) ou aprovo, **então**: sem `quotes.approve`, 403 `price_floor_approval_required` "Há itens abaixo do mínimo: peça a aprovação a quem aprova orçamentos."; com `quotes.approve`, a ação grava a aprovação (quem e quando) — salvo a segregação (CA 8).
6. **Pedido: confirmar exige aprovação.** **Dado** um pedido com linha abaixo do mínimo e sem aprovação vigente, **quando** confirmo, **então** sem `sales.approve`, 403 `price_floor_approval_required`; com `sales.approve`, confirma e grava a aprovação — salvo a segregação (CA 8). O limite de desconto (VND-02a CA 7) continua valendo à parte.
7. **Pedir aprovação sem travar o vendedor.** Quem edita (`quotes.edit` / `sales.edit`) clica "Pedir aprovação": o documento grava quem pediu e quando, e cada usuário com a ação de aprovar (menos quem pediu) recebe a notificação "Preço abaixo do mínimo para aprovar: ORC-… / PED-…" com link para o documento. Quem aprova abre e clica "Aprovar preço" (`quotes.approve` / `sales.approve`, com a versão do documento): grava quem aprovou e quando e notifica quem pediu ("Preço aprovado"); o vendedor então envia ou confirma sozinho. Pedir de novo sem mudança não duplica a notificação.
8. **[Segurança] Quem pede não aprova.** O "pedido" é de quem por último gravou linhas abaixo do mínimo (ou de quem pediu a aprovação). Essa pessoa não aprova (nem enviando/confirmando com a própria permissão): 403 `price_floor_segregation` "Você pediu este preço: outra pessoa com aprovação aprova." — **exceto** pela `SoleOwnerRule`: sem outro aprovador elegível, passa com a marca "Autoaprovado" na trilha e aviso ao Proprietário. Pedido criado por aplicativo não tem "pedido de pessoa": qualquer aprovador aprova.
9. **Aprovação vale para o que foi aprovado.** Qualquer mudança nas linhas ou nos descontos depois da aprovação apaga a aprovação (volta a pedir, se ainda estiver abaixo). Mínimo que subiu depois da aprovação e deixa outra linha abaixo também pede de novo.
10. **Aplicativo (Conecta, agente de IA) nunca confirma abaixo do mínimo.** Pedido de aplicativo com linha abaixo do mínimo nasce rascunho "Preço abaixo do mínimo para aprovar" (como o desconto do CA 5 da VND-02a); confirmar pelo aplicativo devolve 403 `price_floor_approval_required` e quem aprova em Vendas confirma no ERP. O mínimo e o custo nunca saem pela API de integração.
11. **PDV: supervisor.** O feed offline leva o mínimo do produto em centavos (`minimumCents`), **nunca o custo**. No caixa, desconto (da linha ou do total, rateado) ou troca de preço que deixa uma linha abaixo do mínimo pede autorização como no PDV-04, mas **sempre de outra pessoa** (supervisor por PIN com `sales.approve`; o próprio operador não autoriza, mesmo com a permissão). O servidor refaz e confere: linha abaixo do mínimo sem essa autorização vira pendência do PDV ("Vendido abaixo do mínimo sem supervisor"). Preço da própria tabela abaixo do mínimo não trava o caixa (é cadastro: vai para "Preços a revisar" na PRC-05).
12. **Auditoria.** A trilha do documento mostra "Preço abaixo do mínimo aprovado por Z" (pedido: linha do tempo; orçamento: histórico), e a auditoria das linhas mostra preço, mínimo e quem aprovou (entidades `IAuditable`). Aprovação e pedido de aprovação não mudam valores.
13. **Contrato para o marketplace.** `Pricing.Contracts.IMinimumPrices.ForItemsAsync(itemIds)` devolve o mínimo por item (só os que têm) e `PriceFloor.IsBelow` decide; a MKT-00 usa os dois para recusar publicar abaixo do mínimo (sem código de marketplace nesta story).
14. **Estados, ajuda e próximo passo.** Chip, faixa e botões com carregando/erro; ajuda do orçamento, do pedido, do PDV e da política de preço atualizada (mínimo, quem aprova, segregação).

## Permissões, eventos e tabelas
- **Sem ação nova** (ADR 0003, decisão 3 da proposta §14): `quotes.approve`, `sales.approve` e o supervisor do PDV. Pedir aprovação: `quotes.edit` / `sales.edit`.
- Sem evento novo de integração; notificações `quotes.price_floor` e `sales.price_floor`.
- Colunas novas (migration aditiva): `commercial.quote_items.minimum_price`, `commercial.quotes.price_floor_requested_by/_at`, `price_floor_approved_by/_at`, `price_floor_self_approved`; `sales.order_lines.minimum_price`, `sales.orders.price_floor_requested_by/_at`, `price_floor_approved_by/_at`, `price_floor_self_approved`, `price_floor_needs_approval`; `pos.catalog_items.minimum_cents`.
- Contrato novo: `Pricing.Contracts.IMinimumPrices`; regra pura `SharedKernel.PriceFloor`.

## Plano de testes
- Unidade: `PriceFloor` (líquido, rateio, igual passa, sem mínimo); replay do PDV (desconto abaixo do mínimo sem supervisor, com supervisor, operador se autorizando = violação).
- Integração (Testcontainers): `PriceFloorQuoteTests`, `PriceFloorSalesOrderTests` (pessoa, aplicativo, segregação, autoaprovação do Proprietário único, aprovação apagada na edição) e regressão sem política no orçamento, no pedido e no PDV.
- Front: Vitest do chip/faixa e da regra do caixa.

## Tarefas
- [ ] `SharedKernel.PriceFloor` + `IMinimumPrices` no Pricing (atalho sem mínimo configurado).
- [ ] Orçamento: coluna, refresh, bloqueio no envio/aprovação, pedir/aprovar, segregação, DTO e tela.
- [ ] Pedido: coluna, refresh, bloqueio na confirmação, aplicativo, pedir/aprovar, segregação, DTO e tela.
- [ ] PDV: `minimumCents` no feed, regra no caixa (supervisor), conferência no replay.
- [ ] Migration, OpenAPI e cliente, ajuda.

## Dev Notes
- Dono da regra: **Pricing** (o mínimo) + `SharedKernel.PriceFloor` (comparar). Commercial, Sales e Pos leem só `IMinimumPrices`; nenhum lê o schema `pricing`.
- O mínimo do orçamento vem da ficha do **item** (não da composição editada no orçamento): é o piso do produto, igual em todos os canais.
- O mínimo no PDV é gravado no feed quando o produto/preço muda (consumidor do `ProductChanged`/`PriceChanged`) e na carga inicial; recalcular quando o custo ou a política mudam é da PRC-05.

## Fora do escopo
- Recálculo do mínimo quando o custo muda e lista "Preços a revisar": PRC-05. Publicar no marketplace: MKT-00. Alçada em vários níveis (valor/% por perfil): sem pedido do PO. 2FA por ação: fora por decisão do PO (02/11).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 29/11/2026 | 0.1 | Story escrita a partir do backlog (PRC-04) e da proposta §4.4 | Claude |
| 29/11/2026 | 0.2 | **Revisão.** *Arquitetura:* o mínimo é da Precificação (`IMinimumPrices`), a comparação é pura no `SharedKernel.PriceFloor` (ao lado do `PriceFormation`); Commercial, Sales e Pos só usam o contrato (Sales e Pos passam a referenciar `Pricing.Contracts`, permitido pela ADR 0006); nenhum módulo lê `pricing.*`. *Segurança:* sem ação nova (ADR 0003; decisão 3 da proposta §14: `quotes.approve`, `sales.approve`, supervisor); segregação pela `SoleOwnerRule` (quem pediu não aprova, salvo sem outro aprovador elegível, com "Autoaprovado" e aviso ao Proprietário); aprovar exige a versão do documento (`xmin`) e qualquer edição apaga a aprovação (CA 9); IDOR: as rotas novas leem o documento pelo id no banco do tenant e conferem a ação no grupo de rota e no serviço; o aplicativo nunca aprova nem confirma (CA 10); mínimo e custo nunca saem pela API de integração nem no feed (só o mínimo em centavos); a auditoria grava preço, mínimo e aprovador nas entidades `IAuditable`. *2FA:* **não** nesta story — o 2FA por ação está fora por decisão do PO (02/11) e nas revisões adiadas; a ADR 0055 pedia reavaliar: fica como ponto de atenção (baixar a margem mínima na política continua com `pricing.edit`). *UX:* o vendedor não trava: "Pedir aprovação" notifica e ele segue editando; chip, faixa com o próximo passo certo para cada papel, `<Dica>` no chip, ajuda atualizada. *Benchmark:* Omie tem tabela de preço com preço mínimo/máximo e "só administrador altera o preço da tabela" ([ajuda Omie](https://ajuda.omie.com.br/pt-BR/articles/1399985-tabelas-de-preco)); Bling só calcula o piso no blog e mostra margem por pedido do Mercado Livre, sem trava ([margem por pedido](https://ajuda.bling.com.br/hc/pt-br/articles/35658275718551-Dashboard-Margem-por-Pedido)); Tiny tem desconto máximo por vendedor (não conferido na fonte nesta revisão). A PRC-04 entrega mais que os três: mínimo pela margem (política, categoria, item ou fixo), bloqueio nos três canais, pedido de aprovação com notificação, segregação, supervisor no PDV offline e trilha. | Claude |
