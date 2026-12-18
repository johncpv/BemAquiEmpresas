using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BemAqui.Finance.Application;

/// <summary>Dados do módulo Finance (ADR 0006): os handlers do módulo só enxergam estas tabelas.</summary>
public interface IFinanceDb
{
    DbSet<BankAccount> BankAccounts { get; }

    DbSet<PaymentTerm> PaymentTerms { get; }

    DbSet<PaymentMethod> PaymentMethods { get; }

    DbSet<AcquirerFee> AcquirerFees { get; }

    DbSet<Account> Accounts { get; }

    DbSet<CostCenter> CostCenters { get; }

    DbSet<Receivable> Receivables { get; }

    DbSet<ProjectTriggerEvent> ProjectTriggerEvents { get; }

    DbSet<ReceivableSettlement> ReceivableSettlements { get; }

    DbSet<FinancialTransaction> FinancialTransactions { get; }

    DbSet<FinanceParameter> FinanceParameters { get; }

    DbSet<Payable> Payables { get; }

    DbSet<RecurringExpense> RecurringExpenses { get; }

    DbSet<OpeningSetup> OpeningSetups { get; }

    DbSet<OpeningBatch> OpeningBatches { get; }

    DbSet<PaymentOrder> PaymentOrders { get; }

    DbSet<PaymentOrderItem> PaymentOrderItems { get; }

    DbSet<PaymentOrderApproval> PaymentOrderApprovals { get; }

    DbSet<PayableSettlement> PayableSettlements { get; }

    DbSet<ApprovalRule> ApprovalRules { get; }

    DbSet<PaymentOrderLevel> PaymentOrderLevels { get; }

    DbSet<BankTransfer> BankTransfers { get; }

    DbSet<BankEntry> BankEntries { get; }

    DbSet<DreViewMark> DreViewMarks { get; }

    DbSet<RevenueTarget> RevenueTargets { get; }

    /// <summary>Fechamentos de competência dos aplicativos parceiros (INT-09a).</summary>
    DbSet<PartnerPeriodClosing> PartnerPeriodClosings { get; }

    DbSet<PartnerPeriodClosingContract> PartnerPeriodClosingContracts { get; }

    DbSet<PartnerPeriodClosingLine> PartnerPeriodClosingLines { get; }

    DbSet<PartnerClosingRefusal> PartnerClosingRefusals { get; }

    /// <summary>Lançamentos dos fechamentos aceitos (INT-09b): fonte do DRE e do resultado do contrato.</summary>
    DbSet<PartnerClosingEntry> PartnerClosingEntries { get; }

    /// <summary>Despesas do canal sem ordem de pagamento (MKT-00m2): só resultado, sem mexer no saldo.</summary>
    DbSet<ChannelExpense> ChannelExpenses { get; }

    /// <summary>Confirmações de repasse do canal (MKT-00m2) e os títulos de cada uma.</summary>
    DbSet<ChannelSettlement> ChannelSettlements { get; }

    DbSet<ChannelSettlementItem> ChannelSettlementItems { get; }

    /// <summary>Saldos de adiantamentos anteriores à integração (INT-09b).</summary>
    DbSet<PartnerAdvanceOpening> PartnerAdvanceOpenings { get; }

    DbSet<PartnerAccountRule> PartnerAccountRules { get; }

    DbSet<PartnerAccountKey> PartnerAccountKeys { get; }

    DbSet<PartnerAccountSettings> PartnerAccountSettings { get; }

    DbSet<PartnerAccountPending> PartnerAccountPending { get; }

    DbSet<SettlementBatch> SettlementBatches { get; }

    DbSet<SettlementBatchLine> SettlementBatchLines { get; }

    DbSet<PartnerReceivable> PartnerReceivables { get; }

    DbSet<PartnerReceivablePart> PartnerReceivableParts { get; }

    DbSet<PartnerReceivableOverdueNotice> PartnerReceivableOverdueNotices { get; }

    /// <summary>INT-18: consumo do teto de baixas automáticas por aplicativo e dia de São Paulo.</summary>
    DbSet<PartnerLimitUsage> PartnerLimitUsage { get; }

    /// <summary>INT-18: operações do aplicativo aguardando aprovação.</summary>
    DbSet<PartnerPendingOperation> PartnerPendingOperations { get; }

    /// <summary>INT-18: alterações do teto por pessoa (segregação D13).</summary>
    DbSet<PartnerLimitChange> PartnerLimitChanges { get; }

    DbSet<BankIntegration> BankIntegrations { get; }

    /// <summary>Anotações dos passos de fora do checklist do Inter (ITG-03).</summary>
    DbSet<IntegrationOutsideStep> IntegrationOutsideSteps { get; }

    /// <summary>Banco simulado da empresa de teste (INT-12b CA 2): vazia em empresa real.</summary>
    DbSet<SimulatedBankSlip> SimulatedBankSlips { get; }

    DbSet<SimulatedStatementLine> SimulatedStatementLines { get; }

    DbSet<BankStatementBatch> BankStatementBatches { get; }

    DbSet<BankStatementLine> BankStatementLines { get; }

    DbSet<BankStatementBalance> BankStatementBalances { get; }

    DbSet<BankOfxContingency> BankOfxContingencies { get; }

    DbSet<BankReconciliation> BankReconciliations { get; }

    DbSet<BankReconciliationLink> BankReconciliationLinks { get; }

    DbSet<BankStatementRule> BankStatementRules { get; }

    DbSet<BankReconciliationClosing> BankReconciliationClosings { get; }

    DbSet<BillingSlip> BillingSlips { get; }

    DbSet<BillingReferenceSequence> BillingReferenceSequences { get; }

    DbSet<CollectionRule> CollectionRules { get; }

    DbSet<CollectionNotice> CollectionNotices { get; }

    DbSet<CollectionPause> CollectionPauses { get; }

    /// <summary>Cobranças das competências das assinaturas (REC-01b).</summary>
    DbSet<SubscriptionInvoice> SubscriptionInvoices { get; }

    /// <summary>REC-01g: linhas do título da assinatura por uso (uma por item).</summary>
    DbSet<SubscriptionInvoiceLine> SubscriptionInvoiceLines { get; }

    /// <summary>Para trocar a conta padrão em dois passos numa transação (o índice único parcial é checado a cada comando).</summary>
    DatabaseFacade Database { get; }

    /// <summary>Para descartar o que ficou rastreado depois de uma gravação recusada (conferência diária do Inter, BNK-02).</summary>
    ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Para conferir a versão (xmin) que o cliente abriu (ADR 0019 §2).</summary>
    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;
}

/// <summary>
/// Movimentação de uma conta (CA 5 e 8): a FIN-01 e a FIN-04 implementam e registram no DI. Com movimentação, o saldo inicial
/// fica travado e a conta não é excluída, só inativada.
/// </summary>
public interface IBankAccountUsageProvider
{
    Task<bool> HasMovementAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Referência que só impede a exclusão (INT-13: chave de conta de aplicativo ligada à conta); não é movimentação e não trava o saldo inicial.
    /// </summary>
    Task<bool> IsReferencedAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.FromResult(false);
}
