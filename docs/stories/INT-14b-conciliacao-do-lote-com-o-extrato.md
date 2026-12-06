# INT-14b — Conciliação do lote com o extrato: várias linhas do extrato ↔ um lançamento resumido

| Campo | Valor |
|---|---|
| ID | INT-14b |
| Título | Conciliação do lote com o extrato: várias linhas do extrato ↔ um lançamento resumido |
| Tamanho | M |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §4.3 e §5.2 · [INT-14a](INT-14a-lote-de-liquidacao-diario.md) · [BNK-03b](BNK-03b-conciliacao-bancaria.md) · [FIN-10b](FIN-10b-autoconfirmacao-da-conciliacao.md) · BNK-04 (conta de gateway) |
| Dependências | INT-14a (na main), BNK-03b (na main) |
| Bloqueia | INT-15 (saúde da integração) |
| Repositórios | ERP |
| Ordem | 13 (marco M3) |

## User story
Como **financeiro**, quero **ligar de uma vez as 38 saídas do extrato ao lançamento de repasse do dia**, para **conciliar em minutos**.

## Critérios de aceite
Copiados do backlog (`docs/05-backlog.md`, Épico B, Feature B4).

1. Dado um lançamento resumido de R$ X com `count: 38` e 38 linhas do extrato no mesmo dia e sentido somando X, quando abro a conciliação, então o sistema **sugere** o grupo e mostra soma, quantidade e diferença.
2. Dado a sugestão, quando confirmo, então as 38 linhas ficam conciliadas com o lançamento; a confirmação segue a segregação da BNK-03b e da FIN-10b.
3. Dado soma diferente, então a tela mostra a diferença e só deixa confirmar parcial; o lote fica "Parcialmente conciliado".
4. Dado um grupo conciliado, quando desfaço, então todas as linhas voltam a pendente e o lote muda de situação.
5. Dado linha do extrato que não é da operação (ex.: fornecedor pago no mesmo dia), então posso tirá-la do grupo antes de confirmar.
6. Dado a conta de gateway sem extrato, então o lote pode ser marcado "Conferido sem extrato", com motivo e `finance.approve`.
7. Dado 500 linhas de extrato num dia, então a sugestão responde em menos de 2 s (teste de carga marcado `LoadTest`).

- **Escopos e permissões:** as da conciliação (`finance.edit`; `finance.approve` onde a BNK-03b exige).
- **Auditoria:** confirmar, desfazer e "Conferido sem extrato".
- **Ajuda:** `Ajuda/financeiro-conciliacao.md` atualizada, com `<Dica>` em "lançamento resumido".
- **Não faz:** conciliar sozinho sem confirmação; identificar quem recebeu cada Pix.

## Decisões de implementação (sem requisito novo)

