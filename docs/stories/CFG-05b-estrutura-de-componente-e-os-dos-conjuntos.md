# CFG-05b — Estrutura padrão do componente fabricado e OS dos conjuntos

| Campo | Valor |
|---|---|
| ID | CFG-05b |
| Título | **Parte A:** estrutura padrão também para item marcado Fabricado (não só Produto acabado). **Parte B:** "Gerar OS dos conjuntos" a partir da BOM liberada, com a OS do conjunto ligada à OS de origem |
| Tamanho | Parte A: P · Parte B: G |
| Status | Done (implementada em 06/12/2026; aguarda revisão). Parte A no PR #383; Parte B no PR seguinte |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §1.3 item 7, §6 e §9.2 · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §3 · [Revisão](../produto/configurador/05-revisao.md) A-13 · ENG-02 (BOM da OS), ENG-03 (estrutura padrão), PRD-01 (OS de fabricação) · ADR 0029 (planejamento finito) · ADR 0025 (custo do projeto) |
| Dependências | CFG-05a. Parte B: ADR nova aceita. **Não depende do módulo `configurator`**: é da Engenharia e da Produção, e vale com o configurador desligado ou nunca liberado |
| Bloqueia | CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2, depois da CFG-05a. Parte A primeiro; Parte B depois da ADR |

## User story
Como **PCP**, quero **que os conjuntos fabricados de uma obra virem OS próprias com a sua lista de matéria-prima, a partir da BOM do produto**, para **o conjunto ser produzido, consumir o material certo e chegar a tempo à montagem, sem eu abrir cada OS à mão**.

## Contexto (conferido no código em 02/12/2026)
- A estrutura padrão só aceita Produto acabado: `StandardBomService` responde "Só produto acabado tem estrutura padrão." (422 em `itemId`) e busca produtos com `ItemType.Finished`. O ciclo entre estruturas é recusado na liberação, até 5 níveis (`StandardBomRules.MaxDepth`).
- O roteiro já pode ser ligado a Produto acabado **ou Componente** (`RoutingTemplateService.Items`).
- A BOM da OS é de um nível: copia só as linhas diretas da estrutura, sem explodir subestruturas.
- Toda OS de fabricação nasce de um **item de projeto**: `GenerateAsync` e `GenerateManyAsync` exigem `ProjectItemId`. O evento `ProjectItemCreated` só gera OS automática para Equipamento; componente fica para o "Gerar OS" manual. Não existe ligação entre OS.
- **`ProjectItemId` é anulável só no C#.** No banco, a OS de fabricação é obrigada a ter item de projeto: o `CHECK` `ck_production_orders_fabrication` exige `project_item_id IS NOT NULL` quando `type = 'Fabrication'` (`src/Modules/Production/BemAqui.Production.Infrastructure/ProductionOrderConfigurations.cs:18-19`). A coluna só fica nula na OS de instalação.
- Há índice único parcial por item de projeto entre as OS de fabricação não canceladas (`ux_production_orders_fabrication_item`, `ProductionOrderConfigurations.cs:36-37`): uma OS por item de projeto.
- **O planejamento finito supõe o item de projeto.** `ScheduleInputBuilder` busca a sequência do item só para as OS que têm `ProjectItemId` (`src/Modules/Production/BemAqui.Production.Application/ScheduleInputBuilder.cs:41`) e, sem ele, monta a OS com sequência de item **0** (`:46`). A OS sem item não some da fila, mas entra na frente dos itens do próprio projeto, sem relação com a OS de montagem que precisa dela. A dependência "o conjunto termina antes da montagem" não existe no modelo (ADR 0029).
- A ficha de custo já percorre as estruturas dos componentes (5 níveis) e lê a estrutura padrão sem copiar.
- O custo do projeto é uma razão de diferenças (`commercial.project_costs`, ADR 0025): apontamento lança `Labor` com o `production_order_id`, e baixa de material lança `StockIssue` pelo movimento de estoque do projeto.

## ADR exigida antes de codar (Parte B)
A revisão de arquitetura (A-13) mostrou que a Parte B **não é só aditiva**. A ADR decide, no mínimo:

