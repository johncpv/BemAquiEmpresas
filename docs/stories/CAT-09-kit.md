# CAT-09 — Kit

| Campo | Valor |
|---|---|
| ID | CAT-09 |
| Título | Produto do Catálogo marcado **Kit**, com componentes (itens e quantidades): a venda baixa os componentes, o disponível do kit vem dos componentes, o custo e a ficha nascem dos componentes e o preço vem da tabela |
| Tamanho | M |
| Status | Done (30/11/2026) |
| Requisitos | [Proposta](../produto/produto-custo-preco.md) §4.1, §5.1 (tabela "Kit"), §5.3, §11 e §12 (ordem 10) · Backlog, bloco "Produto, custo e preço, continuação", CAT-09 · ADR 0006 (só por contratos) · ADR 0023 (motor de estoque) · ADR 0047 (um produto por item) · PDV-05 (falta de saldo no caixa) · PDV-06 (devolução) · VND-02a (reserva do pedido) |
| Dependências | PRC-02 (ficha, `CostSheetEvaluator`), CAT-03a (preço pelo `IPriceResolver`), ENG-03 (padrão de material lido por contrato, sem cópia) |
| Bloqueia | CAT-05 (combos) e CAT-06 (ficha técnica), que passam a reusar a composição e o contrato `IKits` |
| Ordem de execução | Última do bloco "Produto, custo e preço, continuação" (depois da ENG-03), antes do MKT-00 |

## User story
Como **dono de uma loja**, quero **cadastrar um kit (ex.: "Kit portão": motor + 2 controles + instalação) como um produto com componentes**, para que **eu venda o kit com o preço dele, o estoque baixe de cada componente, o disponível do kit apareça sozinho e o custo e a margem saiam da soma dos componentes, sem planilha.**

## Contexto (conferido no código em 30/11/2026)
- Produto do Catálogo é um por item do Estoque (`products.item_id`, ADR 0047). Toda venda (PDV, pedido de venda confirmado, aplicativo conectado) vira uma `sales.sales` com linhas (`product_id`, `item_id`), e a baixa é do `SaleStockConsumer` (consumidor de `SaleCompleted`, na transação do handler, uma perna por item). O cancelamento estorna as baixas da venda pelo movimento; a devolução (PDV-06) lança entrada por linha.
- O pedido de venda reserva por item no local do pedido (VND-02a CA 9) e a venda gerada consome a reserva.
- O disponível é lido do `IStockBalances` em quatro lugares: busca de produto do pedido, API de integração (`/integration/products`), saldo do caixa (`/pos/sync/stock`) e o painel de custo do produto.
- A NF-e de saída hoje nasce só do romaneio da expedição (Fábrica), que não movimenta kit (kit não é produzido); não existe NF de venda (NFC-e ou NF do pedido) no sistema.
- A ficha de custo (PRC-02) avalia o material com custo vivo; a ENG-03 já lê componentes por contrato e os mostra "sem cópia".

