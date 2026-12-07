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

Impressão do contrato: `3a7ba12bfeec`

## 2026-12-07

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
