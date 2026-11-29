# CAT-08 — Catálogo usa a formação de preço

| Campo | Valor |
|---|---|
| ID | CAT-08 |
| Título | O produto do Catálogo mostra a ficha da Precificação (custo de referência, sugerido, mínimo e margem atual) e "Aplicar sugerido" na tabela escolhida, com prévia do impacto na margem; a margem por categoria do Catálogo deixa de calcular |
| Tamanho | P |
| Status | Done (29/11/2026) |
| Requisitos | [Proposta](../produto/produto-custo-preco.md) §6.1, §8, §9 e §14 · ADR 0055 (motor e política) · ADR 0047 §2 e §4 (um produto por item; custo ausente sem permissão) · ADR 0006 (só por contratos) · CAT-01 CA 8 a 11 (preço com versão e histórico, painel de custo) |
| Dependências | PRC-01 (política, `IPricingPolicy`, margem da categoria só leitura), PRC-02 (ficha, `pricing.item_prices`), PRC-03 (`IItemPricing`) |
| Bloqueia | CAT-03a (tabelas por canal e cliente usam a mesma prévia), PRC-05 ("Preços a revisar" reaproveita "Aplicar sugerido") |
| Ordem de execução | Bloco "Produto, custo e preço, continuação": depois da CAD-07, antes da CAT-03a |

## User story
Como **dono da loja**, quero **ver no produto o custo de referência, o preço sugerido, o mínimo e a margem que o preço da tabela me dá, e aplicar o sugerido com um clique depois de ver o impacto**, para que **o preço de tabela saia da mesma conta do orçamento, sem calcular à parte.**

## Contexto (conferido no código em 29/11/2026)
- O produto já mostra, com a política configurada e `pricing.view`, a seção "Custo e preço" com a ficha do item (`ItemCostSheet`, PRC-02 CA 12), mas a ficha não conversa com o preço da tabela.
- O painel "Custo e margem" do Catálogo (`CostPanel`, `catalog.view_cost`) calcula o sugerido pela margem/markup da categoria do Catálogo (`MarginRules.SuggestedPrice`): é a "fórmula nº 2" que a proposta §6.1 manda encerrar. A PRC-01 deixou os campos da categoria só leitura depois da política.
- O preço da tabela é gravado só pelo `PriceService.ApplyAsync` (trava a tabela, sobe a versão, grava o histórico e publica `PriceChanged`).
- `IItemPricing.ForItemAsync` (PRC-03) avalia a ficha viva, mas não devolve o mínimo nem a margem; o Catálogo já referencia `Pricing.Contracts`.
- Hoje só existe a tabela padrão ("Balcão"); as tabelas por canal e cliente chegam na CAT-03a. A tela já escolhe a tabela pela lista de tabelas (`/catalog/price-lists`).

## Critérios de aceite
1. **[Regressão] Sem política, como hoje.** **Dado** um tenant sem política de preço (Konebras, PDV), **então**: o produto não mostra a formação de preço; `GET /catalog/products/{id}/price-suggestion` e `POST …/apply-suggested` respondem **409** `pricing_not_configured`, sem gravar preço, versão nem histórico; o painel "Custo e margem" continua com o sugerido pela margem da categoria do Catálogo; o `GET` do produto é o mesmo de antes.
2. **Ficha no produto.** **Dado** a política configurada e `pricing.view`, **quando** abro o produto, **então** o bloco "Formação de preço" mostra, para a tabela escolhida (padrão: a do produto): preço na tabela, custo de referência, preço sugerido, preço mínimo (ou "Sem mínimo"), margem atual (margem de contribuição do preço da tabela sobre o custo de referência, com as despesas "por dentro") e a versão da ficha ("Ficha versão N" ou "Sem ficha gravada: o item entra pelo próprio custo"). A conta é a da Precificação, lida só pelo contrato `IItemPricing` (o Catálogo não calcula).
3. **Sem custo, sem sugerido.** **Dado** um item sem custo de referência, **então** o bloco mostra "Sem custo de referência" com o próximo passo "Completar a ficha de custo" (leva à seção "Custo e preço"), sem sugerido, sem margem e sem "Aplicar sugerido".
4. **Abaixo do mínimo e margem.** **Dado** um preço de tabela abaixo do mínimo, **então** a margem aparece em chip crítico e o aviso "O preço da tabela está abaixo do mínimo (R$ X)."; acima do mínimo e abaixo do sugerido, chip de alerta; no sugerido ou acima, chip ok.
5. **Aplicar sugerido com prévia.** **Dado** `catalog.edit_price` e `pricing.view` e um sugerido diferente do preço da tabela, **quando** clico "Aplicar sugerido", **então** a confirmação mostra a prévia: tabela, preço atual → sugerido, margem atual → margem com o sugerido (diferença em pontos) e a variação em R$; **quando** confirmo, **então** o preço é gravado pelo `PriceService` (versão da tabela sobe, histórico com quem e quando, `PriceChanged` no outbox), a mensagem "Sugerido aplicado" aparece e o próximo passo é oferecido ("Ver o histórico do preço").
6. **Aplicar o que foi visto.** **Dado** que o sugerido mudou entre a prévia e a confirmação (custo, ficha ou política), **então** **409** `suggested_price_changed` ("O preço sugerido mudou para R$ X. Confira a prévia e aplique de novo."), nada é gravado e a tela recarrega a prévia. Preço igual ao sugerido: nada muda (sem versão nova).
7. **[Segurança] Permissões.** Sem `pricing.view`: o bloco não aparece e as duas rotas dão **403** `forbidden` (custo e margem nunca saem); sem `catalog.edit_price`: o botão não aparece e o `POST` dá **403**; produto inexistente ou de outro tenant: **404** `product_not_found`; tabela inexistente ou inativa: **422** no campo `priceListId`. A rota de leitura não devolve custo a quem só tem `catalog.view_cost`.
8. **A margem por categoria do Catálogo deixa de calcular.** **Dado** a política configurada, **então** o painel "Custo e margem" não traz mais o sugerido pela categoria (`suggestedPrice` ausente) nem "Usar este preço"; o sugerido passa a vir só da Precificação (CA 2). Os campos da categoria continuam só leitura (PRC-01).
9. **Estados, ajuda e próximo passo.** O bloco tem carregando, erro ("Não foi possível carregar a formação de preço." com "Tentar de novo") e o estado sem custo (CA 3); `<Dica>` em custo de referência, mínimo e margem atual; `Ajuda/catalogo-produto.md` atualizada no mesmo commit; a 400 px o bloco fica numa coluna, sem rolagem horizontal; a ficha salva na seção "Custo e preço" recarrega o bloco.

