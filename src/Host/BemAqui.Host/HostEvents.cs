using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Identity.Contracts;

namespace BemAqui.Host;

/// <summary>Eventos de integração conhecidos pelo processo (API e CLI usam a mesma lista).</summary>
public static class HostEvents
{
    public static void Register(IntegrationEventRegistry events)
    {
        ArgumentNullException.ThrowIfNull(events);
        events.AddEmailEvents().AddWebhookEvents().AddEvent<UserActivated>()
            // INT-01: vida da conexão do aplicativo (os consumidores da INT-02 só encerram ou suspendem a inscrição).
            // INT-18 CA 6: o teto de baixas do aplicativo parceiro nasce na primeira conexão (reconectar mantém).
            .AddHandler<AppConnected, BemAqui.Finance.Application.PartnerLimits.PartnerLimitConnectionConsumer>()
            // PRC-05: o custo mudou (custo médio, custo-hora do cargo, estrutura padrão liberada) → fila e job do recálculo da Precificação.
            .AddHandler<BemAqui.Engineering.Contracts.StandardBomReleased, BemAqui.Pricing.Application.PriceRecalcConsumers>()
            .AddHandler<BemAqui.Inventory.Contracts.ItemAverageCostChanged, BemAqui.Pricing.Application.PriceRecalcConsumers>()
            .AddHandler<BemAqui.HR.Contracts.HourlyCostChanged, BemAqui.Pricing.Application.PriceRecalcConsumers>()
            // MKT-00f: "disponível mudou" do Estoque (só ids), sem consumidor nesta história (a MKT-00g2 consome); o tempo do outbox à entrega vira métrica.
            .MeasureDelivery<BemAqui.Inventory.Contracts.StockAvailabilityChanged>()
            .AddHandler<BemAqui.Inventory.Contracts.StockAvailabilityChanged, BemAqui.Marketplaces.Application.Orders.ChannelOrderStockConsumer>()
            .MeasureDelivery<BemAqui.Inventory.Contracts.StockAvailabilityBulkChanged>()
            // INT-02 CA 3: a vida da conexão só encerra (com o último app.disconnected) ou suspende a inscrição de avisos.
            .AddHandler<AppConnectionRevoked, BemAqui.Identity.Application.ConnectedApps.OutboundSubscriptionConsumers>()
            .AddHandler<AppConnectionSuspended, BemAqui.Identity.Application.ConnectedApps.OutboundSubscriptionConsumers>()
            // INT-02 CA 7: cada módulo dono traduz os seus eventos de contrato para os avisos públicos do catálogo v1.
            .AddHandler<BemAqui.Sales.Contracts.OrderCreated, BemAqui.Sales.Application.SalesOrderWebhooks>()
            .AddHandler<BemAqui.Sales.Contracts.OrderConfirmed, BemAqui.Sales.Application.SalesOrderWebhooks>()
            .AddHandler<BemAqui.Sales.Contracts.OrderPaid, BemAqui.Sales.Application.SalesOrderWebhooks>()
            // VND-02b-2 CA 1: pedido pago com o Fiscal liberado ganha o rascunho da NF-e (nunca emitido sozinho).
            .AddHandler<BemAqui.Sales.Contracts.OrderPaid, BemAqui.Fiscal.Application.Invoices.SaleInvoiceDraftConsumer>()
            .AddHandler<BemAqui.Sales.Contracts.OrderCancelled, BemAqui.Fiscal.Application.Invoices.SaleInvoiceDraftConsumer>()
            .AddHandler<BemAqui.Sales.Contracts.OrderCancelled, BemAqui.Sales.Application.SalesOrderWebhooks>()
            // VND-02b-1 CA 14: separado, enviado e entregue (sem dado pessoal e sem rastreio).
            .AddHandler<BemAqui.Sales.Contracts.OrderPicked, BemAqui.Sales.Application.SalesOrderWebhooks>()
            .AddHandler<BemAqui.Sales.Contracts.OrderShipped, BemAqui.Sales.Application.SalesOrderWebhooks>()
            .AddHandler<BemAqui.Sales.Contracts.OrderDelivered, BemAqui.Sales.Application.SalesOrderWebhooks>()
            // VND-02b-2 CA 23: pedido faturado (NF-e autorizada ou informada por fora).
            .AddHandler<BemAqui.Sales.Contracts.OrderInvoiced, BemAqui.Sales.Application.SalesOrderWebhooks>()
            // VND-02b-2 CA 6, 10, 11 e 14: a nota da venda fatura o pedido ou o devolve a separado (relendo a situação atual da nota, A4).
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceAuthorized, BemAqui.Sales.Application.SalesOrderInvoiceConsumers>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceCancelled, BemAqui.Sales.Application.SalesOrderInvoiceConsumers>()
            .AddHandler<BemAqui.Finance.Contracts.BillingSlipIssued, BemAqui.Finance.Application.BillingSlipWebhooks>()
            .AddHandler<BemAqui.Finance.Contracts.BillingSlipCancelled, BemAqui.Finance.Application.BillingSlipWebhooks>()
            .AddHandler<BemAqui.Finance.Contracts.BillingSlipPaid, BemAqui.Finance.Application.BillingSlipWebhooks>()
            // INT-08a CA 3: o boleto antigo do título do aplicativo que mudou foi cancelado no banco; sai o novo.
            .AddHandler<BemAqui.Finance.Contracts.BillingSlipCancelled, BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableSlipConsumer>()
            // Revisão de segurança (M1): cancelamento recusado ou boleto expirado tira o título da reemissão pendente.
            .AddHandler<BemAqui.Finance.Contracts.BillingSlipCancelRefused, BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableSlipConsumer>()
            // INT-09b: fechamento aceito ou recusado vira o aviso period_closing.* só para o aplicativo que enviou.
            .AddHandler<BemAqui.Finance.Contracts.PartnerPeriodClosingAccepted, BemAqui.Finance.Application.PartnerClosingWebhooks>()
            .AddHandler<BemAqui.Finance.Contracts.PartnerPeriodClosingRejected, BemAqui.Finance.Application.PartnerClosingWebhooks>()
            // INT-10: título de aplicativo emitido, quitado, vencido ou cancelado vira o aviso receivable.* só para o aplicativo dono.
            .AddHandler<BemAqui.Finance.Contracts.PartnerReceivableNoticeRaised, BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableWebhooks>()
            // INT-18 CA 9 (D12): operação do aplicativo recusada ou não executada vira o aviso receivable.operation_* só para o aplicativo dono.
            .AddHandler<BemAqui.Finance.Contracts.PartnerOperationDecided, BemAqui.Finance.Application.PartnerLimits.PartnerOperationWebhooks>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceAuthorized, BemAqui.Fiscal.Application.Invoices.InvoiceWebhooks>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceCancelled, BemAqui.Fiscal.Application.Invoices.InvoiceWebhooks>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceRejected, BemAqui.Fiscal.Application.Invoices.InvoiceWebhooks>()
            // LGPD-01b CA 9: titular anonimizado; o Financeiro troca o retrato do favorecido nas OPs terminadas.
            .AddHandler<BemAqui.BuildingBlocks.Privacy.SubjectAnonymized, BemAqui.Finance.Application.SubjectAnonymizedConsumer>()
            // CAD-06 → CAD-04a: o % de encargos recalcula o custo-hora dos cargos.
            .AddHandler<PayrollChargesChanged, BemAqui.HR.Application.PayrollChargesChangedHandler>()
            // EXE-04b CA 7: o custo-hora novo do cargo recompõe os lançamentos de horas "Sem custo-hora" dos projetos abertos.
            .AddHandler<BemAqui.HR.Contracts.HourlyCostChanged, BemAqui.Commercial.Application.ProjectTimeConsumers>()
            // FIS-02a → FIS-02b CA 6: valores fiscais mudaram; as regras afetadas ganham o aviso "A revisar" (nenhuma muda sozinha).
            .AddHandler<BemAqui.Fiscal.Contracts.FiscalSettingsChanged, BemAqui.Fiscal.Application.TaxRules.TaxRuleReviewConsumer>()
            // FIS-03a CA 11 e 12 (ADR 0025 adendo, D4): a NF-e autorizada vira o imposto realizado na razão do projeto (InvoiceTax); nenhum
            // consumidor no Inventory (a nota só referencia o romaneio). Rejeitada e denegada são só aviso.
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceAuthorized, BemAqui.Commercial.Application.InvoiceTaxConsumer>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceAuthorized, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            // FIS-03b CA 5 (D12): o cancelamento vira o reverso do imposto na razão do projeto (InvoiceTaxReversal); a receita sai pelo
            // IOutgoingInvoices (a nota cancelada deixa de contar) e nada muda no estoque (nenhum consumidor no Inventory).
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceCancelled, BemAqui.Commercial.Application.InvoiceTaxReversalConsumer>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceCancelled, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddEvent<BemAqui.Fiscal.Contracts.InvoiceRejected>()
            .AddEvent<BemAqui.Fiscal.Contracts.InvoiceDenied>()
            // EXE-04b CA 3: o desligamento para o cronômetro aberto do funcionário.
            .AddHandler<BemAqui.HR.Contracts.EmployeeTerminated, BemAqui.Commercial.Application.ProjectTimeConsumers>()
            .AddEvent<BemAqui.HR.Contracts.EmployeeSalaryChanged>()
            // Orçamentos e contratos (COM-01b a COM-04b).
            .AddEvent<BemAqui.Commercial.Contracts.QuoteLost>()
            .AddEvent<BemAqui.Commercial.Contracts.QuoteExpired>()
            .AddEvent<BemAqui.Commercial.Contracts.QuoteApproved>()
            // Sem consumidor no ERP: registrado para não ir à dead-letter ("Tipo de evento não registrado").
            .AddEvent<BemAqui.Commercial.Contracts.QuoteSent>()
            // PRD-01 CA 1 a 4: o equipamento vira OS de fabricação.
            .AddHandler<BemAqui.Commercial.Contracts.ProjectItemCreated, BemAqui.Production.Application.FabricationProjectItemCreatedConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ContractSigned, BemAqui.Finance.Application.ContractSignedConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ProjectFabricated, BemAqui.Finance.Application.MilestoneReachedConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ProjectDelivered, BemAqui.Finance.Application.MilestoneReachedConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ProjectDelivered, BemAqui.Commercial.Application.ContractCompletionConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.TechnicalAcceptance, BemAqui.Finance.Application.MilestoneReachedConsumer>()
            // EXE-01a: aceite do cliente conclui o contrato (CA 20); o desfazer volta o título de aceite (CA 18) e reabre o contrato da corrida (CA 21).
            .AddHandler<BemAqui.Commercial.Contracts.TechnicalAcceptance, BemAqui.Commercial.Application.ContractCompletionConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.TechnicalAcceptanceReverted, BemAqui.Finance.Application.MilestoneRevertedConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.TechnicalAcceptanceReverted, BemAqui.Commercial.Application.ContractCompletionConsumer>()
            .AddEvent<BemAqui.Commercial.Contracts.ProjectStarted>()
            // EXE-03b e EXE-05a: etapa do modelo concluída libera as parcelas "ao concluir a etapa"; reaberta (EXE-03c) as devolve
            // pelo mesmo consumidor do desfazer aceite (tudo ou nada).
            .AddHandler<BemAqui.Commercial.Contracts.ProjectStageCompleted, BemAqui.Finance.Application.MilestoneReachedConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ProjectStageReopened, BemAqui.Finance.Application.MilestoneRevertedConsumer>()
            // EXE-03c CA 5: entrega desfeita pela etapa (sem parcela ligada): o Finance tira o gatilho Delivered do registro.
            .AddHandler<BemAqui.Commercial.Contracts.ProjectDeliveryReverted, BemAqui.Finance.Application.MilestoneRevertedConsumer>()
            // REC-01a CA 8: a assinatura com início por evento ativa na entrega, no aceite ou na conclusão da etapa do projeto do contrato (uma vez só).
            .AddHandler<BemAqui.Commercial.Contracts.ProjectDelivered, BemAqui.Commercial.Application.SubscriptionActivationConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.TechnicalAcceptance, BemAqui.Commercial.Application.SubscriptionActivationConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ProjectStageCompleted, BemAqui.Commercial.Application.SubscriptionActivationConsumer>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionActivated>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionMigrated>()
            // REC-01d: reajuste anual confirmado (sem dado pessoal); o aviso ao cliente sai pela fila de e-mail na mesma transação.
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionAdjusted>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionSuspended>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionResumed>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionCancelled>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionCancellationUndone>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionEnded>()
            .AddEvent<BemAqui.Commercial.Contracts.SubscriptionPlanChanged>()
            .AddHandler<BemAqui.Commercial.Contracts.ContractCancelled, BemAqui.Finance.Application.ContractCancelledConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ContractAmended, BemAqui.Finance.Application.ContractAmendedConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ContractCancelled, BemAqui.Production.Application.InstallationContractCancelledConsumer>()
            // PRD-01 CA 18: handler próprio da fabricação; CA 16: a EST-02 consome o cancelamento da OS.
            .AddHandler<BemAqui.Commercial.Contracts.ContractCancelled, BemAqui.Production.Application.FabricationContractCancelledConsumer>()
            // PLN-01b CA 2: o aditivo (prazo) e o cancelamento do contrato pedem o recálculo do plano; CA 7 e 10: a previsão do projeto vai
            // ao Commercial (commercial.project_forecasts, só o computedAt mais novo) com o aviso de risco.
            .AddHandler<BemAqui.Commercial.Contracts.ContractAmended, BemAqui.Production.Application.PlanningContractConsumers>()
            .AddHandler<BemAqui.Commercial.Contracts.ContractCancelled, BemAqui.Production.Application.PlanningContractConsumers>()
            .AddHandler<BemAqui.Production.Contracts.ProjectForecastChanged, BemAqui.Commercial.Application.ProjectForecastConsumer>()
            // Sem consumidor no ERP: registrados para não ir à dead-letter (revisão liberada do configurador e status da conta do canal).
            .AddEvent<BemAqui.Configurator.Contracts.ConfiguratorRevisionReleased>()
            // MKT-00j1 CA 4: conta de volta a "Conectada" com a importação ligada pede a varredura de pedidos.
            .AddHandler<BemAqui.Marketplaces.Contracts.ChannelAccountStatusChanged, BemAqui.Marketplaces.Application.Orders.OrdersSweepOnStatusConsumer>()
            .AddHandler<BemAqui.BuildingBlocks.Privacy.SubjectAnonymized, BemAqui.Marketplaces.Application.Orders.BuyerDataSubjectAnonymizedConsumer>()
            // MKT-00g2 CA 1, 5 e 10: o disponível mudou enfileira o envio; a conta de volta a "Conectada" pede a conferência completa antes de enviar.
            .AddHandler<BemAqui.Marketplaces.Contracts.ChannelAccountStatusChanged, BemAqui.Marketplaces.Application.Stock.StockOnStatusConsumer>()
            .AddHandler<BemAqui.Inventory.Contracts.StockAvailabilityChanged, BemAqui.Marketplaces.Application.Stock.StockAvailabilityConsumer>()
            .AddHandler<BemAqui.Inventory.Contracts.StockAvailabilityBulkChanged, BemAqui.Marketplaces.Application.Stock.StockAvailabilityConsumer>()
            // MKT-00g2 revisão M3: o pedido importado retoma as altas que esperavam os pedidos (sem reenfileiramento a cada minuto).
            .AddHandler<BemAqui.Marketplaces.Contracts.ChannelOrderImported, BemAqui.Marketplaces.Application.Stock.StockOrdersImportedConsumer>()
            // MKT-00j2 CA 17: pendência nova vira aviso agrupado no sino; CA 11: saldo que entra completa a reserva do "Vendido sem saldo".
            .AddHandler<BemAqui.Marketplaces.Contracts.ChannelOrderNeedsAction, BemAqui.Marketplaces.Application.Orders.ChannelOrderNeedsActionConsumer>()
            // MKT-00e1 CA 3: a conta conectada pede a primeira importação de anúncios (só enfileira; a fila chama o canal).
            .AddHandler<BemAqui.Marketplaces.Contracts.ChannelAccountConnected, BemAqui.Marketplaces.Application.Listings.ListingImportConsumer>()
            // MKT-00m1 CA 11: o repasse importado (só ids e valor); a confirmação e a baixa são da MKT-00m2.
            .AddEvent<BemAqui.Marketplaces.Contracts.ChannelPayoutImported>()
            .AddEvent<BemAqui.Marketplaces.Contracts.ChannelPayoutConfirmed>()
            .AddEvent<BemAqui.Marketplaces.Contracts.ChannelPayoutUnconfirmed>()
            // MKT-00e2 CA 18: produto desativado, excluído ou reativado abre ou fecha a pendência do vínculo do anúncio (só com o módulo liberado).
            .AddHandler<BemAqui.Catalog.Contracts.ProductChanged, BemAqui.Marketplaces.Application.Links.ProductLinkConsumer>()
            // MKT-00n CA 13: o imposto da nota autorizada em produção vai ao pedido do canal; a nota cancelada devolve o pedido ao imposto estimado.
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceAuthorized, BemAqui.Marketplaces.Application.Results.ChannelInvoiceTaxConsumer>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceCancelled, BemAqui.Marketplaces.Application.Results.ChannelInvoiceTaxConsumer>()
            // MKT-00k1 CA 9 e 12: a nota cancelada fecha a tarefa "Cancelar ou devolver a nota" e relê o pedido; o pedido de venda cancelado fecha as pendências e,
            // se o canal ainda mostra o pedido ativo, abre "Cancelar no canal".
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceCancelled, BemAqui.Marketplaces.Application.Orders.ChannelOrderInvoiceCancelledConsumer>()
            .AddHandler<BemAqui.Sales.Contracts.OrderCancelled, BemAqui.Marketplaces.Application.Orders.ChannelOrderCancelledConsumer>()
            // MKT-00k2 CA 14: a devolução de venda do pedido concluída fecha a tarefa "Receber a devolução" com quem e quando.
            .AddHandler<BemAqui.Sales.Contracts.OrderSaleReturnCompleted, BemAqui.Marketplaces.Application.Orders.ChannelReturnCompletedConsumer>()
            // MKT-00p CA 13 e 16: a nota autorizada do pedido do canal entra na fila de entrega ao canal; a cancelada depois de entregue abre o alerta.
            .AddHandler<BemAqui.Sales.Contracts.OrderInvoiced, BemAqui.Marketplaces.Application.Orders.ChannelInvoiceConsumer>()
            .AddHandler<BemAqui.Fiscal.Contracts.InvoiceCancelled, BemAqui.Marketplaces.Application.Orders.ChannelInvoiceConsumer>()
            // ENG-02 CA 8 e 13 e EST-02 CA 1 e 2: BOM liberada e revisada; o Inventory reconcilia as reservas a partir do IBoms (ADR 0023 §6).
            .AddHandler<BemAqui.Engineering.Contracts.BomReleased, BemAqui.Inventory.Application.ReservationConsumers>()
            .AddHandler<BemAqui.Engineering.Contracts.BomRevised, BemAqui.Inventory.Application.ReservationConsumers>()
            // EST-02 CA 9 e 10 (ADR 0023 §6): o cancelamento e a conclusão da OS reconciliam as reservas pela fonte (alvo 0).
            .AddHandler<BemAqui.Production.Contracts.ProductionOrderCancelled, BemAqui.Inventory.Application.ReservationConsumers>()
            .AddHandler<BemAqui.Production.Contracts.ProductionOrderCompleted, BemAqui.Inventory.Application.ReservationConsumers>()
            // CMP-01 CA 5 a 8: StockShortageChanged é só aviso; o Purchasing recompõe a SC a partir das faltas abertas (ADR 0023 §6).
            .AddHandler<BemAqui.Inventory.Contracts.StockShortageChanged, BemAqui.Purchasing.Application.StockShortageChangedHandler>()
            // CFG-05a CA 6: item que muda de "Como é suprido" faz a Compras recompor a falta das OS que o usam e avisar quem compra.
            .AddHandler<BemAqui.Inventory.Contracts.ItemSupplyModeChanged, BemAqui.Purchasing.Application.ItemSupplyModeChangedHandler>()
            // CFG-05a CA 9: o PCP é avisado da falta de Fabricado sem OS aberta, uma vez por OS de origem.
            .AddHandler<BemAqui.Inventory.Contracts.StockShortageChanged, BemAqui.Production.Application.MakeShortageNoticeHandler>()
            // PRD-06a2 CA 10: o estorno da conclusão reconcilia a reserva da OS a partir da BOM liberada vigente.
            .AddHandler<BemAqui.Production.Contracts.ProductionOrderCompletionReversed, BemAqui.Inventory.Application.ReservationConsumers>()
            // PRD-05: decisões de qualidade no outbox para a DSH-03 e o PNL-01.
            .AddEvent<BemAqui.Production.Contracts.QualityApproved>()
            .AddEvent<BemAqui.Production.Contracts.QualityRejected>()
            // PRD-06b CA 4 e 11: romaneio expedido e estornado, só avisos e painéis (a baixa e as séries já são síncronas, D4).
            .AddEvent<BemAqui.Production.Contracts.ShipmentDispatched>()
            .AddEvent<BemAqui.Production.Contracts.ShipmentReversed>()
            // PRD-02 CA 8: "Concluir etapa" tira a OS de Aberta; o Commercial passa o projeto a InProgress.
            .AddHandler<BemAqui.Production.Contracts.ProductionStepStarted, BemAqui.Commercial.Application.FabricationConsumers>()
            // PRD-06a1 CA 7 e 10: a última OS de fabricação concluída passa o projeto a Fabricated (ProjectFabricated libera a parcela); o
            // estorno da conclusão volta o projeto a InProgress e avisa o Financeiro. A PRD-06a2 acrescenta a entrada no estoque.
            .AddHandler<BemAqui.Production.Contracts.ProductionOrderCompleted, BemAqui.Commercial.Application.FabricationCompletionConsumers>()
            .AddHandler<BemAqui.Production.Contracts.ProductionOrderCompletionReversed, BemAqui.Commercial.Application.FabricationCompletionConsumers>()
            .AddHandler<BemAqui.Production.Contracts.ProductionOrderCancelled, BemAqui.Commercial.Application.ComponentOrderCancelledConsumer>()
            // PRD-03a e PRD-04: apontamento fechado e corrigido viram custo de mão de obra na razão commercial.project_costs (ADR 0025 §2);
            // o que foi fechado antes da PRD-04 entra pela recomposição (D3, LaborCostBackfillJob).
            .AddHandler<BemAqui.Production.Contracts.LaborEntryClosed, BemAqui.Commercial.Application.LaborCostConsumer>()
            .AddHandler<BemAqui.Production.Contracts.LaborEntryCorrected, BemAqui.Commercial.Application.LaborCostConsumer>()
            // EST-01a e EST-03: saída e devolução de material com projeto viram custo de material na razão commercial.project_costs
            // (ADR 0025 §2); o que foi publicado antes do consumidor entra pela recomposição (D3, MaterialCostBackfillJob).
            .AddHandler<BemAqui.Inventory.Contracts.StockIssued, BemAqui.Commercial.Application.MaterialCostConsumer>()
            .AddHandler<BemAqui.Inventory.Contracts.StockReturned, BemAqui.Commercial.Application.MaterialCostConsumer>()
            // CFG-03b CA 25 (A-11): o memorial validado só marca o item do orçamento que o aplicou, para a faixa "O memorial mudou depois de aplicado".
            .AddHandler<BemAqui.Configurator.Contracts.ConfigurationValidated, BemAqui.Commercial.Application.ConfigurationValidatedConsumer>()
            // CFG-04b CA 3 e 7: a revisão validada que muda o que foi vendido avisa o gerente do projeto (sem criar aditivo); a Engenharia avisa a BOM liberada da revisão anterior.
            .AddHandler<BemAqui.Configurator.Contracts.ConfigurationRevised, BemAqui.Commercial.Application.ConfigurationRevisedConsumer>()
            .AddHandler<BemAqui.Configurator.Contracts.ConfigurationRevised, BemAqui.Engineering.Application.ConfigurationRevisedBomConsumer>()
            // OS de instalação (COM-06).
            .AddHandler<BemAqui.Production.Contracts.InstallationStarted, BemAqui.Commercial.Application.InstallationConsumers>()
            .AddHandler<BemAqui.Production.Contracts.InstallationAccepted, BemAqui.Commercial.Application.InstallationConsumers>()
            // FIS-06 CA 1: a instalação aceita entra na fila "A emitir" da NFS-e (e na pauta).
            .AddHandler<BemAqui.Production.Contracts.InstallationAccepted, BemAqui.Fiscal.Application.Invoices.Nfse.InstallationBillingConsumer>()
            // Financeiro (FIN-01, FIN-03a).
            .AddHandler<BemAqui.Finance.Contracts.ReceivableSettled, BemAqui.Commercial.Application.ContractCompletionConsumer>()
            .AddEvent<BemAqui.Finance.Contracts.PaymentOrderSubmitted>()
            .AddEvent<BemAqui.Finance.Contracts.PaymentOrderApproved>()
            .AddEvent<BemAqui.Finance.Contracts.PaymentOrderPaid>()
            .AddEvent<BemAqui.Finance.Contracts.PaymentOrderLevelReleased>()
            // PAG-01: a forma de pagamento mudou; o modelo de leitura do caixa (pos.catalog_items) é refeito pela fonte (OFF-01).
            .AddHandler<BemAqui.Finance.Contracts.PaymentMethodChanged, BemAqui.Pos.Application.PosCatalogProjector>()
            // VND-01: venda concluída ou cancelada no canal sem caixa. O Sales baixa (e estorna) o estoque pelo IStockMovements; o Financeiro recompõe o
            // recebível do dia e canal pela fonte (ISaleLookup). Os dois são idempotentes (inbox + regra).
            .AddHandler<BemAqui.Sales.Contracts.SaleCompleted, BemAqui.Sales.Application.SaleStockConsumer>()
            .AddHandler<BemAqui.Sales.Contracts.SaleCancelled, BemAqui.Sales.Application.SaleStockConsumer>()
            // PDV-05: a falta da venda do caixa foi aplicada em Estoque → Divergências; a baixa da venda deixa de ter falta.
            .AddHandler<BemAqui.Inventory.Contracts.StockShortfallApplied, BemAqui.Sales.Application.SaleStockConsumer>()
            .AddHandler<BemAqui.Sales.Contracts.SaleCompleted, BemAqui.Finance.Application.SaleReceivablesConsumer>()
            .AddHandler<BemAqui.Sales.Contracts.SaleCancelled, BemAqui.Finance.Application.SaleReceivablesConsumer>()
            // CAT-01: produto e preço mudaram; o modelo de leitura do caixa (pos.catalog_items) relê a fonte pelo IPosCatalogFeed (OFF-01).
            .AddHandler<BemAqui.Catalog.Contracts.ProductChanged, BemAqui.Pos.Application.PosCatalogProjector>()
            .AddHandler<BemAqui.Catalog.Contracts.PriceChanged, BemAqui.Pos.Application.PosCatalogProjector>()
            // CAT-03a (A1): a tabela inteira foi reprecificada; o caixa das lojas dela relê todos os produtos vendáveis.
            .AddHandler<BemAqui.Catalog.Contracts.PriceListRepriced, BemAqui.Pos.Application.PosCatalogProjector>()
            // MKT-00h CA 5 e 14: preço de um produto enfileira o envio dos vínculos dele; tabela reprecificada pede uma conferência por conta afetada; desativada desliga "Enviar preço".
            .AddHandler<BemAqui.Catalog.Contracts.PriceChanged, BemAqui.Marketplaces.Application.Price.PriceCatalogConsumer>()
            .AddHandler<BemAqui.Catalog.Contracts.PriceListRepriced, BemAqui.Marketplaces.Application.Price.PriceCatalogConsumer>()
            // MKT-06a CA 8: produto, preço, tabela ou disponível mudou: as pendências das fichas do anúncio abertas daquele produto (ou da conta) são recalculadas.
            .AddHandler<BemAqui.Catalog.Contracts.ProductChanged, BemAqui.Marketplaces.Application.Listings.ListingDraftConsumers>()
            .AddHandler<BemAqui.Catalog.Contracts.PriceChanged, BemAqui.Marketplaces.Application.Listings.ListingDraftConsumers>()
            .AddHandler<BemAqui.Catalog.Contracts.PriceListRepriced, BemAqui.Marketplaces.Application.Listings.ListingDraftConsumers>()
            .AddHandler<BemAqui.Inventory.Contracts.StockAvailabilityChanged, BemAqui.Marketplaces.Application.Listings.ListingDraftConsumers>()
            // CX-01 CA 9: abertura, sangria e suprimento do caixa viram transferência Cofre <-> Caixa do PDV no Financeiro, uma por movimento.
            .AddHandler<BemAqui.Pos.Contracts.CashMovementRecorded, BemAqui.Finance.Application.PosCashMovementConsumer>()
            // CX-03: o caixa fechado vira os títulos da sessão (cartão contra a adquirente, Pix a conciliar, dinheiro baixado na gaveta) e a quebra; a
            // reabertura estorna. Idempotente pela chave do título e pelo id da transferência da quebra.
            .AddHandler<BemAqui.Pos.Contracts.CashSessionClosed, BemAqui.Finance.Application.CashSessionFinanceConsumer>()
            .AddHandler<BemAqui.Pos.Contracts.CashSessionReopened, BemAqui.Finance.Application.CashSessionFinanceConsumer>()
            // OFF-02: venda descartada no caixa. PDV-06: o vale abatido para ela volta ao vale.
            .AddHandler<BemAqui.Pos.Contracts.PosSaleDiscarded, BemAqui.Sales.Application.StoreCreditService>()
            // PDV-06: a venda concluída devolve ao vale o abatimento sem pagamento capturado e liga a troca; a cancelada devolve tudo ao vale.
            .AddHandler<BemAqui.Sales.Contracts.SaleCompleted, BemAqui.Sales.Application.StoreCreditService>()
            .AddHandler<BemAqui.Sales.Contracts.SaleCancelled, BemAqui.Sales.Application.StoreCreditService>()
            // PDV-06: devolução concluída; o Financeiro lança o vale-troca como passivo e reduz o título da adquirente no estorno de cartão.
            .AddHandler<BemAqui.Sales.Contracts.SaleReturned, BemAqui.Finance.Application.CashSessionFinanceConsumer>()
            // VND-02a: pedido de venda. A baixa do título SalesOrder vira o pedido pago (venda pela ingestão da VND-01); o boleto cancelado ou vencido sem
            // pagamento devolve o pedido a aberto. Os eventos do pedido vão ao outbox para a INT-02 (avisos) e a VND-02b.
            .AddHandler<BemAqui.Finance.Contracts.ReceivableSettled, BemAqui.Sales.Application.SalesOrderConsumers>()
            .AddHandler<BemAqui.Finance.Contracts.BillingSlipCancelled, BemAqui.Sales.Application.SalesOrderConsumers>()
            // BNK-01b: o boleto emitido ia ao outbox sem registro (a mensagem ficava com erro); só aviso, para a régua (FIN-09) e o portal.
            .AddEvent<BemAqui.Finance.Contracts.BillingSlipIssued>()
            // REC-01b CA 7: o título da mensalidade aciona a emissão do boleto fora da transação; o boleto emitido marca a cobrança.
            .AddHandler<BemAqui.Finance.Contracts.SubscriptionInvoiceIssued, BemAqui.Finance.Application.SubscriptionBillingConsumer>()
            .AddHandler<BemAqui.Finance.Contracts.BillingSlipIssued, BemAqui.Finance.Application.SubscriptionBillingConsumer>()
            .AddEvent<BemAqui.Sales.Contracts.OrderCreated>()
            .AddEvent<BemAqui.Sales.Contracts.OrderConfirmed>()
            .AddEvent<BemAqui.Sales.Contracts.OrderPaid>()
            .AddEvent<BemAqui.Sales.Contracts.OrderCancelled>()
            .AddEvent<BemAqui.Sales.Contracts.OrderPicked>()
            .AddEvent<BemAqui.Sales.Contracts.OrderShipped>()
            .AddEvent<BemAqui.Sales.Contracts.OrderDelivered>()
            // RH-02c (ADR 0036 §4): o fechamento cria os títulos na própria transação; os eventos da folha são só aviso e projeção, e a folha
            // fica paga (ou volta a fechada no estorno) pela fonte, no consumidor da OP.
            .AddEvent<BemAqui.HR.Contracts.PayrollClosed>()
            .AddEvent<BemAqui.HR.Contracts.PayrollReopened>()
            // RH-01c: fechamento e reabertura do período de ponto, só aviso (a folha lê o espelho fechado pela tabela do próprio HR).
            .AddEvent<BemAqui.HR.Contracts.TimesheetPeriodClosed>()
            .AddEvent<BemAqui.HR.Contracts.TimesheetPeriodReopened>()
            // FLH-06: virada e volta da folha calculada, só aviso dentro do HR (sem valor).
            .AddEvent<BemAqui.HR.Contracts.PayrollModeChanged>()
            // Sem consumidor no ERP: registrados para não ir à dead-letter (licença, férias e tabela de encargos, só aviso).
            .AddEvent<BemAqui.HR.Contracts.EmployeeLeaveStarted>()
            .AddEvent<BemAqui.HR.Contracts.EmployeeLeaveEnded>()
            .AddEvent<BemAqui.HR.Contracts.EmployeeVacationScheduled>()
            .AddEvent<BemAqui.HR.Contracts.EmployeeVacationCancelled>()
            .AddEvent<BemAqui.HR.Contracts.PayrollTaxTableActivated>()
            .AddHandler<BemAqui.Finance.Contracts.PaymentOrderPaid, BemAqui.HR.Application.PayrollPaymentConsumers>()
            .AddHandler<BemAqui.Finance.Contracts.PaymentOrderReversed, BemAqui.HR.Application.PayrollPaymentConsumers>()
            // CMP-03a (ADR 0024 §1): eventos do pedido de compra só para aviso e projeção; os títulos previstos nascem na transação da aprovação.
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderSubmitted>()
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderLevelReleased>()
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderApproved>()
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderRejected>()
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderChanged>()
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderCancelled>()
            // CMP-04 (ADR 0024 §1): o recebimento, o estorno, o encerramento e a correção de preço são só aviso e projeção (nenhum consumidor cria título).
            .AddEvent<BemAqui.Purchasing.Contracts.GoodsReceived>()
            .AddEvent<BemAqui.Purchasing.Contracts.GoodsReceiptReversed>()
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderClosed>()
            .AddEvent<BemAqui.Purchasing.Contracts.PurchaseOrderPriceCorrected>()
            // DSH-01a CA 12 (ADR 0028 §3): os eventos que mudam os números sobem o contador de geração do painel do tenant.
            .AddHandler<BemAqui.Finance.Contracts.ReceivableSettled, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Finance.Contracts.PaymentOrderSubmitted, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Finance.Contracts.PaymentOrderApproved, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Finance.Contracts.PaymentOrderPaid, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ContractSigned, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.ContractAmended, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Commercial.Contracts.QuoteApproved, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Finance.Contracts.RevenueTargetsChanged, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            // DSH-01b CA 5: a previsão do projeto e os eventos de custo do projeto também sobem a geração.
            .AddHandler<BemAqui.Production.Contracts.ProjectForecastChanged, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Inventory.Contracts.StockIssued, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Inventory.Contracts.StockReturned, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Production.Contracts.LaborEntryClosed, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            .AddHandler<BemAqui.Production.Contracts.LaborEntryCorrected, BemAqui.Dashboard.Application.DashboardGenerationConsumer>()
            // PAT-02: o bem baixado sai da capacidade pelo IAssets; o evento é só aviso (sem consumidor obrigatório).
            .AddEvent<BemAqui.Assets.Contracts.AssetDisposed>()
            // PAT-03a: abertura e conclusão da OS de manutenção são só aviso (sem consumidor).
            .AddEvent<BemAqui.Assets.Contracts.MaintenanceOrderOpened>()
            .AddEvent<BemAqui.Assets.Contracts.MaintenanceOrderCompleted>()
            // PAT-03b (ADR 0038 §4): a parada da manutenção vira parada do centro no Production, reconciliada pela fonte; a capacidade desconta.
            .AddHandler<BemAqui.Assets.Contracts.MaintenanceScheduled, BemAqui.Production.Application.MaintenanceDowntimeConsumers>()
            .AddHandler<BemAqui.Assets.Contracts.MaintenanceUnscheduled, BemAqui.Production.Application.MaintenanceDowntimeConsumers>()
            .AddHandler<BemAqui.Assets.Contracts.MaintenanceCompleted, BemAqui.Production.Application.MaintenanceDowntimeConsumers>();
    }
}
