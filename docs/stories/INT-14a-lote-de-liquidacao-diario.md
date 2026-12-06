# INT-14a — Lote de liquidação diário (entrada): linhas tipadas viram lançamentos resumidos

| Campo | Valor |
|---|---|
| ID | INT-14a |
| Título | Lote de liquidação diário (entrada): linhas tipadas viram lançamentos resumidos |
| Tamanho | M |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §4.2, §4.3 (lote de liquidação), §5.1 a §5.3 e §15.1 (D1, D5, D7, D8, R5, R6, R12) · [INT-13](INT-13-mapa-de-contas-do-aplicativo.md) · BNK-04 |
| Dependências | INT-13 (na main), BNK-04 (na main) |
| Bloqueia | INT-14b, INT-09b (saldo de adiantamentos), INT-12b (`statement-lines`) |
| Repositórios | ERP |
| Ordem | 12 (marco M3) |

## User story
Como **financeiro**, quero **receber por dia e por conta o resumo do que entrou e saiu pela operação do parceiro**, para **ter o caixa certo sem milhares de lançamentos**.

## Critérios de aceite
Copiados do backlog (`docs/05-backlog.md`, Épico B, Feature B4).

1. Dado `POST /integration/settlement-batches` válido, então cada linha vira um lançamento na conta da `accountKey`, na data do lote, na conta do mapa, pendente de conciliação, com contrato e centro de custo.
2. Dado soma das linhas diferente dos `totals`, então 422 `totals_mismatch` e nada grava.
2b. Dado linha `adiantamento_cliente` (recarga pré-paga), então exige contrato, entra na conta de adiantamentos (passivo, Fora da DRE) e soma no saldo de adiantamentos do contrato; nunca é receita.
2c. Dado linha `recebimento`, então a data do lote é a de **disponibilidade do dinheiro na conta** (o guia explica o cartão parcelado); o ERP não recalcula a data.
2d. Dado linha `repasse_terceiros` sem contrato, então é aceita e vai para o centro de custo padrão do aplicativo (INT-13).
2e. Dado linha `ajuste` com valor negativo, então é saída; os demais tipos recusam valor negativo.
3. Dado linha `recebimento` com `receivableExternalIds`, então a linha **é** a baixa desses títulos; título já baixado: 409 `receivable_already_settled`; soma diferente dos títulos: 422.
4. Dado linha `transferencia`, então sai da conta do lote e entra na `counterAccountKey`, fora da DRE.
5. Dado o mesmo `externalId` reenviado com outro corpo, quando a competência da data está aberta, então o lote **substitui** o anterior: os lançamentos são refeitos, linha igual e já conciliada continua conciliada, linha alterada volta a pendente e a tela mostra "Lote substituído em dd/mm". Outro `externalId` para a mesma conta e data: 409.
6. Dado data futura ou fora da janela (padrão: 45 dias), então 422 `date_out_of_window`.
7. Dado lote (novo ou reenviado) com data em competência travada, então 409 `period_closed`.
8. Dado a tela Financeiro → Liquidações do aplicativo, então vejo os lotes por conta e data, as linhas, a situação e o link para a conciliação; estados de carregando, vazio e erro.
9. Dado `memo` com CPF, telefone, e-mail ou chave Pix, então 422 `personal_data_not_allowed`.

- **Escopos e permissões:** `finance.create`; tela com `finance.view`.
- **Auditoria:** lote recebido, substituído (com a versão anterior guardada) e cada lançamento, com a origem.
- **Ajuda:** `Ajuda/financeiro-liquidacoes.md`.
- **Não faz:** conciliar (INT-14b); linha por operação; pagar.

## Decisões de implementação (sem requisito novo)

