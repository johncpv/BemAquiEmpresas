# CFG-05a — "Como é suprido" no item: fabricado × comprado

| Campo | Valor |
|---|---|
| ID | CFG-05a |
| Título | Campo "Como é suprido" (Comprado / Fabricado) no item do Estoque; a falta de item marcado Fabricado sai da solicitação de compra automática e vira a lista "Fabricados em falta" do PCP |
| Tamanho | M |
| Status | Ready (revisada em 02/12/2026; decisões do PO confirmadas em 02/12/2026) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §1.3 item 6, §6 e §9.2 · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §3 (`inventory.items.supply_mode`) · [Revisão](../produto/configurador/05-revisao.md) S-11 · requisito RF-04 da área técnica do piloto (separar o que vai para PCP do que vai para Compras) |
| Dependências | Nenhuma. **Não depende do módulo `configurator`**: é do Estoque, de Compras e da Produção, vale com o configurador desligado ou nunca liberado, e não usa tabela, rota, contrato nem permissão dele |
| Bloqueia | CFG-05b, CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2; pode andar em paralelo desde o início |

## User story
Como **comprador**, quero **que a solicitação de compra automática traga só o que se compra**, e como **PCP**, quero **ver numa lista o que falta e é fabricado aqui**, para **ninguém comprar o que deveria produzir nem deixar de produzir o que falta**.

## Contexto (conferido no código em 02/12/2026)
- `Inventory.Domain.Item` não tem campo de origem do suprimento. Existe `Origin`, que é a origem **fiscal** da mercadoria, e `ItemType` (`RawMaterial`, `Component`, `Finished`, `Consumable`, `Service`, `Merchandise`). `ItemSummary`, o registro do contrato `IItems`, também não leva nada parecido.
- A falta nasce no Estoque (`StockShortageChanged`, na reconciliação das reservas depois de `BomReleased`/`BomRevised`). Em Compras, `ShortageRecomposer.RecomposeOrderAsync` lê a falta e cria ou ajusta as linhas da solicitação com origem `BomShortage`. **Não há filtro por tipo de item**: componente fabricado em falta vira linha de compra.
- Há um índice único parcial para a solicitação aberta de origem `BomShortage` não editada à mão (`PurchasingConfigurations`), e a recomposição é idempotente.
- Em produção há tenants que dependem do comportamento atual: o piloto usa a categoria ("Fabricados"/"Comprados") para o comprador recusar as linhas de fabricado.

## Critérios de aceite

### Campo
1. **Dado** a migration, **quando** ela roda, **então** `inventory.items` ganha `supply_mode` (`Buy`/`Make`), `NOT NULL`, com **todo item existente em `Buy`**, inclusive Produto acabado; nenhum outro dado muda (teste: integração da migration sobre base com itens de todos os tipos). Ver "Risco de regressão" abaixo para o porquê de não calcular pelo tipo.
2. **Dado** o cadastro do item e `inventory.edit`, **quando** edito, **então** vejo "Como é suprido" (Comprado / Fabricado), com `<Dica>`; em item **novo**, o valor inicial sugerido vem do tipo (Produto acabado sugere Fabricado; os demais, Comprado) e a pessoa confirma ao salvar; Serviço não tem o campo (teste: integração e Vitest).
3. **Dado** a lista de itens, **quando** filtro, **então** existe o filtro "Como é suprido" e a ação em lote "Marcar como fabricado" / "Marcar como comprado" para os selecionados, com prévia e confirmação. A prévia de "Marcar como fabricado" mostra, além da quantidade de itens, **quantas linhas de solicitação de compra automática abertas vão sair** e de quais solicitações (teste: integração do lote, com limite de 500 itens por vez, e da prévia com linhas abertas).
4. **Dado** a mudança do campo, **quando** é gravada, **então** entra na auditoria do item (antes e depois) e o contrato `IItems` passa a devolver `SupplyMode` no `ItemSummary`, como campo novo com padrão `Buy` (teste: integração; teste de contrato dos módulos que usam `ItemSummary`).

### Falta de fabricado
5. **Dado** a falta de um item marcado **Fabricado**, **quando** a recomposição roda, **então** ele **não** entra na solicitação de compra automática; a falta de item **Comprado** segue exatamente como hoje (teste: integração com BOM que tem os dois).
6. **Dado** um item que estava numa solicitação automática aberta e é marcado Fabricado, **quando** a próxima recomposição roda, **então** a linha dele sai pela mesma regra que hoje retira linha cuja falta acabou; linha editada à mão ou já cotada não é tocada. **Em toda linha que sai** (mudança de um item ou em lote), quem tem `purchasing.edit` recebe o aviso "O item X passou a Fabricado e saiu da solicitação SC-…", com quem mudou; em toda linha que **não** saiu por estar editada ou cotada, o aviso diz "continua na solicitação: decida se compra ou cancela a linha". Um aviso por solicitação, agrupando os itens do mesmo lote (teste: integração dos três estados da linha, da mudança unitária e do lote).
7. **Dado** itens Fabricados em falta, **quando** abro Produção → "Fabricados em falta" com `production.view`, **então** vejo item, quantidade em falta, OS que precisam dele, data mais próxima e se já existe OS de fabricação aberta para o item; vazio com "Nenhum fabricado em falta" (teste: integração da consulta).
8. **Dado** a lista, **quando** a prévia da liberação da BOM mostra as faltas, **então** separa "Para comprar" de "Para fabricar", com os mesmos números (teste: integração da prévia).
9. **Dado** um Fabricado em falta sem OS aberta, **quando** a falta nasce, **então** quem tem `production.edit` recebe o aviso "N itens fabricados em falta", uma vez por OS de origem (teste: integração).