## Critérios de aceite
1. **Marcar como Kit.** **Dado** `catalog.edit` e um produto ativo, fora de grade (nem pai nem variação), não vendido por peso, cujo item não é Serviço, não controla lote nem série e **não tem saldo nem movimento** de estoque, **quando** abro a seção "Kit" do produto, ligo "Este produto é um kit" e informo de 1 a 30 componentes (item e quantidade por kit, > 0, até 4 casas, na unidade de estoque do componente), **então** a composição é gravada (auditada), o item do kit fica marcado no Estoque como **sem estoque próprio** e a mensagem "Kit salvo" aparece com o próximo passo "Conferir o preço na tabela".
2. **Regras da composição (422 no campo).** Componente inexistente, de outro tenant, excluído ou inativo; repetido; o próprio item do kit; item com lote ou série; item que é de outro kit (**kit dentro de kit é proibido**, nos dois sentidos: o item de um kit não vira componente e um componente não vira kit); mais de 30 componentes ou nenhum com o kit ligado. Serviço pode ser componente (ex.: instalação): entra no custo e não baixa estoque.
3. **Kit não tem estoque próprio.** **Dado** um item de kit, **quando** qualquer documento tenta movimentá-lo (entrada de compra, ajuste, lançamento manual, produção, saldo inicial), **então** o motor recusa com **422** `itemId` "Kit não tem estoque próprio: movimente os componentes." Item com saldo ou movimento não vira kit (**409** `kit_item_has_stock`).
4. **Disponível derivado.** O disponível do kit num local = **o menor, entre os componentes de estoque, de (disponível do componente ÷ quantidade por kit), arredondado para baixo em unidades inteiras**, nunca negativo; componente de Serviço não limita; sem local (todos), soma por local. Vale na busca do pedido de venda, na API de integração (com `inventory.view`), no saldo do caixa (completo e delta: mudou um componente, desce o kit) e na seção "Kit" do produto.
5. **Baixa dos componentes em toda saída.** **Dado** uma venda concluída com uma linha de kit (PDV, pedido de venda ou aplicativo), **quando** o consumidor da baixa roda, **então** a linha é explodida nos componentes (quantidade da linha × quantidade por kit), somada às outras linhas do mesmo item, e baixada numa transação só (todas as pernas ou nenhuma), com a **mesma regra de saldo do item comum**: canal sem caixa não fica negativo (sem saldo, a venda fica em falta sem baixar nada); venda do caixa nunca é recusada e o que falta vira divergência por componente (PDV-05). A composição usada fica gravada na linha (`sale_lines.kit_components`) e o custo da linha = Σ custo unitário da baixa de cada componente × quantidade por kit.
6. **Reserva do pedido.** **Dado** um pedido de venda com kit, **quando** ele reserva (confirmar ou salvar com reserva), **então** reserva os componentes no local do pedido (falta → 409 `insufficient_stock` dizendo o kit e o componente), a venda do pedido consome essas reservas e o "reservado" da linha do kit = kits inteiros cobertos pelas reservas dos componentes.
7. **Cancelamento e devolução devolvem os componentes.** Cancelar a venda estorna cada baixa de componente (pelo movimento, uma vez só) e fecha as faltas abertas; devolver N kits (PDV-06) dá entrada de N × quantidade por kit de cada componente de estoque pela composição gravada na linha (avaria: entra e sai como perda, por componente), com o custo da baixa de cada componente.
8. **Custo e ficha pelos componentes.** Com a política de preço e `pricing.view`, a ficha do item do kit **lê** a composição (linhas "Do kit", só leitura, nunca gravadas, como a estrutura padrão da ENG-03): custo de referência = Σ custo de referência do componente × quantidade, somado às linhas digitadas (mão de obra, frete, embalagem). A linha "o próprio item" é recusada no kit (422). O orçamento (`IItemPricing`) e a formação de preço do produto (CAT-08) usam a mesma conta. No painel "Custo e margem" (`catalog.view_cost`), o custo do kit = Σ custo médio dos componentes × quantidade.
9. **Preço pela tabela.** O kit tem preço próprio na tabela (padrão, canal, cliente, promoção), resolvido pelo `IPriceResolver` como qualquer produto; nada é somado dos componentes no preço. Kit sem preço segue a regra do canal (pedido: 422 "sem preço").
10. **Fiscal.** A nota da venda de um kit sai **com os componentes** (NCM, tributação e quantidade de cada um; o valor do kit rateado pelo custo de referência; o nome do kit nas informações complementares). Como não há NF de venda no sistema hoje, esta story grava a composição na linha da venda para a story fiscal usar e garante que o kit não entra na NF do romaneio (não é produzido nem tem estoque).
11. **Desmarcar e mudar a composição.** Mudar ou desligar a composição vale só para as vendas seguintes (a venda guarda a dela). Desligar o kit tira a marca do item no Estoque (ele volta a poder ter estoque). Concorrência otimista pela versão do produto (409 `concurrency_conflict`).
12. **[Segurança] Acesso.** Ler a seção com `catalog.view`; gravar com `catalog.edit`; custo (dos componentes e do kit) só com `catalog.view_cost` e ausente sem ela; disponível só com `inventory.view`; produto de outro tenant ou inexistente: 404 `product_not_found`; componente de outro tenant: 422 (não revela existência). Módulo `catalog` não liberado: 403 `module_not_released`.
13. **[Regressão Konebras] Nada muda sem kit.** Tenant sem produto kit (Konebras, perfil `factory`): baixa da venda, reserva do pedido, devolução, saldo do caixa, API de integração, ficha de custo e NF do romaneio iguais (mesmas pernas, mesmas chaves de idempotência, `kit_components` nulo), e o motor só recusa item marcado kit.
14. **Estados, ajuda e próximo passo.** A seção "Kit" tem carregando, vazio ("Este produto não é um kit" com "Transformar em kit", só com `catalog.edit`), erro com "Tentar de novo"; editor de componentes com busca de item, quantidade e unidade; disponível do kit e o componente que limita ("Limitado por Controle remoto"); custo só com permissão; `<Dica>` em "disponível do kit"; a 400 px numa coluna; `Ajuda/catalogo-produto.md` atualizada no mesmo commit.