1. **OS de fabricação sem item de projeto.** Trocar o `CHECK` (`project_item_id IS NOT NULL` passa a `project_item_id IS NOT NULL OR parent_order_id IS NOT NULL`) é alterar uma restrição existente em todos os tenants: migration não aditiva, que pela regra do repositório pede ADR. Alternativa a avaliar: a OS do conjunto herdar o `project_item_id` da OS de origem, o que esbarra no índice único por item de projeto.
2. **Planejamento finito (ADR 0029).** Como a OS do conjunto entra na fila: sequência herdada da OS de origem, precedência "conjunto antes da montagem", ou fora do plano com aviso.
3. **Custo sem dupla contagem** (ver CA B-8): qual dos dois lançamentos vale no custo do projeto.
4. **Leitores que supõem o item em OS de fabricação:** Projeto 360, custo, romaneio e séries, Kanban e painel do supervisor. A ADR lista cada um e o comportamento com OS do conjunto.

Sem a ADR aceita, a Parte B não é estimada como pronta para codar.

**ADR proposta:** [ADR 0061 — OS do conjunto fabricado](../adr/0061-os-do-conjunto-fabricado.md) (**Aceita em 06/12/2026**: as oito opções (a)). A Parte B segue a seção "Decisão" da ADR; o exemplo do elevador da ADR é a base da ajuda das telas.

## Critérios de aceite

### Parte A — Estrutura padrão de componente fabricado
A-1. **Dado** um item ativo marcado **Fabricado** (qualquer tipo, menos Serviço), **quando** crio "Nova estrutura padrão", **então** ele é aceito como hoje é o Produto acabado; item Comprado que não é Produto acabado continua recusado, com a mensagem "Só item fabricado tem estrutura padrão" (teste: integração).

A-2. **[Regressão]** **Dado** Produto acabado com estrutura criada antes desta história, em `Buy` pela migration da CFG-05a, **quando** abro, reviso ou libero, **então** tudo funciona como antes: Produto acabado é aceito pelo tipo, independentemente do modo de suprimento (teste: integração sobre estrutura preexistente).

A-3. **Dado** estruturas em vários níveis, **quando** libero, **então** a verificação de ciclo que já existe cobre os componentes fabricados (até 5 níveis), e a ficha de custo do produto soma o custo do conjunto pela estrutura dele (teste: integração de ciclo indireto e de custo em dois níveis).

A-4. **Dado** um item que deixa de ser Fabricado e tem estrutura liberada, **quando** salvo a mudança, **então** o sistema avisa "Este item tem estrutura padrão" e mantém a estrutura; ela só deixa de ser oferecida para item novo (teste: integração).

A-5. **[Regressão]** **Dado** um tenant sem item marcado Fabricado (ou com o `configurator` desligado), **quando** uso Engenharia → Estruturas padrão, **então** a lista, a busca de produtos e as mensagens são as de hoje (teste: integração).

A-6. Ajuda atualizada (`engenharia-estruturas.md`, `engenharia-estrutura.md`); `<Dica>` em "item fabricado"; estados vazio, carregando e erro como hoje.

### Parte B — Gerar OS dos conjuntos (depois da ADR)
B-1. **Dado** uma OS com BOM **liberada** que tem linhas de itens Fabricados, **quando** abro "Gerar OS dos conjuntos" com `production.create`, **então** vejo a lista desses itens com: necessidade da OS, disponível em estoque, o que falta, se já existe OS do conjunto ligada a esta OS, e a quantidade sugerida (o que falta); posso ajustar a quantidade e escolher quais gerar (teste: integração da prévia).

B-2. **Dado** a confirmação com o verbo "Gerar N OS", **quando** gravo, **então** nasce uma OS de fabricação por conjunto, no mesmo projeto, com `parent_order_id` da OS de origem, o produto e a quantidade escolhidos e as etapas do roteiro sugerido (mesma regra de sugestão de hoje); OS sem roteiro gera o aviso que já existe (teste: integração; chave de idempotência; duas gerações juntas não duplicam).