- **Onde mora.** Módulo Finance, na conciliação da BNK-03b (`ReconciliationService.Groups.cs`) e no lote da INT-14a. Nenhuma tabela nova: a conciliação do grupo é uma `bank_reconciliation` do tipo novo `SettlementGroup` com um vínculo (`bank_reconciliation_links`) por linha do extrato, todos para o mesmo lançamento. Migration aditiva `FinanceSettlementGroupsInt14b`: `bank_reconciliations.partial` (boolean, padrão falso) e `difference` (`numeric(18,2)`, nulo); `settlement_batches.checked_without_statement_at`, `_by` e `_reason` (até 200).
- **Lançamento resumido.** É a transação (não estorno) do lançamento sem OP ou da transferência de uma linha **vigente** do lote (INT-14a). Entra em grupo quando a linha resume mais de um movimento (`count > 1`) ou já tem grupo parcial. Com `count: 1`, o par 1×1 da BNK-03b continua valendo.
- **Motor da sugestão (CA 1, 5 e 7).** `SettlementGroupSuggester`, puro: por dia e sentido, o lançamento que resume mais movimentos escolhe primeiro entre as linhas pendentes que o par 1×1 não pegou. Sugere (1) todas, quando somam o que falta; (2) todas menos 1, 2 ou 3 linhas que não são da operação, quando sem elas a soma bate (a linha tirada continua entre as candidatas, desmarcada). Sem soma exata, o único lançamento do dia e sentido leva todas as linhas e mostra a diferença; havendo mais de um, a pessoa marca as linhas. Linear no número de linhas (a busca de três linhas é quadrática e só roda até 600 linhas).
- **Confirmar (CA 2, 3 e 5).** `POST /finance/bank-accounts/{id}/reconciliations/settlement-group` com `finance.edit`: o lançamento e as linhas marcadas (a tela deixa desmarcar). Regras: linhas pendentes da conta (de outra conta: 404), mesmo sentido do lançamento, até 3 dias da data (a janela da BNK-03b), até 500 linhas. Soma igual ao que falta: tudo conciliado. Soma menor: só com `partial: true` ("Confirmar parcial"); sem ele, 422 `reconciliation_sum_mismatch` com a diferença. Soma maior que o que falta: 422 `group_exceeds_entry`. Transação de outra conta: 422 (IDOR, sem dizer de quem é); que não é lançamento resumido vigente: 422 `not_settlement_entry`.
- **Grupo parcial (CA 3). Decisão (pendente de confirmação do PO):** as linhas marcadas ficam conciliadas com o lançamento, mas o lançamento **continua não conciliado** até outro grupo completar a soma; a conciliação guarda `partial` e o que faltava (`difference`). O lote fica "Parcialmente conciliado" (no ERP e no `status` que o aplicativo lê, `partially_reconciled`). Enquanto houver grupo parcial ativo, o lançamento sai do par 1×1 e a conciliação à mão o recusa (409 `transaction_partially_reconciled`): só o grupo completa, contando o que já foi ligado. Alternativa descartada: marcar o lançamento como conciliado com diferença (esconderia o que falta e o fechamento não pegaria).
- **Segregação (CA 2). Decisão (pendente de confirmação do PO):** quem importou o OFX de **qualquer** linha do grupo não confirma o grupo (403 `segregation_required`), em qualquer modo da FIN-10b: a autoconfirmação da FIN-10b só vale para o par exato 1×1 (limite "um par 1×1"). Na tela, o grupo aparece bloqueado com o motivo.
- **Concorrência e idempotência.** O `xmin` das linhas e do lançamento barra duas confirmações ao mesmo tempo (409). No grupo parcial o lançamento não muda, mas é gravado mesmo assim para o `xmin` valer: dois parciais simultâneos no mesmo lançamento não passam juntos (a soma nunca passa do lançamento). Reenviar a mesma confirmação: 409 `transaction_reconciled` ou `bank_statement_line_not_pending`, sem gravar outra conciliação.
- **Desfazer (CA 4).** O "Desfazer conciliação" da BNK-03b, com motivo (e `finance.approve` no período fechado): todas as linhas do grupo voltam a pendentes e o lançamento a não conciliado, sem estornar nada; a situação do lote é recalculada. Desfazer um grupo parcial anterior recalcula os grupos que continuam ativos no mesmo lançamento (`partial` e `difference` com o que falta agora).
- **Reenvio do lote (INT-14a CA 5).** A substituição agora também desfaz o grupo **parcial** da linha que mudou ou saiu (antes só olhava lançamentos já conciliados). A regra "conciliação misturada com movimento de fora do lote → 409" continua.
- **Conferido sem extrato (CA 6).** `POST /finance/settlement-batches/{id}/checked-without-statement` com `finance.approve`, motivo (1 a 200 caracteres) e a versão do lote: só conta de **gateway** (BNK-04; senão 422 `not_gateway_account`) **sem nenhuma linha de extrato no dia** (senão 409 `statement_available`: concilie pelo extrato) e sem conciliação no lote (409 `settlement_batch_reconciled`). Não concilia nem mexe em dinheiro: grava quando, quem e o motivo no lote (auditado). A situação vira "Conferido sem extrato". **Decisões (pendentes de confirmação do PO):** (a) dá para desfazer (`.../checked-without-statement/undo`, `finance.approve`); (b) o reenvio do lote com outro conteúdo desfaz a conferência; (c) a conferência só vale enquanto a conta não tiver extrato no dia: chegou o extrato, o lote volta a "Recebido" com o aviso "Chegou o extrato do dia: concilie o lote." (achado da revisão de segurança); (d) o aplicativo continua vendo `received` (a conferência é do ERP; não muda o contrato `partner-finance-v1`).
- **Auditoria.** `bank_reconciliations` e `settlement_batches` já são `IAuditable`: confirmar (com `partial` e `difference`), desfazer (quem, quando, motivo) e a conferência sem extrato (antes/depois) ficam no histórico.
- **Fora da exportação.** O Excel e o PDF da conciliação não ganham bloco novo; as linhas sugeridas num grupo saem de "Sem par no banco" e o lançamento sai de "No sistema, não no banco", como na tela.

