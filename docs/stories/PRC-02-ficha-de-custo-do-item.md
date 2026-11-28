# PRC-02 — Ficha de custo padrão do item

| Campo | Valor |
|---|---|
| ID | PRC-02 |
| Título | Aba "Custo e preço" no item (e seção no produto do Catálogo): ficha de custo por natureza com custos vivos das fontes, base de custo e despesas do item, custo de referência, sugerido, mínimo e margem gravados em `pricing.item_prices`; ficha versionada e auditada |
| Tamanho | M |
| Status | Draft |
| Requisitos | [Proposta](../produto/produto-custo-preco.md) §4.1, §4.2, §4.4, §5.1, §5.2, §9, §10, §11 e §14 · ADR 0055 (motor e política) · ADR 0006 (só por contratos) · ADR 0003 (ações) · ADR 0019 §14 (`CostType`) · COM-01a CA 8 a 12 (editor da composição) |
| Dependências | PRC-01 (módulo `pricing`, política, exceções por categoria, `PriceFormation`), CAD-02a (item, tipo, categoria), CAD-04a (custo-hora do cargo, `IHourlyCost`), CMP-04 (última compra, `IPurchaseOrders.LastPurchaseAsync`), EST-01a (custo médio, `IItemCosts`), PRD-01 (centro de trabalho) |
| Bloqueia | PRC-03 (orçamento copia a ficha), CAT-08, PRC-05, ENG-03, CAT-09 |
| Ordem de execução | 4 do bloco "Pós-go-live: melhorias do produto" (depois da PRC-01) |

## User story
Como **dono da empresa**, quero **montar uma vez a composição de custo de cada item (material, horas por cargo, instalação, frete, impostos, outros) e ver o custo de referência, o preço sugerido, o mínimo e a margem que saem da política**, para que **o preço de cada item nasça de um custo real e atual, sem redigitar quando o custo muda.**

## Contexto (conferido no código em 28/11/2026)
- A PRC-01 deixou o módulo `pricing` (política, exceções por categoria do Estoque, `IPricingPolicy`, `PriceFormation`), "aguardando configuração" até a política ser gravada. Nenhum item tem ficha.
- O editor da composição do orçamento (`CostEditor` + `costColumns` + `RowsEditor`) monta uma seção por `CostType`: material (item, quantidade, custo unitário), mão de obra (centro, cargo, horas; custo-hora sempre do cargo), demais pelo valor (instalação com instalador opcional).
- Fontes de custo, todas por contrato: custo médio (`Inventory.Contracts.IItemCosts`), última compra (`Purchasing.Contracts.IPurchaseOrders.LastPurchaseAsync`, preço na unidade de estoque), custo-hora do cargo (`HR.Contracts.IHourlyCost`), cargos (`IPositions`), centros (`Production.Contracts.IWorkCenters`), instaladores (`Parties.Contracts.IParties`). A categoria do item não sai em nenhum contrato do Estoque: a story acrescenta a leitura ao `IItemCategories`.
- A decisão do PO (28/11/2026) põe a composição **no item** (dono: Precificação), não no produto do Catálogo: o produto mostra a ficha do item a que está ligado.

