# ADR 0061 — OS do conjunto fabricado: OS de fabricação sem item de projeto, plano e custo

| Campo | Valor |
|---|---|
| Status | **Aceita (06/12/2026).** Proposta em 05/12/2026; o PO aprovou as oito recomendações (todas as opções (a) de "Decisões para o PO") depois da explicação pelo exemplo do elevador (seção "Exemplo") |
| Desbloqueia | [CFG-05b](../stories/CFG-05b-estrutura-de-componente-e-os-dos-conjuntos.md), Parte B ("Gerar OS dos conjuntos"); fecha a pendência **P-36** de [06-pendencias-riscos.md](../06-pendencias-riscos.md) |
| Contexto de produto | [Plano do configurador](../produto/configurador/00-plano.md) §6 e §9.2 · [Modelo de dados do configurador](../produto/configurador/02-modelo-de-dados.md) §3 · [Revisão](../produto/configurador/05-revisao.md) A-13 · [CFG-05a](../stories/CFG-05a-como-e-suprido-fabricado-comprado.md) ("Como é suprido", já na main) |
| Altera | ADR 0029 (planejamento finito) §3 e §4, com adendo; ADR 0025 (custo real do projeto) §1 e §2, com adendo |
| Relacionadas | ADR 0006 (módulos só por contratos, outbox), 0019 (§2 concorrência), 0023 (motor de estoque, reservas), 0046 (módulo liberado), 0059 (configurador: a CFG-05b **não** depende dele) |

## Contexto

A fábrica sob encomenda monta o produto da obra a partir de conjuntos que ela mesma fabrica (quadro, cabine, chassi, porta). Com a CFG-05a, o item já diz se é **Comprado** ou **Fabricado**, e a falta de fabricado sai da compra automática e vai para a lista "Fabricados em falta" do PCP. Falta o passo seguinte: transformar essa falta numa OS do conjunto, ligada à OS que vai consumi-lo.

Conferido no código em 05/12/2026 (origin/main `9298d1e5`):

- **Banco.** `production.production_orders` serve à fabricação e à instalação. O `CHECK` `ck_production_orders_fabrication` exige, quando `type = 'Fabrication'`: `installer_id IS NULL AND contract_value IS NULL AND project_item_id IS NOT NULL AND quantity IS NOT NULL AND quantity > 0` (`ProductionOrderConfigurations.cs:18-19`). Há o índice único parcial `ux_production_orders_fabrication_item (project_item_id) WHERE type = 'Fabrication' AND status <> 'Cancelled'` (uma OS por item de projeto, D14).
- **Contrato.** `ProductionOrderInfo.ProjectItemId` é `Guid` (não anulável); `ProductionOrdersContract` preenche com `GetValueOrDefault()`. Quem lê recebe `Guid.Empty` em silêncio se a OS não tiver item.
- **Plano (ADR 0029).** `ScheduleInputBuilder` monta a OS sem item com sequência **0** (`:41` e `:46`); o `FiniteScheduler` ordena por posição do projeto, sequência do item e número (`FiniteScheduler.cs:143-144`) e coloca as etapas de cada OS em sequência, sem nenhuma dependência entre OS.
- **Custo (ADR 0025).** `LaborCostConsumer` e `MaterialCostConsumer` (Commercial) gravam na razão `commercial.project_costs` todo apontamento (`LaborEntryClosed`, com `ProjectId`) e toda baixa ou devolução de material (`StockIssued`/`StockReturned`, com `ProjectId` e `ProductionOrderId`). A conclusão da OS dá entrada do produto no estoque ao custo da OS (mão de obra + material, PRD-06a2), num movimento `Production`, que **nunca** entra no custo do projeto.
- **Romaneio.** `FinishedGoodsStockService` considera "pronto para expedir do projeto" toda entrada `Production` com `project_id` (menos as saídas `Shipment`) e toda série `InStock` com projeto. A baixa por requisição para outra OS **não** abate esse saldo.
- **Projeto fabricado.** `FabricationCompletionConsumers` marca o projeto como `Fabricated` (e libera parcelas "fabricação concluída") quando **todas** as OS de fabricação não canceladas do projeto estão concluídas.

## Problema

A Parte B da CFG-05b precisa de uma OS de fabricação que **não nasce de item de projeto**, mas de uma linha da BOM liberada de outra OS. Isso esbarra em quatro pontos, todos registrados na história e na revisão A-13:

