# PRC-03 — Orçamento traz a ficha e o preço

| Campo | Valor |
|---|---|
| ID | PRC-03 |
| Título | Escolhido o item, o orçamento copia a ficha de custo (snapshot editável), o %, as despesas % e o preço (tabela ou sugerido), com chip de origem; "Atualizar custos" olha material e ficha; na aprovação, as despesas % viram orçado por natureza |
| Tamanho | M |
| Status | Em andamento |
| Requisitos | [Proposta](../produto/produto-custo-preco.md) §4.2, §5.2, §9, §10 e §14 · ADR 0055 (motor e política) · ADR 0006 (só por contratos) · ADR 0019 §9 (arredondamento do orçado) · COM-01a CA 8 a 15 (composição e preço) · COM-04a CA 8 (orçado por natureza) |
| Dependências | PRC-00 (busca do item no orçamento), PRC-01 (política, `IPricingPolicy`, `PriceFormation`), PRC-02 (ficha de custo, `CostSheetEvaluator`), CAT-01 (tabela padrão, `ISellableProducts`) |
| Bloqueia | PRC-04 (mínimo e alçada), PRC-05 (faixa "O custo de N itens mudou"), CAT-03a (o resolvedor troca a leitura da tabela padrão) |
| Ordem de execução | 5 do bloco "Pós-go-live: melhorias do produto" (depois da PRC-02) |

## User story
Como **vendedor**, quero que **o item escolhido no orçamento já venha com a composição de custo, a margem, as despesas e o preço**, para que **eu não redigite o que já está cadastrado e o projeto aprovado já nasça com o orçado que fecha com o preço.**

## Contexto (conferido no código em 28/11/2026)
- A PRC-00 liga a linha do orçamento a um item do Estoque (`quote_items.item_id`); a linha nasce com custo zero e composição vazia (COM-01a CA 7).
- A PRC-02 grava a ficha do item (`pricing.cost_sheets`, `cost_sheet_lines`, `item_prices`); o `CostSheetEvaluator` calcula os custos vivos (custo médio, última compra, custo-hora, ficha do componente) e a herança item → categoria → política.
- O `QuoteService` já lê o `IPricingPolicy` (PRC-01): com política, o modo e o % padrão do orçamento saem dela.
- O preço do produto na tabela padrão sai do Catálogo por `ISellableProducts` (`ItemLinksAsync` + `FindManyAsync`). Tabela por cliente e "Venda direta" chegam na CAT-03a.
- Na aprovação, o orçado do projeto é a composição × quantidade por natureza, com os centavos fechando no custo total (`QuoteApprovalService.Budget`).

