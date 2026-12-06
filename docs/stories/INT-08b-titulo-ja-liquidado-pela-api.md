# INT-08b — Título já liquidado pela API

| Campo | Valor |
|---|---|
| ID | INT-08b |
| Título | Título já liquidado pela API |
| Tamanho | P |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §4.3 (`settlement`) · [INT-08a](INT-08a-titulo-a-receber-pela-api.md) · [INT-13](INT-13-mapa-de-contas-do-aplicativo.md) · [INT-14a](INT-14a-lote-de-liquidacao-diario.md) · BNK-02 (estorno da baixa do banco) · BNK-03b (período de conciliação fechado) · FIN-01 |
| Dependências | INT-08a (na main, #398) |
| Bloqueia | — |
| Repositórios | ERP |
| Ordem | 10 (Feature B3) |

## User story
Como **financeiro**, quero **registrar um recebimento que já aconteceu fora do ERP**, para **o contas a receber e o caixa ficarem completos**.

## Critérios de aceite
1. Dado `PUT /api/v1/integration/receivables/{externalId}` com `settlement` (`paidOn`, `amount`, `accountKey`, `method?`), então o título nasce baixado na conta financeira da `accountKey` no mapa do aplicativo (INT-13), na data paga, com origem de baixa **Aplicativo** (`SettlementSource.PartnerApp`), na mesma gravação do título. Chave sem conta ativa no mapa: 422 `unknown_account_key` (a chave fica pendente no mapa, como no lote). A data paga vai da emissão do título até hoje (a emissão já fica nos 12 meses da INT-08a, M3); antes do saldo inicial da conta: 422.
2. Dado `settlement.amount` diferente do valor do título, então 422 `settlement_amount_mismatch` e nada é gravado (baixa parcial fica fora).
3. Dado título aberto do aplicativo, sem pagamento, quando reenviado com `settlement`, então é baixado (exige `finance.edit`, como toda alteração de título existente, M2); o boleto aberto do título é cancelado no banco (motivo "pago por outro meio") e a reemissão e a pendência de cobrança são limpas. Se o título já tem baixa (ou pagamento do banco aguardando conferência): 409 `receivable_not_editable`. O reenvio idêntico (mesmo corpo com o mesmo `settlement`) responde 200 `unchanged` e não baixa de novo.
4. Dado a baixa do aplicativo, quando uma pessoa a estorna, então só pela rota da baixa do banco (`…/reverse-bank`), com `finance.approve` e o 2FA de novo; pela rota comum, 403 `bank_settlement_requires_approval`. A tela mostra a etiqueta **Aplicativo** e o diálogo de estorno com aprovação.
5. Dado a baixa, então a transação de entrada (`Receipt`, "Recebimento CR-… (aplicativo)") fica **não conciliada** na conta e aparece na conciliação do lado do sistema, para parear com o extrato.
6. Dado a mesma `Idempotency-Key`, então a resposta é a mesma e nada duplica; dois envios do mesmo título ficam em fila pela trava do título (INT-08a CA 6).
7. Dado a competência do título fechada para o aplicativo (INT-09b), então 409 `period_closed`; dado a data paga dentro do período de conciliação fechado da conta (BNK-03b CA 11), então 409 `period_closed` (a API não tem quem aprove nem motivo).
8. Dado a baixa pelo aplicativo, então quem tem `finance.edit` é avisado (tipo `finance.partner_receivable_change`, link para o título), com o mesmo resumo por hora da INT-08a (acima de 5 cancelamentos, reduções e recebimentos na hora, um resumo).

- **Escopos e permissões:** `finance.create` para criar já baixado; `finance.edit` para baixar título que já existe (a rota do `PUT` já aceita qualquer das duas). Estorno no ERP: `finance.approve` com 2FA. Nenhuma ação nova no catálogo.
- **Auditoria:** a criação com baixa grava o título, a ligação, a baixa (`ReceivableSettlement`) e a transação (todos `IAuditable`); o estorno grava a baixa estornada e a transação inversa; o Proprietário é avisado do estorno (regra da FIN-01).
- **Ajuda:** `Ajuda/financeiro-receber-titulo.md` (seção "Título de aplicativo": recebimento informado pelo aplicativo e estorno com 2FA).
- **Migration:** `PartnerReceivableSettlementInt08b`, aditiva: coluna `finance.partner_receivables.settlement_method` (varchar 20, nula). A origem `PartnerApp` cabe na coluna `receivable_settlements.source` (varchar 10) sem mudança.

## Decisões tomadas sem o PO (opção conservadora)

| # | Dúvida | Decisão | Alternativa descartada |
|---|---|---|---|
| D1 | Regra do estorno | A baixa do aplicativo é tratada como a do banco: só `…/reverse-bank`, com `finance.approve` e 2FA (mesmo código de recusa `bank_settlement_requires_approval`, mensagem própria) | Estorno comum com `finance.edit` |
| D2 | Valor | Só a baixa do valor inteiro do título; sem juros, multa nem desconto (422 `settlement_amount_mismatch`) | Aceitar parcial ou com juros |
| D3 | Data paga | Da emissão do título até hoje; nunca antes do saldo inicial da conta | Aceitar data antes da emissão (pagamento antecipado vai pelo adiantamento, INT-14a) |
| D4 | Período de conciliação fechado | 409 `period_closed`, como o lote de liquidação (a API não tem motivo nem aprovador) | Aceitar e avisar o Proprietário |
| D5 | Título com boleto aberto | O boleto vai para o cancelamento no banco (`SettledOtherMeans`, job da BNK-01b); a baixa não espera o banco | Recusar a baixa enquanto houver boleto (o parceiro não tem como cancelar o boleto) |
| D6 | Permissão para baixar título existente | `finance.edit` (regra M2 da INT-08a para qualquer alteração); criar já baixado, `finance.create` | Só `finance.create` (o backlog), que deixaria um aplicativo sem `edit` marcar como pago qualquer título seu |
| D7 | Reenvio depois do estorno | O mesmo corpo responde `unchanged` e **não** baixa de novo (a pessoa estornou); um `settlement` diferente (outra data ou conta) baixa de novo, com aviso a quem tem `finance.edit` | Rebaixar sempre / recusar sempre |
| D8 | `method` | Opcional, da lista `pix`, `boleto`, `cartao`, `transferencia`, `dinheiro`, `outro`; só trilha (coluna `settlement_method`) | Obrigatório |
| D9 | Lote de liquidação × título (`receivableExternalIds`) | **Continua recusado** (422 `receivable_not_found`, mesmo código para não quebrar o contrato; mensagem nova: "informe o recebimento no próprio título"). Ligar a linha `recebimento` à baixa dos títulos (substituição do lote estornando baixas, soma contra os títulos, 409 `receivable_already_settled`) é maior que esta story e fica para story própria. Um recebimento entra por um caminho só (plano 4.3) — a ajuda diz isso | Ligar agora (a substituição do lote teria de estornar baixas, com 2FA) |
| D10 | Aviso | A cada baixa pelo aplicativo, aviso a quem tem `finance.edit`, no mesmo limite por hora da INT-08a (o recebimento passa a contar no resumo da hora) | Sem aviso |
| D11 | Saúde da integração (INT-15) | O alerta `receivables_changed` continua contando só cancelamentos e reduções; o recebimento não entra | Contar recebimentos no alerta diário |
| D12 | Resposta | O `GET`/`PUT` já trazia `paidAmount` e `paidOn`; nada novo na resposta (contrato só cresce no corpo do `PUT`) | Devolver o bloco `settlement` |

## Não faz (com motivo)
- Baixa parcial; juros, multa e desconto pela API (D2).
- Baixa de títulos pela linha `recebimento` do lote de liquidação (D9, story própria).
- Avisos `receivable.settled` ao aplicativo (INT-10).
- Alçada por valor na baixa pelo aplicativo (como a D19 da INT-08a, pendente do PO).

## Contrato da API (`partner-finance-v1`, aditivo)
- `PUT /api/v1/integration/receivables/{externalId}` ganha `settlement?`: `{ paidOn: "AAAA-MM-DD", amount, accountKey, method? }` (campo desconhecido recusado).
- Códigos novos: `settlement_amount_mismatch` (422). Reaproveitados: `unknown_account_key`, `receivable_not_editable`, `period_closed`.

## Testes
- Unidade (`PartnerReceivableUnitTests`): data paga (futura, antes da emissão), valor diferente (código), chave e forma; o hash muda com o `settlement`.
- Integração (`PartnerReceivableTests`, Testcontainers): criação já baixada (baixa `PartnerApp`, conta da chave, transação não conciliada, aviso), mesma chave e reenvio igual (`unchanged`, uma baixa só), 422 valor diferente e chave sem mapa (nada gravado), 409 já baixado, conciliação (lado do sistema), estorno (rota comum 403, sem 2FA 403 `two_factor_required`, com 2FA estorna e lança a saída), título aberto reenviado com `settlement` (baixado, boleto em cancelamento, sem reemissão), período de conciliação fechado (409), IDOR (outro aplicativo não usa a chave nem vê o título).
- Front (Vitest): `payment-review.test.ts` (estorno com aprovação para `Bank` e `PartnerApp`).