1. **Esquema.** O `CHECK` proíbe OS de fabricação sem item de projeto. Mudar o `CHECK` é alterar uma restrição em todos os bancos de tenant: migration não aditiva, que pela regra do repositório pede ADR.
2. **Plano.** A OS sem item entra na fila com sequência 0, sem relação com a montagem que depende dela. A previsão do projeto pode sair otimista: a montagem aparece planejada antes de o conjunto existir.
3. **Custo contado duas vezes** (CA B-8). Apontamentos e baixas na OS do conjunto lançam no projeto; a conclusão põe o conjunto no estoque ao custo de produção, e a baixa dele para a OS de origem lança de novo `StockIssue` ao custo médio, que já contém o primeiro valor.
4. **Leitores que supõem o item de projeto.** Além dos quatro citados na história, o levantamento achou dois efeitos que a história não previa: o conjunto concluído apareceria **no romaneio** como produto acabado do projeto, e uma OS do conjunto aberta **seguraria o "Projeto fabricado"** e a liberação da parcela ligada a ele.

## Opções

### Eixo 1 — Como a OS do conjunto existe no banco

**1A. Herdar o `project_item_id` da OS de origem (a mais conservadora no esquema).** O `CHECK` fica como está; muda só o índice único, que ganha `AND parent_order_id IS NULL`.
- Prós: não toca o `CHECK`; nenhum leitor recebe item nulo.
- Contras: troca de índice também não é aditiva (drop e create). Pior: quebra em silêncio todo leitor que trata item de projeto e OS como 1 para 1. Verificado: a sugestão de roteiro usa o `RoutingTemplateId` do item de projeto (`FabricationOrderService.Steps.cs:67`) e sugeriria o roteiro do produto final para o conjunto; "Criar pelo memorial" (`BomService.Configuration.cs:31` e `:64`) ofereceria o memorial do produto final como BOM do conjunto; o resumo do projeto em PDF (`ProjectSummaryPdf.cs:138`) e a lista da OS mostrariam o conjunto com a descrição do produto vendido; `BomService.Configuration.cs:125` passaria a achar várias OS para o mesmo item. Erro de BOM e de roteiro vira erro de material e de custo.
- Avaliação: **descartada**. Economiza uma linha de migration e cria defeitos que não dão erro.

**1B. OS sem item de projeto, com `parent_order_id`; o `CHECK` passa a exigir exatamente um dos dois (recomendada).**
- Prós: o modelo diz o que é: OS de item de projeto ou OS de conjunto, nunca as duas coisas. O índice único por item continua igual (no PostgreSQL, `NULL` não colide em índice único), então nenhuma regra de "uma OS por item" muda. O `CHECK` novo é **mais permissivo** que o atual para as linhas existentes (todas têm item e nenhuma tem pai), logo nenhuma linha é rejeitada e nenhum dado é reescrito. Os leitores que precisam do item passam a ver `null` de forma explícita, porque o contrato muda de tipo e o compilador aponta cada um.
- Contras: migration não aditiva (troca do `CHECK`); mudança de tipo no contrato `ProductionOrderInfo` obriga a revisar todos os leitores (lista abaixo).

**1C. Criar um item de projeto para cada conjunto.**
- Prós: nenhuma mudança na Produção.
- Contras: o item de projeto é comercial (vem do orçamento e do contrato, alimenta nota, parcela, Projeto 360 e `ProjectItemCreated`, que gera OS sozinho). Um conjunto interno viraria linha do que foi vendido. Mistura fabricação com venda e exige mudança no Commercial maior que a da Produção.
- Avaliação: **descartada**.

(Uma quarta, tabela própria `component_orders`, foi afastada sem detalhar: duplicaria etapas, apontamentos, qualidade, conclusão e Kanban, que a história exige iguais aos da OS comum.)

### Eixo 2 — Como a OS do conjunto entra no plano finito (ADR 0029)

**2A. Fora do plano, com aviso.** A OS do conjunto não entra no `ScheduleInputBuilder`; a tela avisa "sem previsão".
- Prós: nenhuma mudança no motor.
- Contras: a carga do conjunto some da capacidade dos centros; o plano promete horas que estão ocupadas. Piora a previsão de todos os projetos, não só deste.
- Avaliação: **descartada**.