## Critérios de aceite
1. **Aba só com a política configurada e `pricing.view`.** **Dado** um item, **quando** a política de preço existe e tenho `pricing.view`, **então** a tela do item tem a aba "Custo e preço" (`?aba=custo-preco`); sem `pricing.view`, ou com o módulo aguardando configuração, a aba não aparece e a API não devolve custo (403 `forbidden`, ou 409 `pricing_not_configured` antes da política).
2. **[Regressão `factory`] Nada muda sem configurar.** **Dado** um tenant só com o perfil `factory` (como a Konebras) e sem política, **então**: a tela do item é a de antes (sem aba nova); `GET`/`PUT` da ficha respondem **409** `pricing_not_configured` ("Configure a política de preço antes."); nenhuma linha é gravada em `cost_sheets`, `cost_sheet_lines` ou `item_prices`; o `GET` do item no Estoque é o mesmo de antes.
3. **Ficha nasce pelo tipo (sem gravar).** **Dado** um item sem ficha, **quando** abro a aba, **então** vejo uma ficha **proposta**, ainda não salva ("Ficha sugerida pelo tipo do item. Revise e salve."): revenda, matéria-prima, componente e consumo com uma linha de material "O próprio item" (quantidade 1, na base de custo); serviço com uma linha de mão de obra (1 hora, cargo a escolher); produto acabado com uma linha de material a escolher e uma de mão de obra. Ler não grava nada.
4. **Linhas por natureza, com o editor do orçamento.** **Dado** a ficha, **então** ela tem uma seção por natureza (Material, Mão de obra, Instalação, Frete, Impostos, Outros) com subtotal, e cada linha: material (item, quantidade, custo unitário), mão de obra (centro opcional, cargo, horas), instalação (instalador opcional, descrição, valor), frete/impostos/outros (descrição, valor; "Outros" exige descrição). Até 100 linhas; quantidade e horas > 0 com até 4 casas; valor ≥ 0.
5. **Custos vivos das fontes, salvo o fixado.** **Dado** uma linha de material ou mão de obra sem custo fixado, **então** o custo unitário vem **vivo** e a linha mostra a origem: "O próprio item" pela base de custo efetiva (custo médio, última compra; manual exige custo fixado), outro item com ficha → "Ficha do item" (o custo de referência dele), outro item sem ficha → a base de custo efetiva dele, cargo → "Custo-hora do cargo". **Quando** digito um custo unitário, **então** ele fica **fixado** (origem "Fixado em dd/mm/aaaa") e não acompanha mais a fonte; apagar volta ao vivo.
6. **Sem custo, sem sugerido.** **Dado** uma linha cuja fonte não tem custo (sem custo médio ou custo médio zero, sem compra, base manual sem custo fixado, cargo sem custo-hora, componente com ficha sem custo), **então** a linha mostra "Sem custo" e o custo de referência fica **ausente** ("Sem custo de referência: N linhas sem custo"), sem sugerido nem mínimo (nunca um sugerido baixo por faltar custo). Ficha sem linha também não tem custo de referência.
7. **Componente com ficha própria (até 5 níveis, ciclo recusado).** **Dado** um material que tem ficha, **então** entra o custo de referência dele, calculado do mesmo jeito, até 5 níveis abaixo do item (além disso, "Sem custo"). **Quando** salvo uma ficha cujo componente leva de volta ao próprio item (direto ou por outras fichas), **então** **422** no campo da linha ("Este item já entra na ficha de {componente}: a ficha não pode usar o próprio item por outro caminho."); mais de 5 níveis, **422** ("A ficha passa de 5 níveis de componentes.").
8. **Despesas e margem do item (exceção por item).** **Dado** a ficha, **então** o bloco "Despesas e margem" tem base de custo, % (markup ou margem, no modo da política), impostos %, comissão %, despesas variáveis %, margem mínima % e **mínimo fixo** (R$), cada um vazio = **herda** da exceção da categoria do item ou da política (mostrando o herdado e de onde vem). As regras de validação da PRC-01 (CA 8) valem sobre os valores efetivos; mínimo fixo ≥ 0.
9. **Resultado pelo motor único.** **Dado** a ficha, **então** custo de referência = soma das linhas (6 casas); sugerido = `PriceFormation.SuggestedPrice` (modo da política, % e despesas efetivos, arredondamento da política); mínimo = mínimo fixo da ficha ou `PriceFormation.MinimumPrice` com a margem mínima efetiva (sem margem mínima e sem mínimo fixo, não há mínimo); margem = de contribuição do sugerido. O resultado é recalculado pelo servidor enquanto edito (prévia, sem gravar).
10. **Gravar: versão, auditoria e `item_prices`.** **Dado** `pricing.edit`, **quando** clico "Salvar ficha", **então** a ficha é gravada (uma por item), a versão sobe (1, 2, …) com quem e quando, as linhas são substituídas, tudo auditado (antes/depois; "Histórico da ficha" na aba); o resultado vai para `pricing.item_prices` (custo de referência, sugerido, mínimo, margem, versão da ficha, data); dois saves sobre a mesma versão dão **409** `concurrency_conflict`. Sem `pricing.edit`, a aba é só leitura.
11. **[Segurança] IDOR e referências.** **Dado** um `itemId` inexistente ou excluído no Estoque do tenant (inclusive de outro tenant), **então** **404** `item_not_found` na ficha; nas linhas, item inexistente/inativo, cargo inativo, centro inativo ou terceiro sem o papel Instalador dão **422** no campo da linha, como no orçamento.
12. **Produto do Catálogo.** **Dado** um produto do Catálogo, a política configurada e `pricing.view`, **então** a tela do produto tem a seção "Custo e preço" com a ficha do item ligado (mesmo componente, mesma API); o painel de custo do Catálogo continua como está até a CAT-08.
13. **Estados, ajuda e próximo passo.** A aba tem carregando, erro (o que houve e "Tentar de novo"), ficha proposta (CA 3) e seção vazia com "Adicionar linha de …"; `Ajuda/estoque-item-custo-preco.md`; `<Dica>` em custo de referência, custo fixado, base de custo, mínimo e herança; depois de salvar: "Ficha salva (versão N)" e o próximo passo ("Ajustar a política de preço" / "Fixar o custo das linhas sem custo", quando houver); no celular (400 px), as linhas viram cartões e o resultado fica embaixo, sem rolagem horizontal.