- **Onde mora.** Módulo Finance: `finance.settlement_batches` (uma linha por aplicativo + `externalId`, única também por aplicativo + conta + data) e `finance.settlement_batch_lines` (linhas de todas as versões; a vigente tem `superseded_at` nulo). As duas são `IAuditable`. O aplicativo é o `connected_apps.id` da concessão do token (isolamento, como na INT-07a) e o `client_id` só serve de chave do mapa (INT-13). Nenhum dado pessoal: só códigos do aplicativo, valores e o `memo` conferido.
- **Lançamento resumido (CA 1).** Cada linha, menos a `transferencia`, vira um **lançamento sem OP** (`bank_entries`, FIN-04, tipo "Outra entrada" ou "Outra saída" pelo sinal) com uma transação na conta, na data do lote, na conta do plano e no centro de custo do mapa (caminho Liquidação: só contas Fora da DRE, então nada entra no DRE). Sem aviso ao Proprietário por linha. O extrato, o saldo, o fluxo de caixa e a conciliação já enxergam esse lançamento como qualquer outro.
- **Transferência (CA 4).** Vira a transferência entre contas da FIN-04 (par de transações ligadas, fora da DRE), da conta do lote para a da `counterAccountKey`.
- **Sinal (CA 2e).** `recebimento` e `adiantamento_cliente` entram; `repasse_terceiros`, `taxa_gateway` e `transferencia` saem; `ajuste` segue o sinal do valor. Os totais (`in`, `out` positivo, `net`, `lines`) são conferidos contra essa conta; diferença: 422 `totals_mismatch` com os totais esperados em `expected`.
- **Adiantamento (CA 2b).** Exige `contractExternalId`; a conta do mapa precisa ser de **passivo** (senão 422 `account_mapping_missing`). O saldo por contrato é a soma das linhas vigentes (`SettlementBatchService.AdvanceBalancesAsync`), que o fechamento (INT-09b) confere.
- **Contrato (CA 1, 2b, 2d).** O contrato é achado pelo `externalId` do próprio aplicativo pela porta `IPartnerContractDirectory` (Commercial.Contracts), implementada no Commercial por `PartnerContractDirectory`: busca a ligação da INT-07b por **aplicativo (o do token, passado pelo Finance) + `externalId`** (comparação exata), com contrato não cancelado nem concluído e vigente na data do lote (`startsOn` até a data; `endsOn` nulo ou depois). O contrato de outro aplicativo com o mesmo `externalId`, o cancelado e o fora de vigência respondem 422 `contract_not_found`. Sem contrato, vale a categoria da linha e o centro de custo padrão do aplicativo (INT-13); a linha sem categoria usa a categoria padrão do contrato.
- **Categoria do contrato fora do padrão de chave (achado C4 da revisão).** O contrato aceita categoria de até 60 caracteres (INT-07b), e a chave do mapa de contas é `^[a-z][a-z0-9_]{0,39}$`. Categoria do contrato fora desse padrão não acha regra no mapa: a linha recebe 422 `account_mapping_missing` com a chave que faltou. A correção é o aplicativo mandar a categoria na linha ou o contrato com uma categoria no padrão.
- **Títulos (CA 3). Adaptação:** os títulos pela API chegam com a INT-08a; até lá nenhum título tem `externalId`, então `receivableExternalIds` responde 422 `receivable_not_found` com a lista. A baixa pela linha, o 409 `receivable_already_settled` e a soma contra os títulos entram com a INT-08a.
- **Competência travada (CA 7). Adaptação:** hoje o ERP trava pelo **fechamento da conciliação** da conta (BNK-03b): data no período fechado da conta do lote ou da conta de destino responde 409 `period_closed`. Na substituição, a trava vale também para as contas (do lote e de destino) das linhas anteriores que serão estornadas e para a data de cada linha do extrato cuja conciliação será desfeita: se qualquer uma estiver em período fechado, 409 `period_closed` e nada é gravado. O reenvio idêntico (`unchanged`) é respondido antes da trava, porque não grava nada. A trava da competência do aplicativo (INT-09b) soma na mesma checagem quando existir.
- **Substituição (CA 5).** Cada linha tem uma impressão digital (tipo, valor, quantidade, contrato, categoria, memo, conta de destino e títulos). No reenvio, a linha com a mesma impressão reaproveita o lançamento anterior (e a conta, o centro e a conciliação dele: o que já entrou não muda); a que mudou ou saiu é **estornada na data do lote** e a conciliação dela é desfeita (as linhas do extrato voltam a pendentes, sem estornar nada além do lançamento do lote). As linhas da versão anterior ficam guardadas; o lote ganha `revision` e `replacedAt`. Reenvio idêntico responde 200 `unchanged` sem refazer nada. O mesmo `externalId` para outra conta ou data: 409 `external_id_conflict`; outro `externalId` para a mesma conta e data: 409 `settlement_batch_exists`. A conciliação só é desfeita se **todas** as transações dela forem do lote; conciliada junto com movimento de fora do lote (N×1 feita na tela), o reenvio responde 409 `settlement_reconciliation_mixed` e nada é gravado: quem cuida do financeiro desfaz essa conciliação na tela e o aplicativo reenvia.
- **Mapa da conta mudando trava o lote (achado C3 da revisão).** O lote fica preso à conta bancária em que entrou. Se a `accountKey` passar a apontar para outra conta no mapa (INT-13) depois do envio, o reenvio do mesmo `externalId` responde 409 `external_id_conflict` (o lote é de outra conta), e o lote antigo continua na conta antiga. A correção é o financeiro voltar a chave para a conta anterior, ou o aplicativo mandar o dia com outro `externalId` (o anterior fica como está e é tratado pelo financeiro).
- **Estorno à mão.** O lançamento e a transferência que vieram do lote não são estornados pela tela do extrato (409 `settlement_batch_managed`): a correção é o reenvio.
- **Janela (CA 6).** 45 dias para trás, nunca futuro (data de São Paulo). Parâmetro por tenant fica para quando houver pedido.
- **Dado pessoal (CA 9).** `PartnerFreeText` (BuildingBlocks) recusa CPF e CNPJ válidos (com pontuação, espaço ou no meio de uma sequência maior de dígitos, cada janela de 11 e 14 dígitos conferida pelo dígito verificador), telefone com DDD (inclusive `(11) 9 9999-8888`), telefone sem DDD com hífen (`9999-8888`), e-mail e chave Pix aleatória; o `externalId` (lote, contrato, título) recusa CPF, CNPJ, telefone e e-mail inteiros ou dentro do código (UUID é aceito como identificador).
- **Limites.** 500 linhas por lote, 256 KB por corpo, `Idempotency-Key` obrigatório, valor com 2 casas.