**2B. Sequência herdada, sem dependência (a mais conservadora no motor).** A OS do conjunto herda a sequência do item da OS raiz e é ordenada **antes** dela (e o conjunto do conjunto, antes do conjunto). A tela avisa quando a previsão de término do conjunto passa do início da etapa de referência da OS de origem (é o texto atual do CA B-9).
- Prós: mudança pequena (uma chave de ordenação); a carga entra na capacidade; o conjunto recebe a prioridade do projeto.
- Contras: a OS de origem continua prevista como se o conjunto já existisse; o aviso aparece, mas a data prevista do projeto (`project_forecasts`) pode sair otimista, e é ela que alimenta o risco e o aviso ao cliente.

**2C. Sequência herdada e precedência "conjunto antes da etapa de referência" (recomendada).** Como a 2B, e a etapa de referência da OS de origem (e as seguintes) não começa antes do dia útil seguinte ao término previsto das suas OS de conjunto abertas. Etapa já em andamento não é empurrada; quando o conjunto termina depois do início dela, a tela avisa (é o caso que a 2B só avisa).
- Prós: previsão do projeto realista; o motor continua guloso e para frente (a ordenação já garante que o conjunto é colocado antes da origem, então a precedência é só um "não antes de" no lugar da etapa). Conjunto sem previsão (sem centro) deixa a origem sem previsão com o motivo "Aguarda a OS do conjunto X", o que é verdade.
- Contras: mexe no `FiniteScheduler` (entrada ganha `ParentOrderId` e profundidade) e pede testes novos do motor. A previsão de alguns projetos pode piorar no primeiro recálculo, porque passa a ser honesta.

**Etapa de referência.** A BOM não diz em que etapa o conjunto é consumido. Duas possibilidades: **(i)** a primeira etapa ainda não iniciada da OS de origem (simples, conservadora: supõe que o conjunto é preciso já no começo do que falta); **(ii)** marca opcional "usa os conjuntos" na etapa do roteiro (mais precisa, mas é cadastro novo no roteiro, fora do escopo da CFG-05b). Recomendação: (i) agora, (ii) como melhoria se o PCP achar o plano pessimista.

### Eixo 3 — Custo do projeto sem dupla contagem (CA B-8)

**3A. A OS do conjunto não lança no projeto; o custo chega pela baixa do conjunto na OS de origem (opção (a) da história, recomendada).** O `LaborCostConsumer` e o `MaterialCostConsumer` ignoram eventos cuja OS tem `ParentOrderId` (consulta pelo `IProductionOrders`, que o Commercial já usa). O custo da OS do conjunto vai para o estoque na conclusão (como já acontece com toda OS) e entra no projeto uma vez, como `StockIssue`, quando a OS de origem baixa o conjunto.
- Prós: nenhum tipo novo de movimento nem de fonte na razão; respeita a ADR 0025 ("`Production` nunca entra no custo do projeto"); sobra de conjunto fica no estoque e não pesa no projeto; o mesmo mecanismo vale para o conjunto do conjunto.
- Contras: (1) enquanto o conjunto não é consumido, o realizado do projeto não mostra o que já se gastou nele; (2) o projeto recebe o **custo médio** do conjunto, não o custo exato da OS, se havia saldo anterior do mesmo item a outro custo; (3) OS do conjunto **cancelada** depois de apontamentos teria custo que não vai a lugar nenhum.
- Mitigações propostas: (1) linha informativa **"Em conjuntos (em produção)"** no Projeto 360, lida na hora pela Produção (horas apontadas a custo + material baixado nas OS de conjunto abertas do projeto), fora do realizado, como já é o custo da não conformidade; (2) aceito como limitação e explicado na ajuda; o custo por lote fica para depois; (3) no cancelamento da OS do conjunto, o Commercial recompõe para o projeto, pelas fontes de sempre (`Labor`, `StockIssue`, `StockReturn`), os lançamentos que tinha ignorado, porque o gasto deixou de ter destino no estoque (mesmo mecanismo da recomposição da ADR 0025 §3, idempotente pela chave `(source, source_id, seq)`).

**3B. A OS do conjunto lança no projeto; a baixa do conjunto para a OS de origem não lança (opção (b) da história).**
- Prós: o realizado mostra o gasto do conjunto na hora.
- Contras: a baixa precisa saber que aquela unidade veio de OS do mesmo projeto. Com saldo misturado (parte do conjunto feito para este projeto, parte de estoque antigo ou de outro projeto), não há como dizer quanto da baixa é "transferência interna" sem custo por lote; sobra de conjunto produzido fica contada no projeto mesmo indo para o estoque; devolução e estorno pedem regra própria. Cria um tipo novo de baixa no Estoque.
- Avaliação: **descartada** pela ambiguidade do saldo misturado.