## Permissões, eventos e tabelas
- Sem ação nova (ADR 0003): ler com `catalog.view` (rota) + `pricing.view` (serviço); aplicar com `catalog.edit_price` (rota) + `pricing.view` (serviço).
- Evento existente `PriceChanged` (pelo `PriceService`); nenhum evento novo.
- Sem migration: nada novo no banco.
- Contrato alterado (aditivo): `Pricing.Contracts.IItemPricing.ResultForItemAsync` → `ItemPriceResult` (custo de referência, sugerido, mínimo, margem do sugerido, despesas %, versão da ficha).

## Telas e estados
- **Catálogo → Produto**, coluna lateral: bloco "Formação de preço" (seletor de tabela, valores, chip da margem, "Aplicar sugerido" com prévia). A seção "Custo e preço" (ficha) fica como na PRC-02.

## Plano de testes
- Unidade (`CatalogPricingRulesTests`): margem atual, impacto (pontos e R$), tom da margem frente ao mínimo e ao sugerido.
- Integração (`CatalogPricingTests`, tenant com Comércio): regressão sem política (409 nas duas rotas, nada gravado, sugerido da categoria no painel); com política: ficha no produto, margem atual, abaixo do mínimo; aplicar sugerido (versão, histórico, `PriceChanged`); 409 com sugerido mudado; sem custo 422; 403 sem `pricing.view` e sem `catalog.edit_price`; 404 de produto; categoria deixa de calcular.
- Vitest: `price-suggestion.test.ts` (prévia e tom).
- Varreduras: `EndpointAuthorizationTests`, `OpenApiDocumentTests`. Sem E2E (por feature).

## Tarefas
- [x] Contrato `IItemPricing.ResultForItemAsync` e implementação no `ItemPricingContract` (mesma avaliação da PRC-03).
- [x] Domain do Catálogo: `PriceSuggestionRules` (margem atual, impacto, tom).
- [x] Application: `ProductPricingService` (prévia e aplicar, pelo `PriceService`); `ProductService` deixa de calcular pela categoria com a política.
- [x] Endpoints `GET /catalog/products/{id}/price-suggestion` e `POST /catalog/products/{id}/apply-suggested`.
- [x] OpenAPI e cliente gerado.
- [x] Front: bloco "Formação de preço", prévia, estados, `<Dica>`, ajuda.
- [x] Testes (unidade, integração, Vitest).

## Dev Notes
- O Catálogo nunca lê `pricing.*`: tudo vem de `IItemPricing` (ADR 0006). A ficha é avaliada viva (como a aba "Custo e preço"), não lida de `item_prices`, para o produto mostrar o mesmo número da ficha.
- Margem atual = `PriceFormation.ContributionMargin(preço da tabela, custo de referência, despesas %)`, a mesma fórmula da ficha (sem a tarifa do canal, que chega com a CAT-03a).
- "Aplicar" recebe o preço que a pessoa viu (`expectedPrice`) e recalcula no servidor; diferente → 409. Grava com `PriceService.ApplyAsync(onlyIfChanged: true)` numa transação.
- Produto com grade: aplica só ao produto aberto (cada variação tem o próprio item e a própria ficha).