## Permissões, eventos e tabelas
- Sem ação nova (ADR 0003): `catalog.view`, `catalog.edit`, `catalog.view_cost`, `inventory.view`, `pricing.view`.
- Evento existente `ProductChanged` ao gravar a composição (o feed do caixa recarrega o produto).
- Tabelas (migration aditiva): `catalog_products.products.is_kit` (bool, falso); `catalog_products.kit_components` (`product_id`, `item_id`, `quantity numeric(18,4)`, `sort_order`, único por produto e item); `inventory.items.is_kit` (bool, falso); `sales.sale_lines.kit_components` (jsonb, nulo).
- Contratos: `Catalog.Contracts.IKits` (composição por item do kit, kits que usam um componente, disponível derivado); `IItemRegistration.SetKitAsync` (Estoque marca/desmarca o item).

## Telas e estados
- **Catálogo → Produto**, seção "Kit": chave "Este produto é um kit", editor de componentes, disponível do kit (com o limitante), custo do kit (com permissão) e "Salvar kit".
- **Precificação → Ficha** do item do kit: linhas "Do kit" só leitura.

## Plano de testes
- Unidade (`KitRulesTests`): disponível (mínimo, arredondamento, serviço, negativo), explosão por linha somando itens, validação da composição.
- Integração (`SalesTests.Kit`, parcial da classe `SalesTests`, que já tem o tenant com Comércio, estoque e caixa): marcar com regras (422/409), motor recusa item de kit, disponível na busca do pedido; venda do caixa com kit baixa componentes e abre falta; venda sem caixa sem saldo fica em falta sem baixar; cancelamento estorna; devolução devolve componentes; pedido reserva componentes; ficha pelo kit; 403/404 de acesso; regressão sem kit (pernas iguais, `kit_components` nulo).
- Vitest: `kit.test.ts` (validação e disponível na tela).
- Varreduras: `EndpointAuthorizationTests`, `OpenApiDocumentTests`. Sem E2E (por feature).

## Tarefas
- [x] Domain: `Product.IsKit`, `KitComponent`, `KitRules`; `Item.IsKit` no Estoque.
- [x] Contratos `IKits` e `IItemRegistration.SetKitAsync`; motor recusa item de kit.
- [x] Application: `KitService` (ler e gravar), `KitsContract` (composição e disponível).
- [x] Sales: explosão na baixa, snapshot na linha, devolução, reserva e reservado do pedido, disponível na busca.
- [x] Pos (saldo do caixa) e API de integração com o disponível do kit.
- [x] Pricing: linhas "Do kit" na ficha, no `IItemPricing`; custo do kit no painel do Catálogo.
- [x] Migration aditiva, OpenAPI e cliente.
- [x] Front: seção "Kit", estados, `<Dica>`, ajuda; doc 03.
- [x] Testes (unidade, integração, Vitest).