**3C. Lança dos dois lados e credita na conclusão.** A OS do conjunto lança no projeto; a conclusão lança um crédito igual ao valor da entrada no estoque; a baixa na origem lança de novo, ao custo médio.
- Prós: realizado sempre atualizado e certo no fim.
- Contras: contraria a ADR 0025 §1 (o movimento `Production` passa a entrar no custo); fonte nova na razão, estorno da conclusão com regra própria; o realizado "cai" entre a conclusão e a baixa, o que confunde quem lê.
- Avaliação: possível, mas mais cara que 3A com a linha informativa, para o mesmo ganho de leitura.

### Eixo 4 — Estoque do conjunto concluído (achado do levantamento)

A conclusão hoje lança a entrada `Production` **com o projeto** e cria as séries com o projeto. Para o conjunto, isso o faria aparecer como produto acabado pronto para expedir no romaneio, e o saldo nunca seria abatido pela baixa na OS de origem.

- **4A (recomendada).** A entrada e as séries da OS do conjunto são lançadas **sem projeto** (estoque geral), com `production_order_id` e o número da OS como origem, para a rastreabilidade. Na mesma transação, a reserva da linha da BOM da OS de origem é atendida primeiro com essa entrada ("reserva dirigida"), antes da reconciliação comum.
- **4B.** Entrada com projeto e filtro no `FinishedGoodsStockService` para ignorar OS de conjunto. Funciona para o romaneio, mas deixa o saldo "do projeto" errado em qualquer outro leitor futuro. Descartada.

Sem a reserva dirigida, a reconciliação comum pode entregar o conjunto recém-feito a outra OS com prioridade maior, e a OS de origem continua em falta. A reserva dirigida é uma decisão de negócio (ver Decisões para o PO).

## Recomendação

**1B + 2C (etapa de referência (i)) + 3A com a linha informativa e a recomposição no cancelamento + 4A com reserva dirigida.**

A OS do conjunto é uma OS de fabricação comum, sem item de projeto e com OS pai; o `CHECK` passa a exigir **exatamente um** dos dois. Ela entra no plano com a prioridade do projeto, logo antes da OS que a consome, e a OS de origem não é planejada antes de o conjunto ficar pronto. O custo dela fica no estoque e chega ao projeto uma vez, na baixa; enquanto isso, o Projeto 360 mostra o valor em produção como linha informativa. O conjunto concluído vai para o estoque geral e é reservado primeiro para a OS de origem.

## Decisão

### 1. Esquema e migration (Production) — a única parte não aditiva

Migration EF `ComponentOrders` no esquema `production`, aplicada pelo `TenantMigrator` em todos os bancos de tenant, numa transação:

1. `ALTER TABLE production.production_orders ADD COLUMN parent_order_id uuid NULL, ADD COLUMN parent_bom_line_id uuid NULL, ADD COLUMN component_seq smallint NULL;`
   - `parent_order_id`: a OS de origem (FK para `production_orders(id)`, `ON DELETE RESTRICT`; mesma tabela e mesmo módulo).
   - `parent_bom_line_id`: a linha da BOM liberada da OS de origem que gerou a OS (sem FK: a BOM é da Engenharia; ADR 0006). A história chama esta coluna `parent_bom_line_item_id`; o nome correto é o da linha, não o do item.
   - `component_seq`: 1 na primeira geração, 2, 3… em cada "Gerar o complemento" (CA B-4).
2. `ALTER TABLE … ADD CONSTRAINT ck_production_orders_component CHECK (parent_order_id IS NULL OR (type = 'Fabrication' AND parent_order_id <> id AND parent_bom_line_id IS NOT NULL AND component_seq >= 1));`
3. **Troca do `CHECK` existente** (`DROP CONSTRAINT` e `ADD CONSTRAINT` com o mesmo nome, na mesma transação):
   - hoje: `type <> 'Fabrication' OR (installer_id IS NULL AND contract_value IS NULL AND project_item_id IS NOT NULL AND quantity IS NOT NULL AND quantity > 0)`
   - passa a: `type <> 'Fabrication' OR (installer_id IS NULL AND contract_value IS NULL AND (project_item_id IS NULL) <> (parent_order_id IS NULL) AND quantity IS NOT NULL AND quantity > 0)`
