# Changelog do contrato partner-finance-v1

Mudanças da API financeira para aplicativos parceiros (OpenAPI `partner-finance-v1`, em `/developers/partner-finance-v1.json`). A `v1` só cresce de forma aditiva: campo, rota, erro ou aviso novo. Remover ou mudar o sentido de algo vira `v2`, com convivência.

Regra do repositório: toda mudança na superfície do contrato (rota, escopo, parâmetro, campo, enum, erro ou aviso) ganha uma seção `## AAAA-MM-DD` no topo, com o que mudou e a linha "Impressão do contrato" que o teste `PartnerFinanceDocumentationTests` indica. Texto e exemplo não mudam a impressão.

## 2026-12-07 (teto de baixas automáticas, INT-18)

Aditivo. **Aviso prévio:** para aplicativos já conectados, o teto passa a valer **15 dias depois desta publicação**; até lá, nada muda. Aplicativo conectado a partir de hoje já nasce com o teto. No ambiente de teste o teto é baixo (3 baixas e R$ 1.000,00 por dia, R$ 500,00 por baixa), para o cenário aparecer cedo.

- **Resposta 202 nova** em `PUT /api/v1/integration/receivables/{externalId}` (com `settlement`, ou reduzindo o valor) e em `POST …/{externalId}/cancel`: a operação passou do teto de baixas automáticas do aplicativo (ou é um cancelamento acima da alçada da empresa) e espera uma pessoa no ERP. O corpo é o próprio título, na situação real (`open`), com `result: "pending_approval"` (valor novo de campo existente), `pendingOperationId` e `reason` (`daily_count`, `daily_amount`, `single_amount`, `approval_threshold`, `title_pending` ou `after_rejection`). Nada é recusado.
- **Campos novos** no título: `pendingOperationId` e `reason` (só quando há operação aguardando). `result` ganha `pending_approval` e `rejected` (o mesmo corpo de uma operação já recusada: nada é executado).
- **Rota nova:** `GET /api/v1/integration/pending-operations/{id}` (`finance.view`), só da operação do próprio aplicativo: `pending_approval`, `approved`, `rejected` (com `rejectCode`: `not_recognized`, `duplicate`, `wrong_amount` ou `other`) ou `not_executed` (com `notExecutedCode`).
- **Avisos novos:** `receivable.operation_rejected` e `receivable.operation_not_executed`. A operação aprovada usa os avisos de sempre (`receivable.settled`, `receivable.cancelled`).
- Nenhum código de erro novo. Enquanto uma operação do título aguarda, outra mudança do mesmo tipo responde `409 receivable_not_editable`.

Impressão do contrato: `8c6ed9aff608`

## 2026-12-07 (REC-01g)

Uso da assinatura (aditivo):

- **Assinatura:** `GET /api/v1/integration/subscriptions/{externalId}` (escopo `subscriptions.view`), com itens, quantidades e o uso das últimas competências; `contractExternalId` na query quando o mesmo `externalId` de assinatura existe em mais de um contrato.
- **Uso do mês:** `POST /api/v1/integration/subscriptions/{externalId}/usage` (escopo `subscriptions.edit`, `Idempotency-Key` obrigatória), por mês calendário (`competence` `AAAA-MM`), com a quantidade por `itemCode`.
- **Erros novos:** `usage_period_billed` (409, o título da competência já saiu), `usage_period_locked` (409, a quantidade da competência foi informada ou confirmada por uma pessoa no ERP e o aplicativo mandou outra) e `subscription_not_active` (409).
- **Cobrança pelo ERP (opt-in):** campo opcional `billingByErp` em `subscriptions[]` do `PUT /api/v1/integration/contracts/{externalId}` (ausente: nada muda; a assinatura nova nasce `false`); a leitura do contrato e a da assinatura passam a trazer `billingByErp`. Sem o opt-in, o ERP não gera título da assinatura do aplicativo.
- **Comportamento:** reenviar as mesmas quantidades da competência é idempotente (nada muda); a variação compara com o último mês cobrado ou confirmado; a competência vai até o mês seguinte ao atual; `GET /subscriptions/{externalId}` com código repetido em mais de um contrato responde 422 em `contractExternalId`.

Impressão do contrato: `ec24c72c054f`

## 2026-12-07

Correção (LGPD): os avisos `invoice.*` deixaram de ser entregues a todo aplicativo com o escopo `fiscal.view`. Nota sem aplicativo dono não gera aviso para aplicativo nenhum; o aviso volta quando a nota passar a ser ligada ao aplicativo de origem (FIS-07). Sem mudança no formato dos avisos nem na impressão do contrato.

Primeira publicação do contrato (INT-16), com o que já estava em produção:

- **Cliente pagador:** `PUT` e `GET /api/v1/integration/parties/{externalId}` (INT-07a).
- **Contrato:** `PUT` e `GET /api/v1/integration/contracts/{externalId}`, com acordo comercial e assinaturas (INT-07b).
- **Título a receber:** `PUT` e `GET /api/v1/integration/receivables/{externalId}`, `POST …/{externalId}/cancel`, `GET …/{externalId}/pdf` e o `settlement` do título já liquidado (INT-08a, INT-08b).
- **Lote de liquidação:** `POST /api/v1/integration/settlement-batches` e `GET …/{externalId}` (INT-14a, INT-14b).
- **Fechamento de competência:** `POST /api/v1/integration/period-closings` e `GET …/{externalId}` (INT-09a, INT-09b).
- **Avisos:** `receivable.issued`, `receivable.settled`, `receivable.overdue`, `receivable.cancelled`, `invoice.authorized`, `period_closing.accepted`, `period_closing.rejected`, `app.disconnected` e `ping`; releitura por `GET /api/v1/integration/events` (INT-10).
- **Ambiente de teste:** `POST /api/v1/integration/sandbox/events`, `…/sandbox/receivables/{externalId}/pay`, `…/sandbox/receivables/{externalId}/overdue` e `…/sandbox/statement-lines` (INT-12a, INT-12b).
- **Ainda não publicado:** uso da assinatura (`POST /subscriptions/{externalId}/usage`); os escopos `subscriptions.*` já constam.

Impressão do contrato: `3440a60aa628`