B-3. **Dado** a OS do conjunto e estrutura padrão liberada do conjunto (Parte A), **quando** abro a aba BOM dela, **então** a ação principal é "Criar pela estrutura padrão (rev. N)", como no ENG-03; **nada é liberado sozinho** (teste: integração).

B-4. **Dado** uma OS do conjunto já aberta para a mesma OS de origem e o mesmo item, **quando** tento gerar outra, **então** recebo 409 `component_order_exists` com o número; gerar a diferença (necessidade maior depois de revisão da BOM) é oferecido como "Gerar o complemento" (teste: integração).

B-5. **Dado** a OS de origem, **quando** abro o detalhe, **então** vejo o bloco "OS dos conjuntos" com número, item, quantidade, situação e etapa atual de cada uma; no Kanban, a OS do conjunto mostra de qual OS ela é (teste: Vitest e integração da leitura).

B-6. **Dado** a OS de origem cancelada, **quando** o cancelamento grava, **então** as OS dos conjuntos **não** são canceladas sozinhas; a tela lista as abertas e oferece cancelar cada uma (teste: integração).

B-7. **Dado** a lista "Fabricados em falta" (CFG-05a), **quando** clico "Gerar OS do conjunto", **então** chego a este fluxo com a OS de origem e o item escolhidos (teste: Vitest).

B-8. **[Custo, bloqueado pela ADR]** O custo do projeto não pode contar o conjunto duas vezes. Hoje contaria: (1) apontamentos e baixas de matéria-prima na OS do conjunto lançam em `project_costs` do projeto (`Labor` e `StockIssue`); (2) a conclusão põe o conjunto no estoque ao custo de produção, e a baixa dele para a OS de origem lança de novo `StockIssue` no mesmo projeto, ao custo médio, que já contém (1). **Não há mecanismo descrito para evitar isso**; a versão 0.1 desta história afirmava "sem dupla contagem" sem dizer como. A ADR escolhe um:
   - **(a)** a OS do conjunto não lança no projeto: o custo dela fica só no estoque (custo médio do conjunto) e chega ao projeto uma vez, pela baixa na OS de origem; ou
   - **(b)** a OS do conjunto lança no projeto, e a baixa do conjunto produzido para a própria OS de origem é marcada como transferência interna, sem lançar `StockIssue`.

   O critério testável nasce da escolha: **dado** um conjunto produzido e consumido no mesmo projeto, **então** o realizado do projeto é igual à soma de mão de obra e matéria-prima do conjunto mais o restante da OS de origem, uma vez só (teste: integração do custo do projeto, com os dois caminhos de lançamento conferidos).

B-9. **[Planejamento, bloqueado pela ADR]** **Dado** uma OS do conjunto aberta, **quando** o plano é recalculado, **então** ela aparece na fila conforme a regra decidida na ADR (item 2), e a tela avisa quando a previsão de término do conjunto passa do início da etapa de montagem da OS de origem (teste: integração do `ScheduleInputBuilder` com OS do conjunto).

B-10. **[Regressão]** **Dado** um tenant sem item marcado Fabricado (ou com o `configurator` desligado), **quando** uso Produção, **então** não há botão "Gerar OS dos conjuntos", a geração automática por `ProjectItemCreated` é a de hoje, toda OS existente tem `parent_order_id` nulo e **a troca do `CHECK` não rejeita nenhuma OS existente** (teste: integração; teste da migration sobre cópia de base com OS de fabricação e de instalação).

B-11. **[Segurança]** Gerar exige `production.create` e a OS de origem do tenant (404 `production_order_not_found`); o item e a quantidade vêm da BOM liberada no servidor, e não do corpo da requisição (o cliente manda só os ids das linhas e a quantidade, limitada à necessidade mais 20%, acima disso 422); cada OS gerada é auditada com a origem (teste: integração com linha de outra BOM e quantidade forjada).

B-12. Ajuda atualizada (`producao-os.md`, `producao-fabricados-em-falta.md`); `<Dica>` em "OS do conjunto"; estados vazio ("Esta BOM não tem itens fabricados"), carregando e erro; a 400 px a prévia vira cartões; próximo passo depois de gerar: "Abrir a BOM da OS X".