4. `CREATE UNIQUE INDEX ux_production_orders_component ON production.production_orders (parent_order_id, product_id, component_seq) WHERE parent_order_id IS NOT NULL AND status <> 'Cancelled';` (idempotência e concorrência do CA B-2 e B-4; a chave de idempotência da requisição continua no endpoint).
5. `CREATE INDEX ix_production_orders_parent ON production.production_orders (parent_order_id) WHERE parent_order_id IS NOT NULL;`
6. `ux_production_orders_fabrication_item` **não muda**.

**Dados existentes, sem perda.** Nenhum `UPDATE`. Toda linha de fabricação existente tem `project_item_id` preenchido (o `CHECK` atual garante) e passa a ter `parent_order_id` nulo, o que satisfaz `(project_item_id IS NULL) <> (parent_order_id IS NULL)`; as linhas de instalação não são tocadas pelo `CHECK` de fabricação. O `ADD CONSTRAINT` valida a tabela inteira (varredura de alguns milhares de linhas por tenant, segundos). Antes do `DROP`, a migration roda uma consulta de conferência (`SELECT count(*) … WHERE type = 'Fabrication' AND project_item_id IS NULL`) e aborta com mensagem clara se achar alguma linha, o que só aconteceria com dado corrompido.

**Volta atrás.** O `Down` restaura o `CHECK` antigo e só roda se não houver OS de conjunto (falha de propósito se houver, para não apagar OS com apontamento). O plano de volta é **só de aplicação**: a imagem anterior roda sobre o esquema novo (colunas anuláveis e desconhecidas pelo modelo antigo; os leitores antigos já toleram item nulo com `GetValueOrDefault`), então reverter o deploy não exige reverter a migration.

**Teste da migration (CA B-10):** sobre base com OS de fabricação em todos os estados, de instalação e canceladas: a migration roda, nenhuma linha muda (comparação antes e depois), o `CHECK` novo recusa OS de fabricação sem item e sem pai e com os dois, e aceita cada um sozinho.

### 2. Contrato
- `ProductionOrderInfo.ProjectItemId` passa de `Guid` a `Guid?`; ganha `ParentOrderId` (`Guid?`) e `ParentOrderNumber` (`string?`). A mudança de tipo é de propósito: o compilador aponta cada leitor, e nenhum recebe `Guid.Empty` em silêncio.
- `ProductionOrderCompleted` e `ProductionOrderCompletionReversed` ganham `ParentOrderId` (`Guid?`, padrão nulo), para o consumidor do "Projeto fabricado" (§5) decidir sem consulta extra.

### 3. Plano finito (adendo à ADR 0029 §3 e §4)
- `ScheduleOrderInput` ganha `ParentOrderId` e `Depth` (0 na OS de item, 1 no conjunto, 2 no conjunto do conjunto; até 5, o mesmo limite das estruturas).
- A OS do conjunto herda a sequência do item da **OS raiz**. Ordem dentro do projeto: sequência do item da raiz, depois profundidade **decrescente**, depois número. Assim todo conjunto é colocado antes de quem o consome.
- Precedência: na OS com conjuntos abertos, a primeira etapa ainda não iniciada (e, por consequência, as seguintes) começa no dia útil seguinte ao maior término previsto desses conjuntos. Conjunto sem previsão deixa a origem sem previsão, com o motivo "Aguarda a OS do conjunto X". Etapa em andamento não é empurrada; se o conjunto termina depois do início dela, a OS de origem ganha o aviso "Conjunto X previsto para depois do início da etapa Y".
- A fila continua de projetos; o conjunto não ganha posição própria na `planning_queue`.
- O Gantt (PLN-03) mostra a OS do conjunto logo acima da OS de origem, com a ligação.

### 4. Custo do projeto (adendo à ADR 0025 §1 e §2)
- Apontamentos e baixas ou devoluções de material de OS de conjunto **não** entram na `commercial.project_costs` enquanto a OS não for cancelada. O custo entra uma vez, pela baixa do conjunto na OS de origem (`StockIssue`, ao custo médio).
- **Cancelamento da OS do conjunto:** o consumidor de `ProductionOrderCancelled` com `ParentOrderId` recompõe, uma vez, os `Labor`, `StockIssue` e `StockReturn` daquela OS na razão do projeto (idempotente por `(source, source_id, seq)`; sem `is_backfill`, porque não é implantação). O que foi gasto e não virou estoque fica no projeto.
- **Linha informativa "Em conjuntos (em produção)"** no Projeto 360 e no resumo do projeto, só com `projects.view_cost`: soma, na leitura, o custo dos apontamentos e o material baixado nas OS de conjunto abertas e concluídas ainda não consumidas do projeto. Fora do realizado, do comprometido e do projetado.
- **Comprometido por saldo** (adendo da ADR 0025): a baixa de material na OS do conjunto não abate o comprometido do projeto; ele cai quando o conjunto é baixado na origem (pelo valor do conjunto). Comportamento aceito e explicado na ajuda.
- Teste (CA B-8): conjunto produzido e consumido no mesmo projeto → realizado = mão de obra + matéria-prima do conjunto + restante da OS de origem, uma vez só, conferindo os dois caminhos (consumidores de apontamento e de baixa). Mais: conjunto cancelado depois de apontar → o gasto aparece no realizado; sobra de conjunto → fica no estoque e fora do projeto.