### Regressão e segurança
10. **[Regressão]** **Dado** um tenant que não marcou nenhum item como Fabricado, **quando** qualquer BOM é liberada ou revisada, **então** as solicitações de compra geradas são idênticas às de antes, linha a linha (teste: integração que roda o mesmo cenário antes e depois e compara).
11. **[Regressão]** **Dado** o módulo `configurator` desligado, **quando** uso o campo, o filtro e a lista de fabricados em falta, **então** tudo funciona; nenhuma rota desta história passa pelo módulo `configurator` (teste: integração em tenant sem o módulo).
12. **[Segurança]** **Dado** a ação em lote, **quando** ela é chamada, **então** exige `inventory.edit`, recusa id de item inexistente ou excluído (422 com a lista), é auditada item a item e tem limite de uso; a lista "Fabricados em falta" não mostra custo (teste: integração).
13. Ajuda atualizada (`estoque-item.md`, `compras-solicitacoes.md`, ajuda nova `producao-fabricados-em-falta.md`); `<Dica>` em "Como é suprido"; a 400 px a lista vira cartões; próximo passo na lista: "Gerar OS do conjunto" (desabilitado com a explicação "Chega com a próxima melhoria" até a CFG-05b).

## Risco de regressão e opção escolhida
O plano previa o padrão calculado pelo tipo (Produto acabado = Fabricado). Avaliação:

| Opção | Efeito em quem está em produção | Avaliação |
|---|---|---|
| A. Padrão pelo tipo na migration (`Finished` = `Make`) | Produto acabado usado como componente de outra BOM deixaria de gerar compra automática sem ninguém ter decidido. Tenants de Comércio com item acabado comprado para revenda seriam afetados | Arriscada |
| B. Todos `Buy` na migration; tipo só sugere no item novo; mudança é ato da pessoa | Nada muda até alguém marcar um item | **Escolhida** |
| C. Parâmetro do tenant ligando a regra | Segura, mas cria um segundo interruptor para o mesmo efeito | Desnecessária com a B |

Com a B, o comportamento só muda para item **explicitamente** marcado Fabricado. O custo é o tenant marcar os itens, mitigado pelo filtro e pela ação em lote (CA 3).

## Regras de negócio e técnicas
- O campo é do Estoque; Compras e Produção leem pelo `IItems`. Sem referência nova entre módulos.
- A lista "Fabricados em falta" lê a falta na mesma fonte da recomposição (contrato do Estoque) e as OS abertas na Produção; não grava nada.
- "Como é suprido" não muda a ficha de custo nem o tipo do item.
- **Aviso ao comprador (revisão S-11).** Quem muda o campo tem `inventory.edit`, e quem sofre o efeito é Compras. Por isso a mudança, unitária ou em lote, nunca tira linha de solicitação em silêncio: o aviso é gravado na mesma transação da recomposição que retirou a linha (outbox), e a auditoria da solicitação registra a origem "item passou a Fabricado".
- **Independência do configurador.** Nenhum projeto desta história referencia `Configurator.Contracts`; os testes de arquitetura da CFG-01a não ganham exceção por ela.

## O que muda
- **Coluna nova** `inventory.items.supply_mode` (texto, `NOT NULL DEFAULT 'Buy'`, `CHECK`). Migration só aditiva.
- `ItemSummary.SupplyMode`; filtro no `ShortageRecomposer`; consulta e tela novas na Produção; prévia da liberação da BOM separada em dois grupos.
- Sem permissão nova.

## Telas e estados
Cadastro e lista do item; Produção → "Fabricados em falta"; prévia da liberação da BOM ([Telas](../produto/configurador/04-telas.md) §1, linha "Item: Como é suprido").

## Plano de testes
- **Unidade:** regra de filtro da recomposição; sugestão pelo tipo.
- **Integração (Testcontainers):** migration, edição e lote, recomposição com os dois modos, linha existente nos três estados, lista de fabricados, regressão idêntica sem itens marcados, tenant sem `configurator`.
- **Vitest:** campo e filtro.

## Fora do escopo
Gerar a OS do conjunto (CFG-05b). Item suprido dos dois modos (fabrica e compra conforme a carga). Terceirização da fabricação. Estoque mínimo de fabricado gerando OS. E2E (CFG-E2).

## Pontos em aberto
- **Padrão da migration.** Fechado na revisão independente: opção B (todos os itens existentes em `Buy`); o modelo de dados §3 já foi alinhado. Falta só o registro da decisão do PO no backlog.
- **Nome do campo na tela.** "Como é suprido: Comprado / Fabricado"; a revisão de UX não pediu mudança.
- **Falta de fabricado em tenant sem Produção** (perfil sem o módulo). Premissa: sem o módulo `production`, a regra não se aplica e a falta segue para a compra, com aviso na tela do item.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§6, §9.2) e do código do Estoque e de Compras. Padrão da migration mudado para `Buy` em todos os itens, por risco de regressão. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): **S-11** (prévia do lote mostra as linhas de compra que saem; aviso ao comprador em toda linha retirada ou mantida; CA 3 e 6 e regra nova); padrão `Buy` para todos os itens existentes confirmado (Segurança, "o que está bom"; Arquitetura, item 5 do que manter); independência do módulo `configurator` explicitada. Sem termo de tela do vocabulário da revisão §4 nesta história. | Claude |