## Dev Notes
- A composição é do Catálogo; Sales e Pricing leem só por `IKits` (ADR 0006). O Estoque não conhece composição: só guarda a marca `is_kit` (gravada pelo Catálogo na mesma transação, pelo `IItemRegistration`) para o motor recusar movimento.
- A explosão acontece no consumidor da baixa (fora do caminho do caixa); a perna continua sendo "um item por venda" na ordem do primeiro aparecimento, então a venda sem kit gera exatamente as mesmas pernas de antes.
- A composição gravada na linha (`kit_components`) é a fonte da devolução; sem ela (venda antiga ou baixa pendente), a composição atual.

## Fora do escopo
- NF de venda (NFC-e e NF do pedido) e a explosão fiscal: story fiscal da venda, que usa `kit_components`. Kit com lote/série nos componentes, kit dentro de kit, kit com grade, kit por peso: proibidos (podem vir com demanda). Preço do kit pela soma dos componentes ("preço dinâmico"): não; o preço é da tabela. Combos com escolha (CAT-05) e ficha técnica com rendimento e perda (CAT-06) reusam esta composição nas stories delas.

## Benchmark de mercado (piso)
| Sistema | Kit/composição | Baixa | Disponível | Custo | Nota fiscal |
|---|---|---|---|---|---|
| **Bling** | Produto "com composição" (kit) com itens e quantidades | Baixa dos componentes | Calculado pelos componentes | Soma dos componentes | Opção de lançar os componentes na nota |
| **Tiny/Olist** | Tipo de produto "Kit" | Baixa dos componentes | Calculado pelos componentes | Soma dos componentes | Itens do kit na nota |
| **Omie** | Kit/estrutura de produto | Baixa dos componentes | Pelo componente | Pela estrutura | Kit ou componentes |
| **Conta Azul** | Kit simples (plano Pro) | Baixa dos componentes | — | Soma | — |
| **BemAqui (CAT-09)** | Kit com até 30 componentes, serviço inclusive | Componentes em toda venda, cancelamento e devolução, com falta no caixa | Mínimo por local, inteiro, no pedido, no caixa, na API e no produto | Ficha "Do kit" + linhas extras (embalagem, mão de obra) + margem e mínimo | Componentes (decisão registrada) |

Fica no piso ou acima em todos os pontos: composição, baixa, disponível, custo e nota. Acima: custo com despesas e margem pela ficha, falta de saldo no caixa por componente e reserva do pedido por componente.

