// Gerado pelo OpenApiDocumentTests (INT-03 CA 24) a partir do documento integration-v1. Não edite à mão: rode BQ_UPDATE_OPENAPI=1.
export type IntegrationRoute = { method: string; path: string; scope: string | null; operationId: string | null }

export const INTEGRATION_V1_ROUTES: readonly IntegrationRoute[] = [
  {
    "method": "GET",
    "path": "/api/v1/integration/webhooks/subscription",
    "scope": null,
    "operationId": "GetIntegrationWebhookSubscription"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/sandbox/events",
    "scope": null,
    "operationId": "IntegrationSendSandboxEvent"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/events",
    "scope": null,
    "operationId": "IntegrationListEvents"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/whatsapp-messages/{id}",
    "scope": "conecta.send_whatsapp",
    "operationId": "IntegrationGetWhatsAppMessage"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/whatsapp-messages",
    "scope": "conecta.send_whatsapp",
    "operationId": "IntegrationListWhatsAppMessages"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/whatsapp-messages/{id}/status",
    "scope": "conecta.send_whatsapp",
    "operationId": "IntegrationUpdateWhatsAppMessageStatus"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/whatsapp-opt-outs",
    "scope": null,
    "operationId": "IntegrationReportWhatsAppOptOut"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/whatsapp-opt-outs",
    "scope": null,
    "operationId": "IntegrationListWhatsAppOptOuts"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/whatsapp-opt-outs/{id}",
    "scope": null,
    "operationId": "IntegrationGetWhatsAppOptOut"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/connection",
    "scope": null,
    "operationId": "GetIntegrationConnection"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/customers",
    "scope": "parties.view",
    "operationId": "IntegrationSearchCustomers"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/customers",
    "scope": "parties.create",
    "operationId": "IntegrationCreateCustomer"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/customers/{id}",
    "scope": "parties.view",
    "operationId": "IntegrationGetCustomer"
  },
  {
    "method": "PATCH",
    "path": "/api/v1/integration/customers/{id}",
    "scope": "parties.edit",
    "operationId": "IntegrationPatchCustomer"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/customers/{id}/identity-challenges",
    "scope": "parties.view",
    "operationId": "IntegrationCreateIdentityChallenge"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/customers/{id}/identity-challenges/{challengeId}/verify",
    "scope": "parties.view",
    "operationId": "IntegrationVerifyIdentityChallenge"
  },
  {
    "method": "PUT",
    "path": "/api/v1/integration/parties/{externalId}",
    "scope": "parties.create|parties.edit",
    "operationId": "IntegrationPutParty"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/parties/{externalId}",
    "scope": "parties.view",
    "operationId": "IntegrationGetParty"
  },
  {
    "method": "PUT",
    "path": "/api/v1/integration/contracts/{externalId}",
    "scope": "projects.register_external",
    "operationId": "IntegrationPutContract"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/contracts/{externalId}",
    "scope": "projects.view",
    "operationId": "IntegrationGetContract"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/subscriptions/{externalId}/usage",
    "scope": "subscriptions.edit",
    "operationId": "IntegrationPostSubscriptionUsage"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/subscriptions/{externalId}",
    "scope": "subscriptions.view",
    "operationId": "IntegrationGetSubscription"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/customers/{id}/projects",
    "scope": "projects.view",
    "operationId": "IntegrationListCustomerProjects"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/quote-requests",
    "scope": "quotes.create",
    "operationId": "IntegrationCreateQuoteRequest"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/customers/{id}/charges",
    "scope": "finance.view",
    "operationId": "IntegrationListCustomerCharges"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/charges/{id}",
    "scope": "finance.view",
    "operationId": "IntegrationGetCharge"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/charges/{id}/pdf",
    "scope": "finance.view",
    "operationId": "IntegrationDownloadChargePdf"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/settlement-batches",
    "scope": "finance.create",
    "operationId": "IntegrationPostSettlementBatch"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/settlement-batches/{externalId}",
    "scope": "finance.view",
    "operationId": "IntegrationGetSettlementBatch"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/period-closings",
    "scope": "finance.create",
    "operationId": "IntegrationPostPeriodClosing"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/period-closings/{externalId}",
    "scope": "finance.view",
    "operationId": "IntegrationGetPeriodClosing"
  },
  {
    "method": "PUT",
    "path": "/api/v1/integration/receivables/{externalId}",
    "scope": "finance.create|finance.edit",
    "operationId": "IntegrationPutReceivable"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/receivables/{externalId}",
    "scope": "finance.view",
    "operationId": "IntegrationGetReceivable"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/receivables/{externalId}/cancel",
    "scope": "finance.edit",
    "operationId": "IntegrationCancelReceivable"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/receivables/{externalId}/pdf",
    "scope": "finance.view",
    "operationId": "IntegrationDownloadReceivablePdf"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/pending-operations/{id}",
    "scope": "finance.view",
    "operationId": "IntegrationGetPendingOperation"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/sandbox/receivables/{externalId}/pay",
    "scope": "finance.create",
    "operationId": "IntegrationSandboxPayReceivable"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/sandbox/receivables/{externalId}/overdue",
    "scope": "finance.create",
    "operationId": "IntegrationSandboxOverdueReceivable"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/sandbox/statement-lines",
    "scope": "finance.create",
    "operationId": "IntegrationSandboxStatementLines"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/orders",
    "scope": "sales.create",
    "operationId": "IntegrationCreateOrder"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/orders/{id}",
    "scope": "sales.view",
    "operationId": "IntegrationGetOrder"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/orders/{id}/confirm",
    "scope": "sales.create",
    "operationId": "IntegrationConfirmOrder"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/orders/{id}/charge",
    "scope": "sales.edit",
    "operationId": "IntegrationChargeOrder"
  },
  {
    "method": "POST",
    "path": "/api/v1/integration/orders/{id}/cancel",
    "scope": "sales.edit",
    "operationId": "IntegrationCancelOrder"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/orders/{id}/invoice",
    "scope": "fiscal.view",
    "operationId": "IntegrationGetOrderInvoice"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/customers/{id}/orders",
    "scope": "sales.view",
    "operationId": "IntegrationListCustomerOrders"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/invoices/{id}",
    "scope": "fiscal.view",
    "operationId": "IntegrationGetInvoice"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/invoices/{id}/danfe",
    "scope": "fiscal.view",
    "operationId": "IntegrationDownloadInvoiceDanfe"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/products",
    "scope": "catalog.view",
    "operationId": "IntegrationListProducts"
  },
  {
    "method": "GET",
    "path": "/api/v1/integration/products/{id}",
    "scope": "catalog.view",
    "operationId": "IntegrationGetProduct"
  }
]