## Regras de negócio e técnicas
- A OS do conjunto é OS de fabricação comum: mesmas etapas, apontamentos, qualidade e conclusão. Ao concluir, o conjunto entra no estoque e a reserva da OS de origem passa a ser atendida pela reconciliação que já existe.
- O índice único "uma OS aberta por item de projeto" não se aplica à OS do conjunto, se a ADR decidir que ela não tem item de projeto; a unicidade dela é `(parent_order_id, product_id)` entre as abertas, salvo complemento.
- A Produção lê as linhas da BOM liberada pelo `IBoms` (já referenciado) e o modo de suprimento pelo `IItems`.
- Um nível por vez: a OS do conjunto pode, por sua vez, gerar as OS dos seus conjuntos. Sem explosão automática em cascata.
- Nenhum projeto desta história referencia `Configurator.Contracts`.

## O que muda
- **Parte A:** `StandardBomService`: a regra "só Produto acabado" passa a "Produto acabado ou item Fabricado". Sem migration.
- **Parte B:** colunas novas, anuláveis, em `production.production_orders`: `parent_order_id` (uuid), `parent_bom_line_item_id` (uuid); índice único parcial das abertas por `(parent_order_id, product_id)`. **Mudança do `CHECK` `ck_production_orders_fabrication`** (não aditiva; só com a ADR). Endpoints `GET /production/fabrication-orders/{id}/component-orders/preview` e `POST …/component-orders`. Ajustes no `ScheduleInputBuilder` e nos leitores listados na ADR.

## Telas e estados
Parte A: Estruturas padrão. Parte B: OS de fabricação (bloco "OS dos conjuntos" e o diálogo de geração) e Kanban.

## Plano de testes
- **Unidade:** quantidade sugerida, complemento, limite de quantidade.
- **Integração (Testcontainers):** Parte A: estrutura de componente, ciclo, custo em dois níveis, regressão. Parte B: migration do `CHECK` sobre base com OS existentes, prévia, geração com idempotência e concorrência, complemento, cancelamento, custo contado uma vez, planejamento, regressão.
- **Vitest:** diálogo e bloco na OS.

## Fora do escopo
Geração automática das OS dos conjuntos ao liberar a BOM (o sistema sugere, a pessoa confirma). Explosão multinível de uma vez. OS de conjunto para estoque, sem OS de origem. E2E (CFG-E2).

## Pontos em aberto
- **[Bloqueante] ADR da Parte B.** OS de fabricação sem item de projeto, planejamento e custo (seção "ADR exigida antes de codar"). Enquanto não for aceita, só a Parte A entra.
- **[Bloqueante] Mecanismo do custo (CA B-8).** Opção (a) ou (b). Recomendação a levar para a ADR: (a), porque não cria um tipo novo de movimento e mantém uma única entrada no projeto; o preço é o Projeto 360 só mostrar o custo do conjunto quando ele é consumido.
- **Limite de 20% acima da necessidade.** Premissa; vira parâmetro se o PO pedir.
- **Parte A sem a Parte B.** Sozinha, a Parte A já serve à ficha de custo multinível e à BOM de uma OS de conjunto aberta à mão pelo "Gerar OS" do projeto.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§6, §9.2) e do código da Engenharia e da Produção. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): **A-13**. Contexto corrigido: `ProjectItemId` é anulável só no C#; o `CHECK` do banco exige item de projeto em OS de fabricação (`ProductionOrderConfigurations.cs:18-19`), e o planejamento monta a OS sem item com sequência 0 (`ScheduleInputBuilder.cs:41` e `:46`; a revisão dizia "descarta", o código não descarta, mas a ordena sem relação com a montagem). História dividida em Parte A (estrutura de componente, P, pode ser codada) e Parte B (OS dos conjuntos, G, bloqueada por ADR). O CA de custo "sem dupla contagem" virou ponto em aberto bloqueante, com as duas opções de mecanismo. Status "Draft (bloqueada por ADR)". Sem termo de tela do vocabulário da revisão §4 nesta história. | Claude |
| 05/12/2026 | 0.3 | Link para a ADR 0061 proposta (sem desbloquear a Parte B). | Claude |