## Critérios de aceite
1. **[Regressão `factory`] Nada muda sem política.** **Dado** um tenant sem política de preço (como a Konebras), **quando** adiciono ou altero um item ligado a item do Estoque, atualizo custos ou aprovo, **então** tudo fica exatamente como hoje: linha com custo zero e composição vazia, preço pelo % padrão do Commercial, sem chip novo (`priceSource` nulo), sem despesas %, "Atualizar custos" só olha a mão de obra e o orçado fecha no custo total.
2. **Copia a ficha.** **Dado** a política configurada e um item com ficha salva, **quando** escolho o item numa linha nova, **então** a composição do orçamento recebe as linhas da ficha (natureza, item, centro, cargo, instalador, quantidade/horas, descrição) com o custo unitário **vivo** do momento (o fixado da ficha vale como fixado) e a origem "Ficha do item, versão N". A cópia é um **snapshot**: editar a composição no orçamento não muda a ficha, e salvar a ficha depois não muda o orçamento.
3. **Item sem ficha.** **Dado** um item de revenda, matéria-prima, componente ou consumo **sem ficha**, **então** a composição nasce com uma linha de material "o próprio item" (quantidade 1) pelo custo da base efetiva (origem "Custo do próprio item"); serviço e produto acabado sem ficha nascem com a composição vazia, como hoje.
4. **% e despesas copiados.** **Dado** a cópia, **então** o item do orçamento recebe o % efetivo (ficha → exceção da categoria → política), convertido para o modo do orçamento quando ele for diferente, e as despesas % efetivas (impostos, comissão, despesas variáveis), editáveis na composição (0 a 99,99%; soma que não deixa preço é recusada, 422).
5. **Preço: a tabela vence a ficha.** **Dado** a cópia sem preço digitado, **então**: com preço do produto ligado ao item na tabela padrão, o preço é o da tabela (chip "Da tabela"), sem acompanhar o custo; sem preço de tabela, o preço é o sugerido pelo motor único (modo do orçamento, % e despesas do item, arredondamento da política; chip "Sugerido"); com a ficha sem custo de referência (linha "Sem custo"), não há sugerido (o preço fica R$ 0,00 até completar o custo ou digitar). Preço digitado: chip "Digitado à mão".
6. **Sugerido ao lado e "Usar sugerido".** **Dado** um item com preço da tabela ou digitado e `quotes.view_cost`, **então** a linha mostra o sugerido ao lado, com "Usar sugerido" (troca o preço pelo sugerido, chip "Sugerido"). Salvar o item sem mudar o preço não muda a origem.
7. **"Atualizar custos" olha material e ficha.** **Dado** um rascunho com a política configurada, **quando** abro "Atualizar custos", **então** a prévia lista também as linhas de material copiadas com custo vivo (custo médio, última compra, ficha do componente) cujo custo atual mudou; ao confirmar, só essas linhas e as de mão de obra mudam, o preço **digitado à mão** ou **da tabela** não muda e o sugerido é recalculado. Linha com custo fixado (na ficha ou digitado no orçamento) não muda. Enviado, perdido ou aprovado não mudam (409, como hoje).
8. **Aprovação: despesas viram orçado.** **Dado** um orçamento com despesas %, **quando** aprovo, **então** o orçado do projeto recebe, por item, preço × quantidade × impostos % em **Impostos** (`Tax`) e × (comissão + despesas) % em **Outros** (`Other`), somados à composição; o total do orçado = custo total + despesas (centavos pelo maior resto) e o preço − orçado = margem de contribuição. O valor do contrato e os marcos não mudam.
9. **[Segurança] Custo só com permissão.** Custo, composição, %, despesas, origem da composição e sugerido só saem pelas rotas de custo do orçamento (`quotes.view_cost`); a linha do orçamento mostra só o chip de origem do preço. A ficha é lida pelo Commercial **só pelo contrato** `IItemPricing` do Pricing (nenhuma consulta ao schema `pricing`); a tela da ficha continua exigindo `pricing.view`.
10. **Cópia e revisão levam a origem.** **Dado** "Copiar orçamento" ou "Nova revisão", **então** os itens levam origem do preço, origem da composição, despesas % e a origem de custo das linhas.
11. **Estados, ajuda e próximo passo.** A composição mostra a origem ("Ficha do item, versão N" / "Custo do próprio item") e a de cada linha; despesas % com `<Dica>`; o total do orçamento mostra as despesas e a margem de contribuição quando há despesas; ajuda do orçamento atualizada (itens e composição).

## Permissões, eventos e tabelas
- Sem ação nova (ADR 0003): `quotes.create`/`quotes.edit` para itens, `quotes.view_cost` para custo; a ficha segue com `pricing.view`/`pricing.edit`.
- Sem evento novo.
- Contrato novo no Pricing: `IItemPricing` (`ForItemAsync`, `LiveUnitCostsAsync`), nulo/vazio sem política.
- Migration aditiva `QuotePricingPrc03` (só colunas anuláveis): `commercial.quote_items` (`price_source`, `cost_origin`, `cost_sheet_revision`, `tax_pct`, `commission_pct`, `expenses_pct`) e `commercial.quote_item_costs` (`cost_source`).

## Plano de testes
- Unidade (`QuotePricingTests`): orçado com despesas (Tax/Other, fecha com custo + despesas), conversão de % entre modos com despesas, regressão do orçado sem despesas.
- Integração (`QuoteCostSheetTests`, tenant só `factory`): regressão sem política (CA 1); cópia da ficha com origem e versão; item sem ficha (próprio item); preço da tabela × sugerido × digitado e "Usar sugerido"; "Atualizar custos" com material sem mexer no preço da tabela; aprovação com orçado por natureza; sem `quotes.view_cost`, custo ausente (403).
- Vitest: rótulo do chip e sugerido com despesas.
- Varreduras: `OpenApiDocumentTests`. Sem E2E (por feature, CLAUDE.md).