### 5. Leitores que supõem o item de projeto

| # | Leitor (arquivo) | Hoje | Com a OS do conjunto |
|---|---|---|---|
| 1 | Lista e detalhe da OS (`FabricationOrderService.cs:82`, `:113`, `:149`) | Descrição do item de projeto | Nome do produto e "Conjunto da OS-…" com link; o detalhe da origem ganha o bloco "OS dos conjuntos" (CA B-5) |
| 2 | Sugestão de roteiro (`FabricationOrderService.Steps.cs:67`) | Roteiro do item de projeto, senão o do produto | Só o roteiro ligado ao produto (regra que já existe) |
| 3 | Kanban (`ProductionBoardService.cs:31-80`) | Produto, senão item de projeto | Igual, com a marca "de OS-…" (CA B-5) |
| 4 | PWA do operador (`ShopfloorService.cs:256`) e Qualidade (`QualityService.Views.cs:110`) | Produto, senão item de projeto | Sem mudança de regra (o produto já é a primeira opção); mostra a OS de origem |
| 5 | Plano (`ScheduleInputBuilder.cs:41-46`, `FiniteScheduler.cs:143`) | Sequência 0 sem item | §3 |
| 6 | BOM da OS, "Criar pelo memorial" (`BomService.Configuration.cs:31`, `:64`, `:125`; `BomService.cs:272`) | Memorial validado do item de projeto | Nunca oferece memorial; a ação principal é "Criar pela estrutura padrão (rev. N)" (CA B-3) |
| 7 | Projeto 360 e "Gerar OS" do projeto (`ProjectService`, `FabricationCandidatesAsync`, `FabricationOrderService.Generate.cs`) | OS por item de projeto | Os candidatos e o "uma OS por item" não mudam (filtram por item); a lista de OS do projeto mostra o conjunto abaixo da origem |
| 8 | Resumo do projeto em PDF (`ProjectSummaryPdf.cs:138`) | Descrição do item, "—" sem item | Nome do produto e "(conjunto da OS-…)" |
| 9 | Projeto fabricado e parcela "fabricação concluída" (`FabricationCompletionConsumers.cs`) | Todas as OS de fabricação concluídas | Só as OS **de item de projeto** contam; conjunto aberto não segura o projeto (ver Decisões, 4) |
| 10 | Custo do projeto (`LaborCostConsumer`, `MaterialCostConsumer`, `ProjectMarginService`) | Todo evento com projeto entra | §4 |
| 11 | Romaneio e produto acabado do projeto (`FinishedGoods.cs:136-145`, `FinishedGoodsStockService.cs:91-119`) | Entrada `Production` e séries com projeto contam como prontas para expedir | Entrada e séries do conjunto sem projeto (§6); nunca aparecem no romaneio |
| 12 | Séries e rastreabilidade (`SerialQueryService`, `TraceabilityService`) | Pela OS | Sem mudança de regra; a OS do conjunto mostra a origem, e a rastreabilidade da série do produto final chega ao conjunto pela baixa |
| 13 | Reservas e falta (`StockReservationService`, `ShortageRecomposer`, "Fabricados em falta") | Pela BOM liberada da OS | A OS do conjunto reserva a própria BOM como qualquer OS; "Fabricados em falta" passa a mostrar a OS do conjunto ligada; reserva dirigida na conclusão (§6) |
| 14 | Painel do supervisor (`SupervisorShortages`) e indicadores da Produção | Por OS | A OS do conjunto conta como OS (é trabalho real da fábrica) |
| 15 | Fiscal (NFS-e) e instalação | Item de projeto da instalação | Não lê OS de fabricação; sem efeito |