## Permissões, eventos e tabelas
- Sem ação nova (ADR 0003): ler e prévia com `pricing.view` (ver = ver custo, D7), gravar com `pricing.edit`. Opções do editor (itens, cargos com custo-hora, centros, instaladores) em rotas do próprio `pricing`, com `pricing.view`.
- Sem evento novo (o `ItemAverageCostChanged` e o recálculo das fichas que usam o item são da PRC-05).
- Tabelas novas no schema `pricing` (migration aditiva `CostSheetsPrc02`): `cost_sheets`, `cost_sheet_lines`, `item_prices`.
- Contrato alterado: `Inventory.Contracts.IItemCategories.CategoryOfAsync` (categoria do Estoque por item).

## Telas e estados
- **Estoque → Item → aba "Custo e preço"**: bloco do resultado (custo de referência, sugerido, mínimo, margem; versão), seções por natureza (`RowsEditor`), bloco "Despesas e margem", "Salvar ficha" → "Ficha salva", "Histórico da ficha".
- **Catálogo → Produto**: seção "Custo e preço" (o mesmo componente).

## Plano de testes
- Unidade (`CostSheetRulesTests`): soma, sem custo → sem referência, herança item → categoria → política, mínimo fixo × margem mínima, ficha proposta por tipo, validações.
- Integração (`PricingCostSheetTests`, tenant só `factory`): regressão sem política (409, nada gravado, aba fora); ficha proposta; custos vivos (custo médio, última compra ausente, custo-hora), fixado, sem custo; componente com ficha e ciclo 422; versão, 409 e auditoria; `item_prices`; IDOR 404 e 422 de linha; sem `pricing.view` 403.
- Vitest: mapeamento do rascunho da ficha e rótulos de origem.
- Varreduras: `EndpointAuthorizationTests`, `Architecture.Tests`, `OpenApiDocumentTests`. Sem E2E (por feature, CLAUDE.md).

## Tarefas
- [ ] Domain: `CostSheet`, `CostSheetLine`, `ItemPrice`, `CostSheetRules` (soma, herança, proposta por tipo, validação).
- [ ] Contrato `IItemCategories.CategoryOfAsync` (Inventory).
- [ ] Application: `CostSheetService` (ler, prévia, gravar, custos vivos, recursão e ciclo), `PricingLookups` (opções do editor).
- [ ] Infrastructure: configurações EF, `IPricingDb`, auditoria; migration aditiva `CostSheetsPrc02`.
- [ ] Endpoints `/pricing/items/{itemId}/cost-sheet` (GET, PUT, POST preview) e `/pricing/options/*`.
- [ ] OpenAPI e cliente gerado.
- [ ] Front: aba no item, seção no produto, editor, resultado, estados; ajuda e `<Dica>`.
- [ ] Testes (unidade, integração, Vitest).
- [ ] Backlog, README das stories, docs 03.

