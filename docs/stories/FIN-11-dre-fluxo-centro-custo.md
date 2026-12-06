# FIN-11 — DRE e fluxo de caixa por centro de custo

| Campo | Valor |
|---|---|
| ID | FIN-11 |
| Título | Filtro por centro de custo (um ou mais, e "Sem centro de custo") no DRE, no fluxo de caixa, no drill-down e na exportação; "Comparar centros de custo" no DRE |
| Tamanho | P |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | PRD §5.14 (DRE e caixa), R-FIN-13, CAD-05a CA 16 (centros de custo), FIN-05, FIN-08, EXP-02 |
| Dependências | — (usa os centros de custo da CAD-05a e o DRE da FIN-08) |
| Bloqueia | — |
| Ordem de execução | Épico C — Gestão, ordem 17 |

## User story
Como **dono**, quero **filtrar e quebrar o DRE e o caixa por centro de custo**, para **ver o resultado de cada linha de negócio**.

## Critérios de aceite
1. Dado o DRE, quando escolho um ou mais centros de custo, então os valores são só deles; "Sem centro de custo" é uma opção.
2. Dado "Comparar centros de custo", então há uma coluna por centro no período escolhido, com o total.
3. Dado o fluxo de caixa, então o mesmo filtro vale para realizado e projetado.
4. Dado o drill-down, então respeita o filtro.
5. Dado tenant sem centro de custo, então nada muda na tela (regressão do tenant piloto).
6. Dado a exportação, então leva o filtro e o nome do centro.

- **Escopos e permissões:** `finance.view` (os mesmos endpoints do DRE e do fluxo, mais `GET /finance/dre/compare` e `GET /finance/dre/compare/export`).
- **Auditoria:** não se aplica (só leitura; a exportação já é auditada pelo `ListExportService`).
- **Ajuda:** `Ajuda/financeiro-dre.md` e `Ajuda/financeiro-fluxo-de-caixa.md`.
- **Não faz:** rateio; orçamento por centro de custo.

## Decisões de implementação
- **Parâmetro:** `costCenters` = ids separados por vírgula e `none` ("Sem centro de custo"), em `GET /dre`, `/dre/cells`, `/dre/compare`, `/dre/export`, `/dre/pdf`, `/dre/compare/export`, `/cash-flow`, `/cash-flow/day` e `/cash-flow/export`. Até 12 escolhas. Id inválido ou fora do plano do tenant: 422 `costCenters`. Na URL da tela, `centros` (e `comparar=1`).
- **Árvore:** cada centro leva os descendentes (mesma árvore do plano de contas). Na comparação, o Total é o DRE da união dos centros das colunas (cada documento conta uma vez, mesmo com o pai e o filho escolhidos); sem escolha, as colunas são os centros da raiz e "Sem centro de custo", e o Total é o DRE inteiro.
- **Centro de cada valor do DRE:** o do título a receber, do título a pagar e do lançamento bancário; juros, multa e desconto das baixas, o do título baixado; o sinal (adiantamento), o do título do sinal; a receita pela nota, o centro mais usado nos títulos do projeto (como já era feito com a conta); venda do PDV e mensalidade sem centro, "Sem centro de custo".
- **Desempenho:** as consultas do DRE agregam no banco por conta, dia **e centro**; o filtro e as colunas da comparação são montados sobre essas somas (uma leitura para todas as colunas), sem carregar documento. No fluxo, o filtro vira `WHERE` no banco (títulos, recorrentes) e, no realizado, `EXISTS` no documento de origem da transação.
- **Fluxo de caixa com filtro:** o realizado vem do centro do documento de origem (título recebido ou pago, lançamento bancário; sem documento, "Sem centro de custo"); transferência entre contas não entra. O saldo das contas não é de nenhum centro: a série parte de zero no início do período e o destaque vira "Acumulado do centro até hoje". Assinaturas previstas (sem centro) entram só em "Sem centro de custo".
- **Adaptação (CA 3):** com o filtro, o fluxo mostra só o cenário **base**; o ajustado (FIN-07) continua só no consolidado sem filtro, como já é com a conta bancária.
- **CA 5:** o filtro e a opção "Comparar" só aparecem quando o tenant tem centro de custo cadastrado; sem filtro, as respostas da API são as de antes (o campo novo `costCenterLabel` vem nulo).
- **Exportação:** o filtro "Centro de custo" com o nome dos centros na planilha e no PDF do DRE (só quando há filtro) e do fluxo (com a nota do saldo a partir de zero); a comparação exporta uma coluna por centro e o Total.

## Testes
- Integração (CI): `DreTests.CostCenters` (filtro com filho, "Sem centro de custo", comparação sem dupla contagem, drill-down filtrado, exportações, 422) e `CashFlowCostCenterTests` (realizado e projetado por centro, transferência fora, saldo a partir de zero, só a base, dia filtrado, exportação).
- Front (Vitest): `cost-center-filter.test.ts` (URL do filtro, resumo, árvore da comparação).
