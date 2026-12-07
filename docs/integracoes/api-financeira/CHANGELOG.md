# Changelog do contrato partner-finance-v1

Mudanças da API financeira para aplicativos parceiros (OpenAPI `partner-finance-v1`, em `/developers/partner-finance-v1.json`). A `v1` só cresce de forma aditiva: campo, rota, erro ou aviso novo. Remover ou mudar o sentido de algo vira `v2`, com convivência.

Regra do repositório: toda mudança na superfície do contrato (rota, escopo, parâmetro, campo, enum, erro ou aviso) ganha uma seção `## AAAA-MM-DD` no topo, com o que mudou e a linha "Impressão do contrato" que o teste `PartnerFinanceDocumentationTests` indica. Texto e exemplo não mudam a impressão.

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