### 6. Estoque do conjunto concluído
- A conclusão da OS do conjunto lança a entrada `Production` e as séries **sem projeto**, com `production_order_id` e o número da OS.
- Na mesma transação, a reserva da OS de origem para aquela linha é atendida primeiro com a quantidade que entrou (reserva dirigida); o que sobra segue a reconciliação comum.
- Estorno da conclusão do conjunto: estorna a entrada e a reserva dirigida pelo caminho que já existe.

## Consequências

- **CFG-05b Parte B** passa a ter desenho para estimar; o CA B-8 vira o teste do §4, o CA B-9 o do §3, e a história ganha CAs para o romaneio (§6) e o "Projeto fabricado" (§5, linha 9).
- **ADR 0029** e **ADR 0025** recebem adendo com o §3 e o §4 quando esta ADR for aceita.
- `docs/03-modelo-dados.md`: `production_orders` ganha `parent_order_id`, `parent_bom_line_id`, `component_seq`, o `CHECK` novo e os dois índices; a relação passa a "project_item 1—N production_orders (Fabrication) **ou** production_order 1—N production_orders (conjunto)".
- `docs/06-pendencias-riscos.md`: P-36 fecha com esta ADR.
- Ajuda: `producao-os.md`, `producao-fabricados-em-falta.md`, a do Projeto 360 (linha "Em conjuntos") e a do planejamento (precedência).
- Nenhuma permissão nova (`production.create` para gerar, como na história). Nenhuma referência a `Configurator.Contracts`.

## Impacto em custo e margem

- **Sem a CFG-05b**, o conjunto fabricado aparece no custo de um destes jeitos, todos ruins: aberto à mão como OS de item (custo certo, mas com o item errado e o roteiro errado), comprado por engano (custo de compra no lugar do de fabricação) ou não aparece (feito "por fora", sem apontamento).
- **Com 3A**, o realizado do projeto bate com a soma dos conjuntos consumidos mais o resto da OS de origem, **uma vez só**. O custo do conjunto inclui mão de obra e material, porque a conclusão já valoriza a entrada pelo custo da OS.
- **Defasagem de leitura:** entre o primeiro apontamento no conjunto e a baixa na origem, o realizado fica menor que o gasto. A linha "Em conjuntos (em produção)" mostra o valor; o projetado continua guiado pelo orçado (ADR 0025), então a margem projetada não melhora artificialmente.
- **Custo médio:** se o item do conjunto tinha saldo a outro custo, o projeto recebe o custo médio. Para conjunto feito sob medida, o saldo costuma ser zero e o custo médio é o da OS. Fica registrado como limitação.
- **Cancelamento:** gasto em conjunto cancelado vai para o projeto, então perda de fabricação não some da margem.

## Riscos

| Risco | Mitigação |
|---|---|
| Troca do `CHECK` falhar num tenant com dado fora da regra | Consulta de conferência antes do `DROP`; teste da migration sobre cópia de base com OS de todos os tipos; transação única (falha não deixa a tabela sem `CHECK`) |
| Leitor esquecido tratar a OS do conjunto como OS de item | Mudança de tipo em `ProductionOrderInfo.ProjectItemId` (erro de compilação em cada leitor); tabela do §5 vira checklist da revisão |
| Plano piorar a previsão de projetos no primeiro recálculo | É a previsão certa; avisar o PCP na nota de versão. Só muda para projeto com OS de conjunto, que não existe antes da CFG-05b |
| Ciclo de OS (conjunto que gera a origem) | `parent_order_id <> id` no banco; a geração só aceita linha da BOM liberada, e a estrutura padrão já recusa ciclo até 5 níveis |
| Dupla contagem por evento fora de ordem (apontamento chega antes da OS existir no contrato) | O consumidor consulta o `IProductionOrders` na hora do evento; a OS do conjunto existe antes de qualquer apontamento nela. Teste de recomposição duas vezes |
| Reserva dirigida tirar material de OS mais prioritária | Ela só usa a quantidade que acabou de entrar pela OS feita para aquela origem; o saldo anterior segue a regra comum |
| Tenant sem item Fabricado ou sem `configurator` | Nada muda: nenhuma OS tem pai, o plano e o custo seguem iguais (CA B-10) |

## Exemplo (base para a ajuda e o treinamento)

Venda: **elevador 10 paradas, 8 pessoas**. "Fabricar o elevador" é fabricar os conjuntos dele e juntá-los: cada conjunto fabricado vira uma **OS filha**, com as próprias etapas, e a **OS mãe** fica com o que é do elevador inteiro.