## Fora do escopo
- Tabelas por canal e cliente e o resolvedor: CAT-03a. Aplicar em lote e "Preços a revisar": PRC-05. Bloqueio abaixo do mínimo: PRC-04. Remover os campos de margem da categoria: só com ADR.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 29/11/2026 | 0.1 | Story escrita a partir do backlog (CAT-08), da proposta (§6.1, §8, §9, §14) e das PRC-01 a PRC-03. | Claude |
| 29/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX), antes de codar.** (a) **Arquitetura** — o Catálogo lê a ficha **só** pelo contrato `IItemPricing` (método aditivo `ResultForItemAsync`, implementado no `ItemPricingContract` com o mesmo `CostSheetEvaluator` da aba "Custo e preço" e da PRC-03: uma conta só); nenhuma consulta ao schema `pricing` sai do módulo; o Catálogo só faz a conta da margem do preço da tabela com o `PriceFormation.ContributionMargin` do `SharedKernel` (a mesma da ficha), em `PriceSuggestionRules` (Domain, puro). O preço é gravado só pelo `PriceService.ApplyAsync` (trava, versão, histórico, `PriceChanged` no outbox, numa transação). Sem migration. Serviço novo `ProductPricingService` para não engordar o `ProductService`. (b) **Segurança** — rotas no grupo `/catalog` (`RequireModule("catalog")`); leitura com `catalog.view` na rota **e** `pricing.view` no serviço (sem ela, 403 `forbidden` e nada de custo; `catalog.view_cost` sozinha não basta, porque o custo de referência e o mínimo são da Precificação, §9); aplicar com `catalog.edit_price` na rota **e** `pricing.view` no serviço (ninguém aplica um preço que não pode ver de onde vem); o servidor recalcula o sugerido e só grava se for o mesmo que a pessoa viu (`expectedPrice`; senão 409), contra prévia velha e corrida; IDOR: produto e tabela conferidos no Catálogo do tenant (404/422); a ordem das checagens (permissão → política → produto) não deixa descobrir se o produto existe sem permissão; auditoria pelo histórico de preço e pela auditoria da linha da tabela que já existem. Sem 2FA: é o mesmo poder do "Alterar preço" de hoje. (c) **UX** — bloco "Formação de preço" na coluna lateral, perto do painel de custo; seletor de tabela (hoje só "Balcão"; aparece só com mais de uma); estados de carregando, erro com "Tentar de novo" e sem custo com o próximo passo "Completar a ficha de custo"; chip da margem pelo mínimo e pelo sugerido (cor semântica, não acento); a prévia na confirmação usa o verbo "Aplicar sugerido" e a mensagem "Sugerido aplicado", com o próximo passo "Ver o histórico do preço"; `<Dica>` em custo de referência, mínimo e margem atual; a ficha salva recarrega o bloco. **Decisões tomadas sem o PO (a opção mais segura; o PO pode rever):** (1) aplicar exige `catalog.edit_price` **e** `pricing.view`; (2) a ficha é avaliada viva (como a aba "Custo e preço"), não lida de `item_prices`, que só muda ao salvar a ficha até a PRC-05; (3) no produto com grade, aplica só ao produto aberto (cada variação tem item e ficha próprios); (4) a margem atual não desconta a tarifa do canal (chega com a CAT-03a); (5) com a política, quem tem só `catalog.view_cost` continua vendo custo médio, margem e markup no painel antigo, mas sem sugerido (a categoria do Catálogo deixa de calcular para todos). | Claude |
| 29/11/2026 | 1.0 | **Implementada.** Sem migration e sem permissão nova (`catalog.view`, `catalog.edit_price`, `pricing.view` já existem). Contrato aditivo `IItemPricing.ResultForItemAsync` (o `ItemPricingContract` passou a avaliar a ficha num método só, usado também pelo `ForItemAsync` da PRC-03, sem mudar o resultado); `PriceSuggestionRules` e `PriceMarginTone` no Domain do Catálogo; `ProductPricingService`; rotas `GET /catalog/products/{id}/price-suggestion` e `POST /catalog/products/{id}/apply-suggested`; `ProductService` deixa de calcular o sugerido pela categoria quando a política existe; bloco "Formação de preço" (`PriceSuggestionPanel`) e ajuda `catalogo-produto.md`. Testes: `CatalogPricingRulesTests` (7) e `CatalogPricingTests` (4, inclusive a regressão sem política), 11/11; `OpenApiDocumentTests` e `EndpointAuthorizationTests` verdes; Vitest `price-suggestion.test.ts` (5) e as demais da pasta `catalog` (17/17); lint, `tsc -b` e `pnpm build` ok. Sem E2E (por feature). Decisões sem o PO: as cinco da revisão 0.2, mais (6) o 409 `suggested_price_changed` compara o valor exato do sugerido (centavo); (7) o seletor de tabela só aparece com mais de uma tabela (hoje só "Balcão"); (8) apply sem sugerido responde 422 `no_suggested_price`. | Claude |