## Contrato da API
- `POST /api/v1/integration/settlement-batches` (`finance.create`, `Idempotency-Key`): 201 `created`, 200 `replaced` ou `unchanged`, com o lote (`status`: `received`, `partially_reconciled` ou `reconciled`).
- `GET /api/v1/integration/settlement-batches/{externalId}` (`finance.view`): o lote do aplicativo; de outro aplicativo, 404 igual.
- Tela: `GET /api/v1/finance/settlement-batches` e `GET /api/v1/finance/settlement-batches/{id}` (`finance.view`).

## Telas e estados
Financeiro → **Liquidações do aplicativo** (`/app/financeiro/liquidacoes`, no menu só com o módulo de aplicativos parceiros liberado): lista por data e conta com filtros, situação, "Lote substituído em dd/mm", linhas sob demanda (conta do plano, centro, contrato, "Mudou", conciliada) e "Ir para a conciliação". Carregando (esqueleto), vazio (explica de onde vêm os lotes e leva ao mapa de contas) e erro com "Tentar de novo".

## Testes
- Unidade: `SettlementBatchValidation` e `SettlementBatchRules` (sinais, totais, janela, campos por tipo, impressão digital), `PartnerFreeText`.
- Integração (CI): rota com conta, mapa e centro; transferência; substituição com linha conciliada mantida e linha alterada estornada e desconciliada; 409 de conta e data; isolamento entre aplicativos; período fechado (inclusive na conta de destino da transferência estornada pela substituição); conciliação misturada com movimento de fora do lote (409 `settlement_reconciliation_mixed`); contrato de outro aplicativo com o mesmo `externalId` e contrato cancelado (`contract_not_found`); estorno à mão recusado.
- Front (Vitest): rótulos, situação e aviso de substituição.