## Contrato da API
- `GET /api/v1/finance/bank-accounts/{id}/reconciliation` (`finance.view`): ganha `groups` (`ReconGroup`: lançamento, `count`, lote, `amount`, `alreadyLinked`, `remaining`, `candidates`, `selected`, `selectedSum`, `selectedCount`, `difference`, `exact`, `blocked`, `blockedReason`).
- `POST /api/v1/finance/bank-accounts/{id}/reconciliations/settlement-group` (`finance.edit`): `{ transactionId, transactionVersion, lines: [{ id, version }], partial }` → `{ reconciliationId, lines, amount, remaining, complete }`.
- `POST /api/v1/finance/settlement-batches/{id}/checked-without-statement` e `.../undo` (`finance.approve`).
- `SettlementBatchRow` ganha `checkedWithoutStatementAt`, `checkedWithoutStatementReason`, `gatewayWithoutStatement` e `version`; `SettlementBatchLineRow` ganha `partial`; `SettlementBatchStatus` ganha `CheckedWithoutStatement`.

## Telas e estados
- **Conciliação** (`/app/financeiro/conciliacao`): seção **Grupos do lote do aplicativo** antes de "Sem par no banco". Cada grupo mostra o lançamento resumido (com `<Dica>` em "lançamento resumido"), o lote, quantos movimentos resume, o que já foi ligado, as linhas candidatas com caixa de marcar (as sugeridas já marcadas), soma, quantidade e diferença. "Conciliar o grupo" com a soma igual; "Confirmar parcial" com a soma menor (o `ConfirmDialog` mostra o que falta); soma maior desabilita os dois com o motivo. Grupo bloqueado pela segregação mostra o motivo. Carregando, vazio e erro são os da tela.
- **Liquidações do aplicativo**: situação "Conferido sem extrato" e chip "Parcial" na linha; na conta de gateway sem extrato, quem aprova vê "Conferido sem extrato" (diálogo com motivo) e "Desfazer conferência".
- **Próximo passo:** depois de conciliar o grupo, "Ver o lote" (Liquidações) e, no parcial, o aviso de quanto falta.

## Testes
- Unidade (`SettlementGroupUnitTests`): grupo exato de 38 linhas, linha de fora tirada (1, 2 e 3 linhas), diferença sem soma exata, dois lançamentos no mesmo dia e sentido, só mesmo dia e sentido, grupo parcial, 500 linhas abaixo de 2 s, situação do lote.
- Integração (`SettlementGroupTests`, CI): sugestão e confirmação com o fornecedor de fora e a taxa no par 1×1; soma diferente só parcial, lote parcial, 1×1 e à mão recusados no parcial, soma maior recusada, linhas já conciliadas fora de outro grupo, completar o parcial; desfazer com auditoria; segregação do OFX; concorrência (mesmo grupo e dois parciais no mesmo lançamento); IDOR, transação de fora do lote e outra empresa; "Conferido sem extrato" (permissão, motivo, gateway, extrato no dia, desfazer, auditoria); carga de 500 linhas (`LoadTest`).
- Front (Vitest): soma, diferença e qual botão vale (conciliar, parcial ou nenhum) no grupo; rótulos da situação.