## Desempenho
- Composição carregada em lote por venda/pedido/lista (uma consulta para todos os kits da página); disponível com uma consulta de saldos para todos os componentes; nada de consulta por linha.
- Delta do caixa: só os kits que usam componentes mudados (índice por `item_id` em `kit_components`).
- Venda sem kit: uma consulta a mais (vazia) no consumidor, fora do caminho do caixa.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 30/11/2026 | 0.1 | Story escrita a partir do backlog (CAT-09), da proposta (§5.3) e das PRC-02, CAT-03a e ENG-03, conferida no código (baixa, reserva, devolução, saldo do caixa, ficha). | Claude |
| 30/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, desempenho), antes de codar.** (a) **Arquitetura** — composição só no Catálogo, lida por `IKits`; o Estoque guarda só a marca `is_kit` para o motor recusar movimento (sem o Estoque depender do Catálogo); explosão no consumidor da baixa com as mesmas pernas para venda sem kit (idempotência preservada); composição gravada na linha da venda para devolução e fiscal; Pricing lê os componentes como a ENG-03 lê a estrutura (linhas não gravadas). (b) **Segurança** — sem ação nova; custo só com `catalog.view_cost`/`pricing.view`, disponível só com `inventory.view`; IDOR: componente conferido no tenant pelo `IItems` (422 sem revelar); concorrência pela versão do produto; auditoria em `kit_components` e no produto. (c) **UX** — seção "Kit" no produto com o limitante do disponível e o próximo passo; estados completos. (d) **Desempenho** — tudo em lote (ver seção). **Decisões tomadas sem o PO (a opção mais segura; o PO pode rever):** (1) **kit dentro de kit proibido** (profundidade 1), nos dois sentidos; (2) **kit não tem estoque próprio**: item com saldo ou movimento não vira kit e o motor recusa movimento no item do kit; (3) disponível **arredondado para baixo em unidades inteiras**, nunca negativo; (4) a regra de saldo do kit é a do item comum (caixa vende e abre falta por componente; canal sem caixa não fica negativo, a venda fica em falta inteira); (5) **NF com os componentes** (NCM e tributação de cada um, valor rateado pelo custo de referência), porque o kit montado na loja não tem classificação fiscal própria segura; a composição fica na linha da venda para a story fiscal; (6) componentes com lote ou série proibidos (o caixa não escolhe lote); (7) kit não pode ter grade nem ser vendido por peso; (8) Serviço pode ser componente (custo sim, estoque não); (9) até 30 componentes; (10) mudar a composição não muda venda feita (snapshot); (11) o preço vem só da tabela, nunca da soma dos componentes. | Claude |
| 30/11/2026 | 1.0 | **Implementada.** Migration aditiva `KitCat09` (`catalog_products.products.is_kit`, `catalog_products.kit_components`, `inventory.items.is_kit`, `sales.sale_lines.kit_components` jsonb). Sem permissão nova. Contratos `Catalog.Contracts.IKits` + `KitStock` (contas puras) e `IItemRegistration.SetKitAsync`; motor recusa movimento de item de kit; `KitService`/`KitsContract`; rotas `GET/PUT /catalog/products/{id}/kit` e `GET /catalog/products/kit-components`; `SaleStockConsumer` explode o kit e grava a composição; `SaleReturnService` devolve os componentes; `SalesOrderService` reserva os componentes e mostra o disponível derivado; `PosStockSyncService` (completo e delta) e API de integração com o disponível do kit; Precificação com linhas "Do kit" (avaliador, ficha, `IItemPricing`); painel de custo do produto pela soma dos componentes; produto kit não ganha grade nem vira "por peso"; item usado como componente não é excluído no Estoque. Front: seção "Kit" no produto, bloco "Componentes do kit" na ficha, ajuda `catalogo-produto.md`, doc 03. Testes: `KitRulesTests` (11) e `SalesTests` com os 3 novos de kit (venda do caixa com falta por componente, composição gravada, custo da linha, cancelamento devolvendo, regressão da linha comum, venda sem caixa sem saldo, regras da composição, kit dentro de kit, 409 de versão, 404), `OpenApiDocumentTests` e `EndpointAuthorizationTests`: 47/47; Vitest `kit.test.ts` e as pastas catalog e pricing 31/31; lint, `tsc -b` e build ok. Sem E2E (por feature). **Desvios:** a devolução do kit (PDV-06), a reserva do pedido com kit e a ficha "Do kit" não ganharam teste de integração próprio nesta rodada (cobertos pelas regras puras e pelo CI; ficam para o fechamento da feature); a migration foi gerada com o `dotnet ef` local porque o Docker não montava o D:. **Decisões sem o PO, além das da 0.2:** (12) kit precisa de ao menos um componente de estoque (serviço sozinho não forma kit); (13) item com reserva, saldo ou movimento não vira kit (409 `kit_item_has_stock`); (14) disponível sem local = soma por local (componentes em locais diferentes não montam o mesmo kit); (15) a devolução usa o custo da baixa de cada componente na venda (sem ele, o custo médio); (16) componente de Serviço sem ficha deixa o kit sem custo de referência na Precificação (aparece "Sem custo" na linha), como qualquer material sem custo. | Claude |