## Dev Notes
- A ficha guarda **quantidades e escolhas**; o custo unitário vivo é lido na hora (contratos) e só gravado em `item_prices` (resultado) quando a ficha é salva. Mudou o custo médio ou o custo-hora: a aba mostra o novo valor na hora; o `item_prices` só é recalculado na próxima gravação até a PRC-05 trazer o job.
- "O próprio item" é a linha de material com `item_id` igual ao item da ficha: usa a base de custo, nunca a própria ficha (não é ciclo).
- Herança: ficha → exceção da categoria do item → política. O modo e o arredondamento são sempre os da política.
- Recursão: as fichas dos componentes são lidas em lotes por nível (no máximo 5 consultas), sem SQL entre schemas.
- Nada do `Commercial` muda nesta story: o orçamento só passa a copiar a ficha na PRC-03.

## Fora do escopo
- Cópia da ficha no orçamento e despesas % no orçamento: PRC-03. "Aplicar sugerido" na tabela do Catálogo: CAT-08. Bloqueio abaixo do mínimo: PRC-04. Recálculo automático e "Preços a revisar": PRC-05. Material pela estrutura padrão da Engenharia ("Usar a estrutura padrão"): ENG-03. Kit: CAT-09.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir do backlog (bloco "Pós-go-live: melhorias do produto", PRC-02), da proposta (§4, §5, §9 a §11, §14) e da PRC-01. Decisão do PO (28/11): a composição de custo fica **no item**. | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX), antes de codar.** (a) **Arquitetura** — cinco camadas no módulo `pricing` que já existe (Domain: `CostSheet`, `CostSheetLine`, `ItemPrice`, `CostSheetRules`; Application: `CostSheetService`, `CostSheetEvaluator`, `PricingLookups`; Infrastructure: configurações e auditoria; Endpoints; Contracts sem mudança); as fontes de custo e as referências das linhas vêm só por Contracts (`IItems`, `IItemCategories`, `IItemCosts`, `IPurchaseOrders`, `IHourlyCost`, `IPositions`, `IWorkCenters`, `IParties`); nenhuma SQL sai do schema `pricing`; a recursão dos componentes lê só `pricing.cost_sheets` em lotes por nível (no máximo 6 consultas); o Domain não referencia outro módulo (o tipo do item vira `CostSheetKind` na Application). A única mudança fora do Pricing é aditiva: `IItemCategories.CategoryOfAsync` no Estoque (a categoria do item não saía em nenhum contrato). Migration só com tabelas novas. (b) **Segurança** — todas as rotas no grupo com `RequireModule("pricing")`; ler, prévia e seletores com `pricing.view` (ver = ver custo, D7; o custo-hora do cargo só sai por aqui), gravar com `pricing.edit`; `Cache-Control: no-store` herdado do grupo; **IDOR**: o item é conferido no Estoque do tenant (404 `item_not_found`, inclusive excluído), e cada item, cargo, centro e instalador das linhas é conferido no dono (422 no campo, como no orçamento); limites contra abuso (100 linhas, 5 níveis, termo de busca até 100 caracteres, 20 resultados); concorrência pelo `xmin` (409) e índice único por item (duas primeiras gravações simultâneas, 409); auditoria antes/depois da ficha e das linhas (`IAuditable`), histórico pelo `/audit/CostSheet/{id}`, que já exige o módulo; `item_prices` não é auditada (é resultado, nunca digitado). Sem 2FA: a ficha não muda preço de tabela nem documento (o bloqueio pelo mínimo é da PRC-04, que reavalia). (c) **UX** — aba só quando a Precificação está configurada e a pessoa tem `pricing.view` (nada novo na Konebras); ficha proposta pelo tipo com aviso "nada foi gravado"; prévia calculada no servidor (uma fórmula só) com a origem de cada custo e "Sem custo" em destaque; campos herdados mostram o valor herdado no placeholder e de onde vem; `<Dica>` em custo de referência, mínimo, base de custo e herança; próximo passo depois de salvar (fixar o custo que falta, ajustar a política, ver o histórico); estados de carregando, erro e só leitura; a 400 px as linhas viram cartões (`RowsEditor`) e o resultado vai para uma coluna. (d) **Benchmark** (proposta §3, 27/11/2026, sem nova consulta): Omie e Bling têm custo por produto e markup, sem composição por natureza com custo-hora; nenhum dos quatro tem ficha com componente recursivo e custo vivo — fica **acima do piso**. | Claude |