## Tarefas
- [ ] Contrato `IItemPricing` (Pricing.Contracts) e implementação `ItemPricingContract` (Application) sobre o `CostSheetEvaluator`.
- [ ] Domain: colunas novas em `QuoteItem`/`QuoteItemCost`, `QuotePricing.Budget` com despesas, conversão de %.
- [ ] Application: cópia no `AddItemAsync`/`UpdateItemAsync`, preço da tabela, origem do preço, despesas na composição, "Atualizar custos" com material, cópia/revisão, orçado na aprovação.
- [ ] Infrastructure: configuração EF e migration aditiva.
- [ ] OpenAPI e cliente gerado.
- [ ] Front: chip de origem, "Usar sugerido", despesas % e origem na composição, refresh com material, totais; ajuda.
- [ ] Testes (unidade, integração, Vitest).

## Dev Notes
- A cópia acontece no servidor ao escolher o item; a resposta da linha (`QuoteDetail`) não leva custo. Quem não vê custo vê só o preço e o chip.
- Preço da tabela grava `price_overridden = true` (não acompanha o custo, como o digitado) e `price_source = PriceList`; "Voltar ao sugerido"/"Usar sugerido" é o `resetPrice` que já existe.
- `cost_source` da linha: a origem do custo no momento da cópia (`AverageCost`, `LastPurchase`, `Sheet`, `HourlyCost`, `Fixed`, `Value`, `None`); nulo = linha montada à mão (legado). Ao salvar a composição, a linha que volta igual (mesma natureza, item, cargo e custo) mantém a origem; o resto vira nulo (digitado).
- O % da ficha está no modo da política; o orçamento guarda o modo de quando nasceu. Modo diferente: o % é convertido pela equivalência com as despesas (mesmo preço).

## Fora do escopo
- Tabela por cliente e "Venda direta" e o resolvedor completo: CAT-03a. Mínimo e alçada: PRC-04. Faixa "O custo de N itens mudou" e recálculo automático: PRC-05. Recopiar a ficha revisada num item já copiado (remova e adicione o item de novo).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir do backlog (bloco "Pós-go-live: melhorias do produto", PRC-03), da proposta (§4.2, §5.2, §14) e das PRC-00 a PRC-02. | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX), antes de codar.** (a) **Arquitetura** — o Commercial lê a ficha **só** pelo contrato novo `Pricing.Contracts.IItemPricing` (implementado no Pricing sobre o `CostSheetEvaluator`, a mesma conta da aba "Custo e preço"); nenhum acesso ao schema `pricing` fora do módulo; o contrato devolve nulo/vazio sem política, e é isso que mantém a Fábrica igual (um ponto só de decisão). O preço da tabela vem do Catálogo pelo `ISellableProducts` que já existe (a CAT-03a troca pelo `IPriceResolver`). O Domain do Commercial não referencia o Pricing (origem de custo gravada como texto). Migration só com colunas anuláveis; sem backfill (nulo = legado = comportamento de hoje). Mudanças em `QuoteService`/`QuoteApprovalService` mínimas, o grosso num arquivo parcial novo (`QuoteService.Pricing.cs`), para não colidir com a REC-01a. (b) **Segurança** — custo, composição, %, despesas, origem da composição e sugerido só pelas rotas de custo (`quotes.view_cost`, D7); `QuoteItemView` ganha só `priceSource` (não revela custo); %, despesas e origem do item marcados `[ProtectedSecret]` no histórico, como o `Pct`; a ficha e o custo vivo nunca saem por rota nova do Commercial; a tela da ficha segue com `pricing.view`. A cópia é feita no servidor com o item já conferido no Estoque (PRC-00 CA 5, IDOR); as linhas copiadas vêm de ficha validada na PRC-02. Despesas % validadas (0 a 99,99, e a soma com o % precisa deixar preço). (c) **UX** — o chip de origem ("Da tabela", "Sugerido", "Digitado à mão") só aparece com origem gravada (nada novo na Konebras); salvar o item sem mudar o preço **não** troca a origem; "Usar sugerido" ao lado do preço da tabela para quem vê custo; "Atualizar custos" lista as linhas de material e de mão de obra que mudam e diz que preço digitado e da tabela não mudam; linha com custo fixado não muda; a composição mostra a origem da cópia e a de cada linha; totais com despesas e margem de contribuição só quando há despesas. (d) **Benchmark** (proposta §3, sem nova consulta): Omie e Bling levam o preço da tabela para o pedido, sem composição; nenhum copia composição por natureza com custo vivo e orçado que fecha com o preço — fica **acima do piso**. | Claude |
