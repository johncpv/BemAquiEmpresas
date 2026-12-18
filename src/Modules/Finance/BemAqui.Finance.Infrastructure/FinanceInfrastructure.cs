using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Finance.Infrastructure;

public static class FinanceInfrastructure
{
    /// <summary>Contas, caixas e condições de pagamento (CAD-05b): serviços, contrato <see cref="IPaymentTerms"/>, seed e histórico.</summary>
    public static IServiceCollection AddFinanceInfrastructure(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
    {
        services.TryAddSingleton(TimeProvider.System);
        // LGPD-01a: títulos, boletos, extrato e o retrato do favorecido do titular.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider, FinancePersonalDataProvider>());
        services.TryAddScoped<BankAccountService>();
        services.TryAddScoped<PaymentTermService>();
        services.TryAddScoped<IPaymentTerms, PaymentTermsContract>();
        // PAG-01: formas de pagamento e taxas da adquirente; sem seed automático (as sugeridas só por ação do usuário ou, na PERF-04, do perfil Comércio).
        services.TryAddScoped<PaymentMethodService>();
        services.TryAddScoped<IPaymentMethods, PaymentMethodsContract>();
        services.TryAddScoped<IPaidExternallyMethod, PaidExternallyMethodContract>(); // MKT-00i1: forma de sistema "Pago fora"
        services.TryAddScoped<RetailFinanceSeed>(); // PERF-04: pacote do Comércio
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IProfileSeedPackage, FinanceRetailSeedPackage>());
        services.TryAddScoped<IPaymentTermImport, PaymentTermImport>();
        services.TryAddScoped<IBankAccountImport, BankAccountImport>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, PaymentTermSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<BemAqui.BuildingBlocks.Sandbox.ISandboxSeedPackage, FinanceSandboxSeedPackage>()); // INT-12a CA 8
        // Plano de contas e centros de custo (CAD-05a).
        services.TryAddScoped<AccountService>();
        services.TryAddScoped<IChartOfAccounts>(sp => sp.GetRequiredService<AccountService>());
        services.TryAddScoped<CostCenterService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, ChartOfAccountsSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, CostCentersSeeder>());
        // Contas a receber (FIN-01): títulos, baixas, transações, parâmetros e uso dos cadastros.
        services.TryAddScoped<ReceivableService>();
        services.TryAddScoped<ReceivableReports>();
        services.TryAddScoped<FinanceParametersService>();
        services.TryAddScoped<IFinanceParameters>(sp => sp.GetRequiredService<FinanceParametersService>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, FinanceParametersSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantProvisioningDefaults, FinanceProvisioningDefaults>()); // FIN-10a: só tenant novo
        services.TryAddScoped<FinanceUsage>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IBankAccountUsageProvider, FinanceUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAccountUsageProvider, FinanceUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ICostCenterUsageProvider, FinanceUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPartyUsageProvider, FinanceUsage>());
        // Contas a pagar e recorrentes (FIN-02).
        services.TryAddScoped<PayableService>();
        services.TryAddScoped<IPayables, PayablesContract>();
        // Custo do projeto pelos títulos (DSH-02): somas em lote e o drill-down, com a regra única da PayableCostRules.
        services.TryAddScoped<IProjectPayableCosts, ProjectPayableCostsContract>();
        services.TryAddScoped<IReceivables, ReceivablesContract>();
        // Recebível de venda (VND-01 CA 11 e 13): a escrita por origem de venda, usada pelo consumidor do canal sem caixa e, na CX-03, pelo fechamento do caixa.
        services.TryAddScoped<SaleReceivableWriter>();
        services.TryAddScoped<ISaleReceivables>(sp => sp.GetRequiredService<SaleReceivableWriter>());
        // MKT-00l: o título contra o canal, um por pedido de venda (só o módulo de canais chama).
        services.TryAddScoped<IChannelReceivables, ChannelReceivableWriter>();
        services.TryAddScoped<IChannelPayoutReads, ChannelPayoutReads>(); // MKT-00m1: leituras da conferência do repasse
        services.TryAddScoped<ChannelExpenseService>(); // MKT-00m2: despesa sem OP do canal e confirmação do repasse
        services.TryAddScoped<IChannelExpenses>(sp => sp.GetRequiredService<ChannelExpenseService>());
        services.TryAddScoped<IChannelSettlements, ChannelSettlements>();
        // CX-03: o fechamento de caixa no Financeiro (seção "No financeiro" da sessão e a trava da reabertura).
        services.TryAddScoped<CashSessionFinanceService>();
        services.TryAddScoped<ICashSessionFinance>(sp => sp.GetRequiredService<CashSessionFinanceService>());
        // CA 12: a receita das vendas no DRE (ISalesRevenue), pelo roteador da receita.
        services.TryAddScoped<SalesRevenueSource>();
        services.TryAddScoped<IFinancialOpening, FinancialOpeningContract>();
        services.TryAddScoped<PaymentStatsService>();
        services.TryAddScoped<ApprovalRuleService>();
        services.TryAddScoped<ApprovalResolver>();
        services.TryAddScoped<ApprovalSimulator>();
        // Motor de alçadas para os outros módulos (CMP-03a, ADR 0024 §4): o pedido de compra resolve a regra e confere a permissão do tipo.
        services.TryAddScoped<IApprovalRouting, ApprovalRoutingContract>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, ApprovalRuleSeeder>());
        services.AddAuditableEntity<ApprovalRule>("finance");
        services.AddAuditableEntity<PaymentOrderLevel>("finance");
        services.TryAddScoped<ICustomerPaymentStats>(sp => sp.GetRequiredService<PaymentStatsService>());
        services.TryAddScoped<FinanceDeadLetters>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Messaging.IDeadLetterObserver, FinanceDeadLetters>());
        services.TryAddScoped<RecurringExpenseService>();
        // Implantação financeira (FIN-00).
        services.TryAddScoped<OpeningService>();
        // Fluxo de caixa base (FIN-05).
        services.TryAddScoped<CashFlowService>();
        // Resumo do caixa projetado, base e ajustado, para o painel do dono (FIN-07 CA 14).
        services.TryAddScoped<ICashForecast>(sp => sp.GetRequiredService<CashFlowService>());
        // Inadimplência e aviso dos vencidos (FIN-06a).
        services.TryAddScoped<AgingService>();
        // DRE gerencial (FIN-08): regra da receita pelo título (a FIS-03a acrescenta a pela nota e a data de corte; a PRD-06b, o
        // romaneio), parâmetros "A confirmar com a contadora" e o resumo da receita para o painel do dono.
        services.TryAddScoped<DreParametersService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IRevenueRecognition, TitleRevenueRecognition>());
        // FIS-03a CA 13: a receita pela nota e a data de corte do Fiscal (sem corte, tudo segue provisório pelo título).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IRevenueRecognition, InvoiceRevenueRecognition>());
        services.TryAddScoped<IRevenueCutover, FiscalRevenueCutover>();
        services.TryAddScoped<IProjectShipments, NoProjectShipments>();
        services.TryAddScoped<RevenueRecognitionRouter>();
        services.TryAddScoped<CostCenterFilterReader>();
        services.TryAddScoped<DreService>();
        services.TryAddScoped<IRevenueSummary, RevenueSummaryContract>();
        // Ordens de pagamento (FIN-03a): comprovante só em OP paga, lido com finance.view e gravado com finance.pay.
        services.TryAddScoped<PaymentOrderService>();
        services.TryAddScoped<PaymentOrderDocumentService>();
        services.TryAddScoped<BemAqui.Finance.Application.Exports.FinanceExportService>();
        // EXP-05: ficha do título a receber e a pagar em PDF.
        services.TryAddScoped<BemAqui.Finance.Application.Documents.TitleDocumentService>();
        services.TryAddScoped<BemAqui.Finance.Application.Exports.RegistryExportService>();
        // Minha pauta (DSH-04): OP aguardando, OP para pagar, recebíveis vencidos e títulos a pagar vencendo sem OP.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, FinanceAgendaSource>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Integration.Overview.IIntegrationStatusSource, BemAqui.Finance.Application.Inter.InterIntegrationStatusSource>()); // ITG-02
        // Extrato, transferências e lançamentos sem OP (FIN-04).
        services.TryAddScoped<BankStatementService>();
        services.TryAddScoped<BankMovementService>();
        services.AddAuditableEntity<BankTransfer>("finance");
        services.AddAuditableEntity<BankEntry>("finance");
        services.AddAuditableEntity<PaymentOrder>("finance");
        services.AddAuditableEntity<PaymentOrderItem>("finance");
        services.AddAuditableEntity<PaymentOrderApproval>("finance");
        services.AddAuditableEntity<PayableSettlement>("finance");
        services.AddAttachmentOwner(PaymentOrderService.AttachmentOwner, new AttachmentOwnerRules("finance", ["application/pdf", "image/png", "image/jpeg"], 10 * 1024 * 1024,
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<IFinanceDb>().PaymentOrders.AnyAsync(o => o.Id == id, ct),
            ReadAction: "view", WriteAction: "pay",
            CanAttach: async (sp, id, ct) => await sp.GetRequiredService<IFinanceDb>().PaymentOrders.AnyAsync(o => o.Id == id && o.Status == PaymentOrderStatus.Paid, ct)
                ? null
                : Error.Conflict("attachment.owner_state", "Anexe o comprovante depois do pagamento.")));
        // Banco Inter (BNK-01a, ADR 0032): integração por conta, cliente com mTLS (handler por conta e token em cache, singletons do
        // processo), aviso de vencimento do certificado e o histórico (sem segredo) na auditoria.
        services.AddOptions<BemAqui.Finance.Application.Inter.InterOptions>().BindConfiguration(BemAqui.Finance.Application.Inter.InterOptions.Section);
        services.TryAddSingleton<Inter.IInterHandlerFactory, Inter.SocketsInterHandlerFactory>();
        services.TryAddSingleton<Inter.InterHandlerCache>();
        services.TryAddSingleton<Inter.InterTokenCache>();
        services.TryAddSingleton<BemAqui.Finance.Application.Inter.IInterApiClient, Inter.InterApiClient>();
        services.TryAddScoped<BankIntegrationService>();
        services.TryAddScoped<BemAqui.Finance.Application.Inter.InterOutsideStepService>(); // ITG-03: anotação dos passos de fora do checklist do Inter
        services.TryAddScoped<InterCertificateExpiryNotifier>();
        services.AddAuditableEntity<BankIntegration>("settings");
        services.AddAuditableEntity<IntegrationOutsideStep>("settings"); // ITG-03: histórico das anotações do checklist do Inter
        // Extrato do banco (BNK-03a): API do Inter e OFX (dono de anexo só com o OFX, ADR 0009 adendo), lote, linha, contingência e o job diário.
        services.AddOptions<BemAqui.Finance.Application.Statements.BankStatementOptions>().BindConfiguration(BemAqui.Finance.Application.Statements.BankStatementOptions.Section);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.Finance.Application.Statements.IBankStatementProvider, Inter.InterStatementProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.Finance.Application.Statements.IBankStatementProvider, Simulated.SimulatedBankStatementProvider>()); // INT-12b CA 11
        services.TryAddScoped<BemAqui.Finance.Application.Statements.BankStatementImportService>();
        services.AddAuditableEntity<BankStatementBatch>("finance");
        services.AddAuditableEntity<BankStatementLine>("finance");
        services.AddAuditableEntity<BankOfxContingency>("finance");
        // Conciliação bancária (BNK-03b): sugestão, conciliar, lançar sem OP e baixar a partir da linha, desfazer, fechar o período; o
        // fechamento é conferido pelo lançamento, pela baixa, pelo pagamento da OP e pelo ignorar linha.
        services.TryAddScoped<BemAqui.Finance.Application.Reconciliation.ReconciliationPeriodGuard>();
        services.TryAddScoped<BemAqui.Finance.Application.Reconciliation.ReconciliationService>();
        services.AddAuditableEntity<BankReconciliation>("finance");
        services.AddAuditableEntity<BankStatementRule>("finance");
        services.AddAuditableEntity<BankReconciliationClosing>("finance");
        services.AddAttachmentOwner(BemAqui.Finance.Application.Statements.BankStatementImportService.AttachmentOwner, new AttachmentOwnerRules("finance", [AttachmentPolicy.Ofx.ContentType, "text/csv"], 5 * 1024 * 1024,
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<IFinanceDb>().BankStatementBatches.AnyAsync(b => b.Id == id, ct),
            ReadAction: "view", WriteAction: "edit",
            // O arquivo entra só pela importação (que lê, confere e grava junto com o lote); a rota genérica de anexos recusa.
            CanAttach: (_, _, _) => Task.FromResult<Error?>(Error.Conflict("attachment.owner_state", "O arquivo do extrato entra só por \"Importar extrato\".")),
            ExtraTypes: [AttachmentPolicy.Ofx]));

        // Boleto com Pix (BNK-01b): Configurações → Cobrança, emissão, jobs, reações às mudanças do título e o PDF do banco (dono
        // BillingSlip: leitura com finance.view, escrita só do sistema, PDF até 2 MB).
        services.TryAddScoped<BillingSettingsService>();
        services.TryAddScoped<IBillingSlipJobs, HangfireBillingSlipJobs>();
        services.TryAddScoped<BillingSlipMailer>();
        services.TryAddScoped<BillingSlipReactions>();
        services.TryAddScoped<BillingSlipService>();
        services.TryAddScoped<BillingSlipProcessor>();
        // INT-12b CA 2: na empresa de teste, o banco simulado (sem rede); em empresa real, o Inter.
        services.TryAddScoped<Inter.InterBillingProvider>();
        services.TryAddScoped<Simulated.SimulatedBankBillingProvider>();
        services.TryAddScoped<IBankBillingProvider, Simulated.BankBillingProviderRouter>();
        services.TryAddScoped<ISandboxBank, SandboxBank>();
        services.AddAuditableEntity<BillingSlip>("finance");
        // Aviso de pagamento do Inter (BNK-02): provedor inter da FND-16 (modo do token e id da entrega pela configuração, CA 2 e 6), reconsulta e
        // baixa pelo mesmo serviço, cadastro do aviso no banco e a conferência diária.
        services.AddWebhookProvider(BemAqui.Finance.Application.InterWebhook.Provider(
            BemAqui.Finance.Application.InterWebhook.ParseMode(configuration?["Inter:WebhookMode"]), configuration?["Inter:WebhookDeliveryIdHeader"]));
        services.TryAddScoped<BankPaymentService>();
        services.TryAddScoped<OrderChargeService>(); // VND-02a: cobrança do pedido de venda (título SalesOrder + boleto)
        services.TryAddScoped<IOrderCharges>(sp => sp.GetRequiredService<OrderChargeService>());
        services.TryAddScoped<InterWebhookService>();
        services.TryAddScoped<InterBillingReconciler>();
        services.AddAttachmentOwner(BillingSlipService.AttachmentOwner, new AttachmentOwnerRules("finance", ["application/pdf"], BillingSlipService.MaxPdfBytes,
            OwnerExists: async (sp, id, ct) => await sp.GetRequiredService<IFinanceDb>().BillingSlips.AnyAsync(s => s.Id == id, ct),
            ReadAction: "view", WriteAction: "edit",
            CanAttach: (_, _, _) => Task.FromResult<Error?>(Error.Conflict("attachment.owner_state", "O PDF do boleto é gerado pelo banco: não se envia arquivo aqui."))));
        // Régua de cobrança por e-mail (FIN-09): seção em Configurações → Cobrança, agenda, rodada por tenant, guarda do envio
        // (collection-reminder reconsultado no SendEmailJob), lembretes e pausas do título e do cliente, auditados.
        services.TryAddScoped<CollectionEligibility>();
        services.TryAddScoped<CollectionPlanner>();
        services.TryAddScoped<CollectionReminderMailer>();
        services.TryAddScoped<CollectionReminderRunner>();
        services.TryAddScoped<CollectionRuleService>();
        services.TryAddScoped<CollectionService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Email.IEmailSendGuard, CollectionReminderGuard>());
        services.AddAuditableEntity<CollectionRule>("settings");
        services.AddAuditableEntity<CollectionPause>("finance");
        // Cobrança mensal das assinaturas (REC-01b): geração diária, boleto e e-mail pela BNK-01b, reenvio com recuo, parâmetros e a conta de receita.
        services.TryAddScoped<SubscriptionSettingsService>();
        services.TryAddScoped<SubscriptionInvoiceService>();
        // REC-01d: a vigência do reajuste nunca cai em competência já cobrada ou que o job já alcança.
        services.TryAddScoped<ISubscriptionBillingCalendar, SubscriptionBillingCalendar>();
        services.TryAddScoped<SubscriptionBillingService>();
        // REC-01e: títulos da assinatura para o ciclo de vida (cancelamento, multa, diferença) e o atraso que sugere a suspensão.
        services.TryAddScoped<SubscriptionChargesService>();
        services.TryAddScoped<ISubscriptionCharges>(sp => sp.GetRequiredService<SubscriptionChargesService>());
        services.TryAddScoped<IOverdueReader>(sp => sp.GetRequiredService<SubscriptionChargesService>());
        services.TryAddScoped<ISubscriptionTitles>(sp => sp.GetRequiredService<SubscriptionChargesService>());
        services.TryAddScoped<ISubscriptionMigrationLedger, SubscriptionMigrationLedger>();
        services.TryAddScoped<ISubscriptionBillingJobs, HangfireSubscriptionBillingJobs>();
        services.AddAuditableEntity<SubscriptionInvoice>("finance");
        // Painel do proprietário (DSH-01a, ADR 0028 §1): resumos com a mesma fonte dos relatórios e as metas de faturamento.
        services.TryAddScoped<FinanceSummariesContract>();
        services.TryAddScoped<IBankBalances>(sp => sp.GetRequiredService<FinanceSummariesContract>());
        services.TryAddScoped<ICashAccounts, CashAccountsContract>(); // PDV-01: a conta Caixa de cada caixa da loja
        services.TryAddScoped<IReceivablesAging>(sp => sp.GetRequiredService<FinanceSummariesContract>());
        services.TryAddScoped<RevenueTargetService>();
        services.TryAddScoped<IRevenueTargets>(sp => sp.GetRequiredService<RevenueTargetService>());
        services.AddAuditableEntity<RevenueTarget>("settings");
        services.TryAddScoped<PartnerAccountPendingStore>();
        services.TryAddScoped<PartnerAccountMapService>(); // INT-13
        services.TryAddScoped<IPartnerAccountMap>(sp => sp.GetRequiredService<PartnerAccountMapService>());
        services.AddAuditableEntity<PartnerAccountRule>("finance");
        services.AddAuditableEntity<PartnerAccountKey>("finance");
        services.AddAuditableEntity<PartnerAccountSettings>("finance");
        // INT-14a: lote de liquidação do aplicativo. O diretório de contratos é o do Commercial (AddScoped, que prevalece); este None só vale numa composição sem o Commercial.
        services.TryAddScoped(_ => BemAqui.Commercial.Contracts.IPartnerContractDirectory.None);
        services.TryAddScoped<BemAqui.Finance.Application.PartnerSettlement.SettlementBatchService>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerSettlement.SettlementBatchQueries>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerSettlement.SettlementBatchCheckService>();
        services.AddAuditableEntity<SettlementBatch>("finance");
        services.AddAuditableEntity<SettlementBatchLine>("finance");
        // INT-08a: título a receber pela API do aplicativo (boleto com Pix e régua do ERP) e a reemissão do boleto quando o título muda.
        services.TryAddScoped<BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableService>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableSlipConsumer>();
        // INT-10: avisos receivable.* (outbox na transação da mudança), a rotina diária do vencido e o tradutor para o catálogo de avisos.
        services.TryAddScoped<BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableNotices>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableOverdueNotices>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerReceivables.PartnerReceivableWebhooks>();
        services.AddAuditableEntity<PartnerReceivable>("finance");
        services.AddAuditableEntity<PartnerReceivablePart>("finance");
        // INT-18: teto de baixas automáticas por aplicativo (contador do dia, fila de aprovação, seção da página do aplicativo, pauta e avisos).
        services.TryAddScoped<BemAqui.Finance.Application.PartnerLimits.PartnerLimitGate>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerLimits.PartnerLimitService>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerLimits.PartnerPendingOperationService>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerLimits.PartnerLimitConnectionConsumer>();
        services.TryAddScoped<BemAqui.Finance.Application.PartnerLimits.PartnerOperationWebhooks>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, BemAqui.Finance.Application.PartnerLimits.PartnerLimitAgendaSource>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, BemAqui.Finance.Application.PartnerLimits.PartnerLimitNearAgendaSource>());
        services.AddAuditableEntity<PartnerPendingOperation>("finance");
        // INT-09a: fechamento de competência do aplicativo (entrada), conferido com os lotes de liquidação da INT-14a.
        services.Replace(ServiceDescriptor.Scoped<IPartnerSettlementTotals, BemAqui.Finance.Application.PartnerSettlement.SettlementLedgerTotals>());
        services.TryAddScoped<PartnerClosingService>();
        // INT-15: saúde da integração por aplicativo e o lote que falta na Minha pauta (finance.view).
        services.TryAddScoped<BemAqui.Finance.Application.PartnerHealth.PartnerHealthService>();
        // INT-17: evidência do checklist de homologação (títulos, lotes e fechamentos), lida pela plataforma no banco da empresa de teste.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Integration.IPartnerEvidenceSource,
            BemAqui.Finance.Application.PartnerHealth.PartnerFinanceEvidence>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, BemAqui.Finance.Application.PartnerHealth.PartnerBatchAgendaSource>());
        // LIB-01 (ADR 0064): pré-condições e evidência da cobrança real, lidas pela tela do tenant e pela plataforma antes de aprovar.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Integration.IProductionReleaseEvidenceSource, BemAqui.Finance.Application.Inter.BankProductionEvidence>());
        services.TryAddScoped<IPartnerClosings>(sp => sp.GetRequiredService<PartnerClosingService>());
        services.AddAuditableEntity<PartnerPeriodClosing>("finance");
        services.AddAuditableEntity<PartnerClosingRefusal>("finance");
        // INT-09b: aceite, recusa, aceite automático, trava da competência e saldo de abertura dos adiantamentos.
        services.TryAddScoped<PartnerClosingDecisionService>();
        services.TryAddScoped<IPartnerPeriodLocks>(sp => sp.GetRequiredService<PartnerClosingDecisionService>());
        services.AddAuditableEntity<PartnerClosingEntry>("finance");
        services.AddAuditableEntity<ChannelExpense>("finance"); // MKT-00m2
        services.AddAuditableEntity<ChannelSettlement>("finance");
        services.AddAuditableEntity<PartnerAdvanceOpening>("finance");
        services.AddAuditableEntity<OpeningSetup>("finance");
        services.AddAuditableEntity<OpeningBatch>("finance");
        services.AddAuditableEntity<Payable>("finance");
        services.AddAuditableEntity<RecurringExpense>("finance");
        services.AddAuditableEntity<Receivable>("finance");
        services.AddAuditableEntity<ReceivableSettlement>("finance");
        services.AddAuditableEntity<FinancialTransaction>("finance");
        services.AddAuditableEntity<FinanceParameter>("settings");
        services.AddAuditableEntity<BankAccount>("finance");
        services.AddAuditableEntity<PaymentTerm>("finance");
        services.AddAuditableEntity<PaymentMethod>("finance");
        services.AddAuditableEntity<AcquirerFee>("finance");
        services.AddAuditableEntity<Account>("finance");
        services.AddAuditableEntity<CostCenter>("finance");
        return services;
    }
}