```
PROJETO PRJ-2026-0042
└── Item vendido: Elevador 10 paradas, 8 pessoas
    └── OS MÃE  OS-0101 · Elevador 10p/8p
        Etapas: [Pré-montagem] → [Teste] → [Qualidade] → [Expedição]
        ├── FABRICADOS → OS FILHAS
        │   ├── OS-0102 · Cabine 8 pessoas ........ 1 un  [Corte chapa] → [Dobra] → [Solda] → [Pintura] → [Montagem]
        │   │   └── OS-0106 · Porta de cabine ..... 1 un  [Corte] → [Dobra] → [Pintura]   (filha da filha)
        │   ├── OS-0103 · Arcada (chassi) ......... 1 un  [Corte viga U] → [Solda] → [Pintura]
        │   ├── OS-0104 · Porta de pavimento ..... 10 un  [Corte] → [Dobra] → [Pintura]
        │   └── OS-0105 · Quadro de comando ....... 1 un  [Montagem elétrica] → [Teste]
        └── COMPRADOS → sugestão de compra / pedido (como hoje)
            Máquina de tração · Cabos de aço · Guias · Botoeiras
```

```
Semana:            1         2         3         4         5
Cabine (0102)      [Corte][Dobra][Solda][Pintura][Mont.]
  Porta cabine     [Corte][Dobra][Pint]
Arcada (0103)      [Corte][Solda][Pintura]
Portas pav (0104)  [Corte........][Dobra.......][Pintura]
Quadro (0105)           [Mont. elétrica][Teste]
Compras            ── pedido ──────── chegada ──┐
OS MÃE (0101)                                    [Pré-montagem][Teste][Qualid.][Expedição]
```

As filhas andam em paralelo, cada uma nos seus centros de trabalho; a etapa da mãe que usa os conjuntos só começa quando eles ficam prontos. Na OS mãe, a seção **Conjuntos** mostra o andamento de cada filha. O custo de cada conjunto vai para o estoque e entra no projeto uma vez, quando a mãe o consome; enquanto isso, o Projeto 360 mostra a linha "Em conjuntos (em produção)".

## Decisões para o PO

1. **Como a OS do conjunto existe no banco?** (a) sem item de projeto, ligada à OS de origem, com o `CHECK` exigindo um dos dois (**recomendada**, 1B); (b) herdando o item de projeto da origem (1A); (c) criando um item no projeto (1C).
2. **Como o conjunto entra no plano?** (a) antes da OS de origem, e a origem não é planejada antes de o conjunto ficar pronto (**recomendada**, 2C); (b) antes da origem, só com aviso, sem empurrar a origem (2B); (c) fora do plano, com aviso (2A).
3. **Em que etapa da OS de origem o conjunto é preciso?** (a) na primeira etapa ainda não iniciada (**recomendada** agora); (b) na etapa do roteiro marcada "usa os conjuntos" (cadastro novo, história própria depois).
4. **Conjunto aberto segura o "Projeto fabricado" e a parcela "fabricação concluída"?** (a) não: contam só as OS dos itens do projeto (**recomendada**); (b) sim: contam todas as OS de fabricação, como hoje.
5. **Como o custo do conjunto chega ao projeto?** (a) só pela baixa na OS de origem, com a linha informativa "Em conjuntos (em produção)" no Projeto 360 (**recomendada**, 3A); (b) pelos apontamentos e baixas do conjunto, sem lançar a baixa na origem (3B); (c) pelos dois lados, com crédito na conclusão (3C).
6. **Gasto em OS de conjunto cancelada vai para o projeto?** (a) sim, como realizado (**recomendada**); (b) não, fica como perda da fábrica, fora do projeto.
7. **O conjunto concluído fica reservado primeiro para a OS de origem?** (a) sim, reserva dirigida na conclusão (**recomendada**); (b) não, segue a reconciliação comum por prioridade.
8. **Limite da quantidade gerada acima da necessidade** (premissa da história: 20%). (a) fixo em 20% nesta versão (**recomendada**); (b) parâmetro do tenant já na CFG-05b.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 06/12/2026 | 1.0 | Aceita pelo PO: as oito opções (a). Exemplo do elevador acrescentado, base para a ajuda e o treinamento. | Claude |
| 05/12/2026 | 0.1 | Rascunho a partir da CFG-05b (A-13), da P-36 e do código em `9298d1e5`. Achados novos do levantamento: romaneio (entrada do conjunto com projeto) e "Projeto fabricado" segurado por conjunto aberto. | Claude |
