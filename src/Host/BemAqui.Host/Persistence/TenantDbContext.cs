using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using BemAqui.HR.Application;
using BemAqui.HR.Domain;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Domain;
using BemAqui.Migrations.Application;
using BemAqui.Migrations.Domain;
using BemAqui.Parties.Application;
using BemAqui.Parties.Domain;
using BemAqui.Production.Application;
using BemAqui.Production.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Host.Persistence;

/// <summary>
/// DbContext único do banco de tenant (ADR 0006): tabelas compartilhadas da base e, conforme as stories
/// avançam, as configurações de cada módulo. A conexão por tenant chega na FND-02.
/// </summary>
public sealed class TenantDbContext(DbContextOptions<TenantDbContext> options) : BemAquiDbContext(options), IIdentityDb, IPartiesDb, IMigrationDb, IFinanceDb, IInventoryDb, IProductionDb, IProductionPlanDb, IHrDb, BemAqui.Commercial.Application.ICommercialDb, BemAqui.Engineering.Application.IEngineeringDb, BemAqui.Purchasing.Application.IPurchasingDb, BemAqui.Fiscal.Application.IFiscalDb, BemAqui.Assets.Application.IAssetsDb, BemAqui.Catalog.Application.ICatalogDb, BemAqui.Sales.Application.ISalesDb, BemAqui.Pos.Application.IPosDb, BemAqui.Pricing.Application.IPricingDb, BemAqui.Configurator.Application.IConfiguratorDb, BemAqui.Marketplaces.Application.IMarketplacesDb
{
    public DbSet<User> Users => Set<User>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<ShopfloorDevice> ShopfloorDevices => Set<ShopfloorDevice>();

    public DbSet<UserPin> UserPins => Set<UserPin>();

    public DbSet<PosPin> PosPins => Set<PosPin>();

    public DbSet<DevicePinVerifier> DevicePinVerifiers => Set<DevicePinVerifier>();

    public DbSet<PermissionSnapshot> PermissionSnapshots => Set<PermissionSnapshot>();

    public DbSet<KioskScreen> KioskScreens => Set<KioskScreen>();

    public DbSet<ConnectedApp> ConnectedApps => Set<ConnectedApp>();

    public DbSet<AppConnectIntent> AppConnectIntents => Set<AppConnectIntent>();

    public DbSet<AppAuthorizationCode> AppAuthorizationCodes => Set<AppAuthorizationCode>();

    public DbSet<AppConnection> AppConnections => Set<AppConnection>();

    public DbSet<AppToken> AppTokens => Set<AppToken>();

    public DbSet<KioskSession> KioskSessions => Set<KioskSession>();

    public DbSet<UserInvite> UserInvites => Set<UserInvite>();

    public DbSet<PasswordReset> PasswordResets => Set<PasswordReset>();

    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();

    public DbSet<TwoFactorChallenge> TwoFactorChallenges => Set<TwoFactorChallenge>();

    public DbSet<TenantSetting> TenantSettings => Set<TenantSetting>();

    public DbSet<CompanyProfile> CompanyProfiles => Set<CompanyProfile>();

    public DbSet<CatalogModule> CatalogModules => Set<CatalogModule>();

    public DbSet<CatalogModuleAction> CatalogModuleActions => Set<CatalogModuleAction>();

    public DbSet<Group> Groups => Set<Group>();

    public DbSet<GroupModule> GroupModules => Set<GroupModule>();

    public DbSet<GroupGrant> GroupPermissions => Set<GroupGrant>();

    public DbSet<UserGroup> UserGroups => Set<UserGroup>();

    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();

    public DbSet<AiSettings> AiSettings => Set<AiSettings>();

    public DbSet<AiUsageLog> AiUsageLogs => Set<AiUsageLog>();

    public DbSet<SeedPatch> SeedPatches => Set<SeedPatch>();

    public DbSet<PrivacyRequest> PrivacyRequests => Set<PrivacyRequest>();

    public DbSet<RetentionRule> RetentionRules => Set<RetentionRule>();

    public DbSet<Party> Parties => Set<Party>();

    public DbSet<PartyRole> PartyRoles => Set<PartyRole>();

    public DbSet<PartyAddress> PartyAddresses => Set<PartyAddress>();

    public DbSet<PartyContact> PartyContacts => Set<PartyContact>();

    public DbSet<CnpjLookupCache> CnpjLookups => Set<CnpjLookupCache>();

    public DbSet<IdentityChallenge> IdentityChallenges => Set<IdentityChallenge>();

    public DbSet<PartyExternalRef> PartyExternalRefs => Set<PartyExternalRef>();

    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();

    public DbSet<PaymentTerm> PaymentTerms => Set<PaymentTerm>();

    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();

    public DbSet<AcquirerFee> AcquirerFees => Set<AcquirerFee>();

    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<CostCenter> CostCenters => Set<CostCenter>();

    public DbSet<Receivable> Receivables => Set<Receivable>();

    public DbSet<BemAqui.Finance.Domain.ProjectTriggerEvent> ProjectTriggerEvents => Set<BemAqui.Finance.Domain.ProjectTriggerEvent>();

    public DbSet<ReceivableSettlement> ReceivableSettlements => Set<ReceivableSettlement>();

    public DbSet<FinancialTransaction> FinancialTransactions => Set<FinancialTransaction>();

    public DbSet<FinanceParameter> FinanceParameters => Set<FinanceParameter>();

    public DbSet<Payable> Payables => Set<Payable>();

    public DbSet<RecurringExpense> RecurringExpenses => Set<RecurringExpense>();

    public DbSet<OpeningSetup> OpeningSetups => Set<OpeningSetup>();

    public DbSet<OpeningBatch> OpeningBatches => Set<OpeningBatch>();

    public DbSet<PaymentOrder> PaymentOrders => Set<PaymentOrder>();

    public DbSet<PaymentOrderItem> PaymentOrderItems => Set<PaymentOrderItem>();

    public DbSet<PaymentOrderApproval> PaymentOrderApprovals => Set<PaymentOrderApproval>();

    public DbSet<PayableSettlement> PayableSettlements => Set<PayableSettlement>();

    public DbSet<BemAqui.Finance.Domain.ApprovalRule> ApprovalRules => Set<BemAqui.Finance.Domain.ApprovalRule>();

    public DbSet<BemAqui.Finance.Domain.PaymentOrderLevel> PaymentOrderLevels => Set<BemAqui.Finance.Domain.PaymentOrderLevel>();

    public DbSet<BankTransfer> BankTransfers => Set<BankTransfer>();

    public DbSet<BankEntry> BankEntries => Set<BankEntry>();

    public DbSet<DreViewMark> DreViewMarks => Set<DreViewMark>();

    public DbSet<RevenueTarget> RevenueTargets => Set<RevenueTarget>();

    public DbSet<PartnerPeriodClosing> PartnerPeriodClosings => Set<PartnerPeriodClosing>();

    public DbSet<PartnerPeriodClosingContract> PartnerPeriodClosingContracts => Set<PartnerPeriodClosingContract>();

    public DbSet<PartnerPeriodClosingLine> PartnerPeriodClosingLines => Set<PartnerPeriodClosingLine>();

    public DbSet<PartnerClosingRefusal> PartnerClosingRefusals => Set<PartnerClosingRefusal>();

    public DbSet<PartnerClosingEntry> PartnerClosingEntries => Set<PartnerClosingEntry>();

    public DbSet<ChannelExpense> ChannelExpenses => Set<ChannelExpense>();

    public DbSet<ChannelSettlement> ChannelSettlements => Set<ChannelSettlement>();

    public DbSet<ChannelSettlementItem> ChannelSettlementItems => Set<ChannelSettlementItem>();

    public DbSet<PartnerAdvanceOpening> PartnerAdvanceOpenings => Set<PartnerAdvanceOpening>();

    public DbSet<PartnerAccountRule> PartnerAccountRules => Set<PartnerAccountRule>();

    public DbSet<PartnerAccountKey> PartnerAccountKeys => Set<PartnerAccountKey>();

    public DbSet<PartnerAccountSettings> PartnerAccountSettings => Set<PartnerAccountSettings>();

    public DbSet<PartnerAccountPending> PartnerAccountPending => Set<PartnerAccountPending>();

    public DbSet<SettlementBatch> SettlementBatches => Set<SettlementBatch>();

    public DbSet<SettlementBatchLine> SettlementBatchLines => Set<SettlementBatchLine>();

    public DbSet<PartnerReceivable> PartnerReceivables => Set<PartnerReceivable>();

    public DbSet<PartnerReceivablePart> PartnerReceivableParts => Set<PartnerReceivablePart>();

    public DbSet<PartnerReceivableOverdueNotice> PartnerReceivableOverdueNotices => Set<PartnerReceivableOverdueNotice>();

    public DbSet<PartnerLimitUsage> PartnerLimitUsage => Set<PartnerLimitUsage>();

    public DbSet<PartnerPendingOperation> PartnerPendingOperations => Set<PartnerPendingOperation>();

    public DbSet<PartnerLimitChange> PartnerLimitChanges => Set<PartnerLimitChange>();

    public DbSet<BankIntegration> BankIntegrations => Set<BankIntegration>();

    public DbSet<IntegrationOutsideStep> IntegrationOutsideSteps => Set<IntegrationOutsideStep>();

    public DbSet<SimulatedBankSlip> SimulatedBankSlips => Set<SimulatedBankSlip>();

    public DbSet<SimulatedStatementLine> SimulatedStatementLines => Set<SimulatedStatementLine>();

    public DbSet<BankStatementBatch> BankStatementBatches => Set<BankStatementBatch>();

    public DbSet<BankStatementLine> BankStatementLines => Set<BankStatementLine>();

    public DbSet<BankStatementBalance> BankStatementBalances => Set<BankStatementBalance>();

    public DbSet<BankOfxContingency> BankOfxContingencies => Set<BankOfxContingency>();

    public DbSet<BankReconciliation> BankReconciliations => Set<BankReconciliation>();

    public DbSet<BankReconciliationLink> BankReconciliationLinks => Set<BankReconciliationLink>();

    public DbSet<BankStatementRule> BankStatementRules => Set<BankStatementRule>();

    public DbSet<BankReconciliationClosing> BankReconciliationClosings => Set<BankReconciliationClosing>();

    public DbSet<BillingSlip> BillingSlips => Set<BillingSlip>();

    public DbSet<BillingReferenceSequence> BillingReferenceSequences => Set<BillingReferenceSequence>();

    public DbSet<CollectionRule> CollectionRules => Set<CollectionRule>();

    public DbSet<CollectionNotice> CollectionNotices => Set<CollectionNotice>();

    public DbSet<CollectionPause> CollectionPauses => Set<CollectionPause>();

    public DbSet<SubscriptionInvoice> SubscriptionInvoices => Set<SubscriptionInvoice>();

    public DbSet<SubscriptionInvoiceLine> SubscriptionInvoiceLines => Set<SubscriptionInvoiceLine>();

    public DbSet<BemAqui.Commercial.Domain.Quote> Quotes => Set<BemAqui.Commercial.Domain.Quote>();

    public DbSet<BemAqui.Commercial.Domain.QuoteItem> QuoteItems => Set<BemAqui.Commercial.Domain.QuoteItem>();

    public DbSet<BemAqui.Commercial.Domain.QuoteItemCost> QuoteItemCosts => Set<BemAqui.Commercial.Domain.QuoteItemCost>();

    public DbSet<BemAqui.Commercial.Domain.QuoteMilestone> QuoteMilestones => Set<BemAqui.Commercial.Domain.QuoteMilestone>();

    public DbSet<BemAqui.Commercial.Domain.QuoteDispatch> QuoteDispatches => Set<BemAqui.Commercial.Domain.QuoteDispatch>();

    public DbSet<BemAqui.Commercial.Domain.CommercialParameter> CommercialParameters => Set<BemAqui.Commercial.Domain.CommercialParameter>();

    public DbSet<BemAqui.Commercial.Domain.Contract> Contracts => Set<BemAqui.Commercial.Domain.Contract>();

    public DbSet<BemAqui.Commercial.Domain.ContractMilestone> ContractMilestones => Set<BemAqui.Commercial.Domain.ContractMilestone>();

    public DbSet<BemAqui.Commercial.Domain.Project> Projects => Set<BemAqui.Commercial.Domain.Project>();

    public DbSet<BemAqui.Commercial.Domain.ProjectItem> ProjectItems => Set<BemAqui.Commercial.Domain.ProjectItem>();

    public DbSet<BemAqui.Commercial.Domain.ProjectBudget> ProjectBudgets => Set<BemAqui.Commercial.Domain.ProjectBudget>();

    public DbSet<BemAqui.Commercial.Domain.ProjectBudgetRevision> ProjectBudgetRevisions => Set<BemAqui.Commercial.Domain.ProjectBudgetRevision>();

    public DbSet<BemAqui.Commercial.Domain.ProjectAcceptance> ProjectAcceptances => Set<BemAqui.Commercial.Domain.ProjectAcceptance>();

    public DbSet<BemAqui.Commercial.Domain.ProjectRefusal> ProjectRefusals => Set<BemAqui.Commercial.Domain.ProjectRefusal>();

    public DbSet<BemAqui.Commercial.Domain.ProjectCost> ProjectCosts => Set<BemAqui.Commercial.Domain.ProjectCost>();

    public DbSet<BemAqui.Commercial.Domain.ContractAmendment> ContractAmendments => Set<BemAqui.Commercial.Domain.ContractAmendment>();

    public DbSet<BemAqui.Commercial.Domain.ContractAmendmentMilestone> ContractAmendmentMilestones => Set<BemAqui.Commercial.Domain.ContractAmendmentMilestone>();

    public DbSet<BemAqui.Commercial.Domain.ContractAmendmentReduction> ContractAmendmentReductions => Set<BemAqui.Commercial.Domain.ContractAmendmentReduction>();

    public DbSet<Location> Locations => Set<Location>();

    public DbSet<MeasureUnit> Units => Set<MeasureUnit>();

    public DbSet<ItemCategory> ItemCategories => Set<ItemCategory>();

    public DbSet<WarrantyDefault> WarrantyDefaults => Set<WarrantyDefault>();

    public DbSet<Item> Items => Set<Item>();

    public DbSet<ItemUnitConversion> ItemUnitConversions => Set<ItemUnitConversion>();

    public DbSet<ItemSupplierCode> ItemSupplierCodes => Set<ItemSupplierCode>();

    public DbSet<StockPosition> StockPositions => Set<StockPosition>();

    public DbSet<StockBalance> StockBalances => Set<StockBalance>();

    public DbSet<StockMovement> StockMovements => Set<StockMovement>();

    public DbSet<Lot> Lots => Set<Lot>();

    public DbSet<ManualPosting> ManualPostings => Set<ManualPosting>();

    public DbSet<ManualPostingLine> ManualPostingLines => Set<ManualPostingLine>();

    public DbSet<InventoryParameters> InventoryParameters => Set<InventoryParameters>();

    public DbSet<Reservation> Reservations => Set<Reservation>();

    public DbSet<ReservationChange> ReservationChanges => Set<ReservationChange>();

    public DbSet<MaterialRequisition> MaterialRequisitions => Set<MaterialRequisition>();

    public DbSet<MaterialRequisitionLine> MaterialRequisitionLines => Set<MaterialRequisitionLine>();

    public DbSet<Serial> Serials => Set<Serial>();

    public DbSet<SerialComponent> SerialComponents => Set<SerialComponent>();

    public DbSet<SerialSequence> SerialSequences => Set<SerialSequence>();

    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();

    public DbSet<StockAdjustmentLine> StockAdjustmentLines => Set<StockAdjustmentLine>();

    public DbSet<InventoryCount> InventoryCounts => Set<InventoryCount>();

    public DbSet<InventoryCountLine> InventoryCountLines => Set<InventoryCountLine>();

    public DbSet<StockShortfall> StockShortfalls => Set<StockShortfall>();

    public DbSet<WorkCenter> WorkCenters => Set<WorkCenter>();

    public DbSet<Calendar> Calendars => Set<Calendar>();

    public DbSet<CalendarExceptionDay> CalendarExceptions => Set<CalendarExceptionDay>();

    public DbSet<BemAqui.Production.Domain.ProductionOrder> ProductionOrders => Set<BemAqui.Production.Domain.ProductionOrder>();

    public DbSet<BemAqui.Production.Domain.ProductionOrderStep> ProductionOrderSteps => Set<BemAqui.Production.Domain.ProductionOrderStep>();

    public DbSet<BemAqui.Production.Domain.ProductionOrderChecklistItem> ProductionOrderChecklist => Set<BemAqui.Production.Domain.ProductionOrderChecklistItem>();

    public DbSet<BemAqui.Production.Domain.ProductionOrderProjectItem> ProductionOrderProjectItems => Set<BemAqui.Production.Domain.ProductionOrderProjectItem>();

    public DbSet<BemAqui.Production.Domain.InstallationTemplateLine> InstallationTemplate => Set<BemAqui.Production.Domain.InstallationTemplateLine>();

    public DbSet<BemAqui.Production.Domain.LaborEntry> LaborEntries => Set<BemAqui.Production.Domain.LaborEntry>();

    public DbSet<BemAqui.Production.Domain.StepPause> StepPauses => Set<BemAqui.Production.Domain.StepPause>();

    public DbSet<BemAqui.Production.Domain.LaborCostRecord> LaborCostHistory => Set<BemAqui.Production.Domain.LaborCostRecord>();

    public DbSet<BemAqui.Production.Domain.ProductionParameter> ProductionParameters => Set<BemAqui.Production.Domain.ProductionParameter>();

    public DbSet<BemAqui.Production.Domain.NonConformity> NonConformities => Set<BemAqui.Production.Domain.NonConformity>();

    public DbSet<BemAqui.Production.Domain.QualityDecision> QualityDecisions => Set<BemAqui.Production.Domain.QualityDecision>();

    public DbSet<BemAqui.Production.Domain.Shipment> Shipments => Set<BemAqui.Production.Domain.Shipment>();

    public DbSet<BemAqui.Production.Domain.ShipmentLine> ShipmentLines => Set<BemAqui.Production.Domain.ShipmentLine>();

    public DbSet<BemAqui.Production.Domain.ShipmentLineSerial> ShipmentLineSerials => Set<BemAqui.Production.Domain.ShipmentLineSerial>();

    // Plano (PLN-01a, ADR 0029): a escrita só pelo IProductionPlanDb (ScheduleService); o IProductionDb só lê, sem rastreamento.
    public DbSet<ScheduleRun> ScheduleRuns => Set<ScheduleRun>();

    public DbSet<ScheduleAllocation> ScheduleAllocations => Set<ScheduleAllocation>();

    public DbSet<ScheduleStepForecast> ScheduleStepForecasts => Set<ScheduleStepForecast>();

    IQueryable<ScheduleRun> IProductionDb.ScheduleRunsView => Set<ScheduleRun>().AsNoTracking();

    IQueryable<ScheduleAllocation> IProductionDb.ScheduleAllocationsView => Set<ScheduleAllocation>().AsNoTracking();

    IQueryable<ScheduleStepForecast> IProductionDb.ScheduleStepForecastsView => Set<ScheduleStepForecast>().AsNoTracking();

    // Previsão de entrega por projeto (PLN-01b): escrita pelo ScheduleService; a cópia do Commercial é a project_forecasts.
    public DbSet<ScheduleProjectForecast> ScheduleProjectForecasts => Set<ScheduleProjectForecast>();

    IQueryable<ScheduleProjectForecast> IProductionDb.ScheduleProjectForecastsView => Set<ScheduleProjectForecast>().AsNoTracking();

    // Fila de prioridade dos projetos (PLN-02, ADR 0029 §3): do Production, auditada.
    public DbSet<BemAqui.Production.Domain.PlanningQueueEntry> PlanningQueue => Set<BemAqui.Production.Domain.PlanningQueueEntry>();

    public DbSet<BemAqui.Production.Domain.PlanningQueueState> PlanningQueueStates => Set<BemAqui.Production.Domain.PlanningQueueState>();

    public DbSet<BemAqui.Production.Domain.PlanningQueueChange> PlanningQueueChanges => Set<BemAqui.Production.Domain.PlanningQueueChange>();

    public DbSet<BemAqui.Commercial.Domain.ProjectForecast> ProjectForecasts => Set<BemAqui.Commercial.Domain.ProjectForecast>();

    public DbSet<BemAqui.Commercial.Domain.StageTemplate> StageTemplates => Set<BemAqui.Commercial.Domain.StageTemplate>();

    public DbSet<BemAqui.Commercial.Domain.StageTemplateStep> StageTemplateSteps => Set<BemAqui.Commercial.Domain.StageTemplateStep>();

    public DbSet<BemAqui.Commercial.Domain.StageTemplateItem> StageTemplateItems => Set<BemAqui.Commercial.Domain.StageTemplateItem>();

    public DbSet<BemAqui.Commercial.Domain.ProjectServiceStage> ProjectServiceStages => Set<BemAqui.Commercial.Domain.ProjectServiceStage>();

    public DbSet<BemAqui.Commercial.Domain.ProjectServiceStageCheck> ProjectServiceStageChecks => Set<BemAqui.Commercial.Domain.ProjectServiceStageCheck>();

    public DbSet<BemAqui.Commercial.Domain.ProjectTimeEntry> ProjectTimeEntries => Set<BemAqui.Commercial.Domain.ProjectTimeEntry>();
    public DbSet<BemAqui.Commercial.Domain.QuoteSubscription> QuoteSubscriptions => Set<BemAqui.Commercial.Domain.QuoteSubscription>();

    public DbSet<BemAqui.Commercial.Domain.ContractSubscription> ContractSubscriptions => Set<BemAqui.Commercial.Domain.ContractSubscription>();
    public DbSet<BemAqui.Commercial.Domain.ContractExternalRef> ContractExternalRefs => Set<BemAqui.Commercial.Domain.ContractExternalRef>();
    public DbSet<BemAqui.Commercial.Domain.ContractExternalAgreement> ContractExternalAgreements => Set<BemAqui.Commercial.Domain.ContractExternalAgreement>();

    public DbSet<BemAqui.Commercial.Domain.IndexValue> IndexValues => Set<BemAqui.Commercial.Domain.IndexValue>();

    public DbSet<BemAqui.Commercial.Domain.SubscriptionAdjustment> SubscriptionAdjustments => Set<BemAqui.Commercial.Domain.SubscriptionAdjustment>();

    public DbSet<BemAqui.Commercial.Domain.SubscriptionChange> SubscriptionChanges => Set<BemAqui.Commercial.Domain.SubscriptionChange>();

    public DbSet<BemAqui.Commercial.Domain.MrrSnapshot> MrrSnapshots => Set<BemAqui.Commercial.Domain.MrrSnapshot>();

    public DbSet<BemAqui.Commercial.Domain.SubscriptionItem> SubscriptionItems => Set<BemAqui.Commercial.Domain.SubscriptionItem>();

    public DbSet<BemAqui.Commercial.Domain.SubscriptionUsage> SubscriptionUsages => Set<BemAqui.Commercial.Domain.SubscriptionUsage>();

    public DbSet<BemAqui.Commercial.Domain.SubscriptionUsageLine> SubscriptionUsageLines => Set<BemAqui.Commercial.Domain.SubscriptionUsageLine>();

    public DbSet<BemAqui.Commercial.Domain.ProjectTimer> ProjectTimers => Set<BemAqui.Commercial.Domain.ProjectTimer>();

    public DbSet<BemAqui.Commercial.Domain.TimeEntryCostHistory> TimeEntryCostHistory => Set<BemAqui.Commercial.Domain.TimeEntryCostHistory>();

    public DbSet<BemAqui.Engineering.Domain.RoutingTemplate> RoutingTemplates => Set<BemAqui.Engineering.Domain.RoutingTemplate>();

    public DbSet<BemAqui.Engineering.Domain.RoutingTemplateStep> RoutingTemplateSteps => Set<BemAqui.Engineering.Domain.RoutingTemplateStep>();

    public DbSet<BemAqui.Engineering.Domain.RoutingTemplateItem> RoutingTemplateItems => Set<BemAqui.Engineering.Domain.RoutingTemplateItem>();

    public DbSet<BemAqui.Engineering.Domain.Bom> Boms => Set<BemAqui.Engineering.Domain.Bom>();

    public DbSet<BemAqui.Engineering.Domain.BomLine> BomLines => Set<BemAqui.Engineering.Domain.BomLine>();

    public DbSet<BemAqui.Engineering.Domain.StandardBom> StandardBoms => Set<BemAqui.Engineering.Domain.StandardBom>();

    public DbSet<BemAqui.Engineering.Domain.StandardBomLine> StandardBomLines => Set<BemAqui.Engineering.Domain.StandardBomLine>();

    public DbSet<BemAqui.Configurator.Domain.Registry.ProductConfigurator> Configurators => Set<BemAqui.Configurator.Domain.Registry.ProductConfigurator>();

    public DbSet<BemAqui.Configurator.Domain.Registry.ConfiguratorRevision> ConfiguratorRevisions => Set<BemAqui.Configurator.Domain.Registry.ConfiguratorRevision>();

    public DbSet<BemAqui.Configurator.Domain.Registry.ConfiguratorTable> ConfiguratorTables => Set<BemAqui.Configurator.Domain.Registry.ConfiguratorTable>();

    public DbSet<BemAqui.Configurator.Domain.Registry.EngineCheck> EngineChecks => Set<BemAqui.Configurator.Domain.Registry.EngineCheck>();

    public DbSet<BemAqui.Configurator.Domain.Registry.EngineCheckState> EngineCheckStates => Set<BemAqui.Configurator.Domain.Registry.EngineCheckState>();

    public DbSet<BemAqui.Configurator.Domain.Memorials.Configuration> Configurations => Set<BemAqui.Configurator.Domain.Memorials.Configuration>();

    public DbSet<BemAqui.Configurator.Domain.Memorials.ConfigurationLine> ConfigurationLines => Set<BemAqui.Configurator.Domain.Memorials.ConfigurationLine>();

    public DbSet<BemAqui.Configurator.Domain.Memorials.ConfigurationCheck> ConfigurationChecks => Set<BemAqui.Configurator.Domain.Memorials.ConfigurationCheck>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelAccount> ChannelAccounts => Set<BemAqui.Marketplaces.Domain.ChannelAccount>();

    public DbSet<BemAqui.Marketplaces.Domain.SyncCursor> SyncCursors => Set<BemAqui.Marketplaces.Domain.SyncCursor>();

    public DbSet<BemAqui.Marketplaces.Domain.SyncRequest> SyncRequests => Set<BemAqui.Marketplaces.Domain.SyncRequest>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelThrottle> ChannelThrottles => Set<BemAqui.Marketplaces.Domain.ChannelThrottle>();

    public DbSet<BemAqui.Marketplaces.Domain.HealthEvent> HealthEvents => Set<BemAqui.Marketplaces.Domain.HealthEvent>();

    public DbSet<BemAqui.Marketplaces.Domain.OAuthState> OAuthStates => Set<BemAqui.Marketplaces.Domain.OAuthState>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelAccountToken> ChannelAccountTokens => Set<BemAqui.Marketplaces.Domain.ChannelAccountToken>();

    public DbSet<BemAqui.Marketplaces.Domain.Listing> Listings => Set<BemAqui.Marketplaces.Domain.Listing>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingVariation> ListingVariations => Set<BemAqui.Marketplaces.Domain.ListingVariation>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingLink> ListingLinks => Set<BemAqui.Marketplaces.Domain.ListingLink>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingLinkIssue> ListingLinkIssues => Set<BemAqui.Marketplaces.Domain.ListingLinkIssue>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingDraft> ListingDrafts => Set<BemAqui.Marketplaces.Domain.ListingDraft>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingDraftIssue> ListingDraftIssues => Set<BemAqui.Marketplaces.Domain.ListingDraftIssue>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingDraftSpecValue> ListingDraftAttributes => Set<BemAqui.Marketplaces.Domain.ListingDraftSpecValue>();

    public DbSet<BemAqui.Marketplaces.Domain.CategoryMemory> CategoryMemories => Set<BemAqui.Marketplaces.Domain.CategoryMemory>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingDraftChannelRead> ListingDraftChannelReads => Set<BemAqui.Marketplaces.Domain.ListingDraftChannelRead>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingStatusRequest> ListingStatusRequests => Set<BemAqui.Marketplaces.Domain.ListingStatusRequest>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingBatch> ListingBatches => Set<BemAqui.Marketplaces.Domain.ListingBatch>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingBatchSend> ListingBatchSends => Set<BemAqui.Marketplaces.Domain.ListingBatchSend>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingAdoption> ListingAdoptions => Set<BemAqui.Marketplaces.Domain.ListingAdoption>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingAdoptionBatch> ListingAdoptionBatches => Set<BemAqui.Marketplaces.Domain.ListingAdoptionBatch>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingDraftPicture> ListingDraftPictures => Set<BemAqui.Marketplaces.Domain.ListingDraftPicture>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelPicture> ChannelPictures => Set<BemAqui.Marketplaces.Domain.ChannelPicture>();

    public DbSet<BemAqui.Marketplaces.Domain.ListingDraftVariation> ListingDraftVariations => Set<BemAqui.Marketplaces.Domain.ListingDraftVariation>();

    public DbSet<BemAqui.Marketplaces.Domain.VariationMemory> VariationMemories => Set<BemAqui.Marketplaces.Domain.VariationMemory>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrder> ChannelOrders => Set<BemAqui.Marketplaces.Domain.ChannelOrder>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrderLine> ChannelOrderLines => Set<BemAqui.Marketplaces.Domain.ChannelOrderLine>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrderPending> ChannelOrderPendings => Set<BemAqui.Marketplaces.Domain.ChannelOrderPending>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrderMember> ChannelOrderMembers => Set<BemAqui.Marketplaces.Domain.ChannelOrderMember>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrderIncident> ChannelOrderIncidents => Set<BemAqui.Marketplaces.Domain.ChannelOrderIncident>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelShipment> ChannelShipments => Set<BemAqui.Marketplaces.Domain.ChannelShipment>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrderShortage> ChannelOrderShortages => Set<BemAqui.Marketplaces.Domain.ChannelOrderShortage>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrderSettings> ChannelOrderSettings => Set<BemAqui.Marketplaces.Domain.ChannelOrderSettings>();

    public DbSet<BemAqui.Marketplaces.Domain.PublishedState> PublishedStates => Set<BemAqui.Marketplaces.Domain.PublishedState>();

    public DbSet<BemAqui.Marketplaces.Domain.SafetyStockOverride> SafetyStockOverrides => Set<BemAqui.Marketplaces.Domain.SafetyStockOverride>();

    public DbSet<BemAqui.Marketplaces.Domain.LinkStockItem> LinkStockItems => Set<BemAqui.Marketplaces.Domain.LinkStockItem>();

    public DbSet<BemAqui.Marketplaces.Domain.StockSendLog> StockSendLogs => Set<BemAqui.Marketplaces.Domain.StockSendLog>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelOrderFee> ChannelOrderFees => Set<BemAqui.Marketplaces.Domain.ChannelOrderFee>();

    public DbSet<BemAqui.Marketplaces.Domain.ChannelFeeAccount> ChannelFeeAccounts => Set<BemAqui.Marketplaces.Domain.ChannelFeeAccount>();

    public DbSet<BemAqui.Marketplaces.Domain.PayoutImport> PayoutImports => Set<BemAqui.Marketplaces.Domain.PayoutImport>();

    public DbSet<BemAqui.Marketplaces.Domain.PayoutRelease> PayoutReleases => Set<BemAqui.Marketplaces.Domain.PayoutRelease>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseRequest> PurchaseRequests => Set<BemAqui.Purchasing.Domain.PurchaseRequest>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseRequestLine> PurchaseRequestLines => Set<BemAqui.Purchasing.Domain.PurchaseRequestLine>();

    public DbSet<BemAqui.Purchasing.Domain.PurchasingParameter> PurchasingParameters => Set<BemAqui.Purchasing.Domain.PurchasingParameter>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseOrder> PurchaseOrders => Set<BemAqui.Purchasing.Domain.PurchaseOrder>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseOrderLine> PurchaseOrderLines => Set<BemAqui.Purchasing.Domain.PurchaseOrderLine>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseOrderLevel> PurchaseOrderLevels => Set<BemAqui.Purchasing.Domain.PurchaseOrderLevel>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseOrderApproval> PurchaseOrderApprovals => Set<BemAqui.Purchasing.Domain.PurchaseOrderApproval>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseOrderPriceCorrection> PurchaseOrderPriceCorrections => Set<BemAqui.Purchasing.Domain.PurchaseOrderPriceCorrection>();

    public DbSet<BemAqui.Purchasing.Domain.GoodsReceipt> GoodsReceipts => Set<BemAqui.Purchasing.Domain.GoodsReceipt>();

    public DbSet<BemAqui.Purchasing.Domain.GoodsReceiptLine> GoodsReceiptLines => Set<BemAqui.Purchasing.Domain.GoodsReceiptLine>();

    public DbSet<BemAqui.Purchasing.Domain.Rfq> Rfqs => Set<BemAqui.Purchasing.Domain.Rfq>();

    public DbSet<BemAqui.Purchasing.Domain.RfqSupplier> RfqSuppliers => Set<BemAqui.Purchasing.Domain.RfqSupplier>();

    public DbSet<BemAqui.Purchasing.Domain.RfqLine> RfqLines => Set<BemAqui.Purchasing.Domain.RfqLine>();

    public DbSet<BemAqui.Purchasing.Domain.RfqLineRequest> RfqLineRequests => Set<BemAqui.Purchasing.Domain.RfqLineRequest>();

    public DbSet<BemAqui.Purchasing.Domain.RfqQuote> RfqQuotes => Set<BemAqui.Purchasing.Domain.RfqQuote>();

    public DbSet<BemAqui.Purchasing.Domain.PurchaseOrderDispatch> PurchaseOrderDispatches => Set<BemAqui.Purchasing.Domain.PurchaseOrderDispatch>();

    public DbSet<BemAqui.Fiscal.Domain.FiscalIntegrationSettings> FiscalIntegrationSettings => Set<BemAqui.Fiscal.Domain.FiscalIntegrationSettings>();

    public DbSet<BemAqui.Fiscal.Domain.OutgoingInvoice> OutgoingInvoices => Set<BemAqui.Fiscal.Domain.OutgoingInvoice>();

    public DbSet<BemAqui.Fiscal.Domain.FiscalSettings> FiscalSettings => Set<BemAqui.Fiscal.Domain.FiscalSettings>();

    public DbSet<BemAqui.Fiscal.Domain.SettingConfirmation> SettingConfirmations => Set<BemAqui.Fiscal.Domain.SettingConfirmation>();

    public DbSet<BemAqui.Fiscal.Domain.FiscalOutsideStep> FiscalOutsideSteps => Set<BemAqui.Fiscal.Domain.FiscalOutsideStep>();

    public DbSet<BemAqui.Fiscal.Domain.CertificateUpload> CertificateUploads => Set<BemAqui.Fiscal.Domain.CertificateUpload>();

    public DbSet<BemAqui.Fiscal.Domain.TaxRule> TaxRules => Set<BemAqui.Fiscal.Domain.TaxRule>();

    public DbSet<BemAqui.Fiscal.Domain.OutgoingInvoiceItem> OutgoingInvoiceItems => Set<BemAqui.Fiscal.Domain.OutgoingInvoiceItem>();

    public DbSet<BemAqui.Fiscal.Domain.OutgoingInvoiceReceivable> OutgoingInvoiceReceivables => Set<BemAqui.Fiscal.Domain.OutgoingInvoiceReceivable>();

    public DbSet<BemAqui.Fiscal.Domain.NumberGap> NumberGaps => Set<BemAqui.Fiscal.Domain.NumberGap>();

    public DbSet<BemAqui.Fiscal.Domain.FiscalEvent> FiscalEvents => Set<BemAqui.Fiscal.Domain.FiscalEvent>();

    public DbSet<BemAqui.Fiscal.Domain.CancellationRequest> CancellationRequests => Set<BemAqui.Fiscal.Domain.CancellationRequest>();

    public DbSet<BemAqui.Fiscal.Domain.IncomingInvoice> IncomingInvoices => Set<BemAqui.Fiscal.Domain.IncomingInvoice>();

    public DbSet<BemAqui.Fiscal.Domain.IncomingInvoiceItem> IncomingInvoiceItems => Set<BemAqui.Fiscal.Domain.IncomingInvoiceItem>();

    public DbSet<BemAqui.Fiscal.Domain.InstallationBilling> InstallationBillings => Set<BemAqui.Fiscal.Domain.InstallationBilling>();
    public DbSet<BemAqui.Fiscal.Domain.IncomingInvoiceReading> IncomingInvoiceReadings => Set<BemAqui.Fiscal.Domain.IncomingInvoiceReading>();

    public DbSet<BemAqui.Pricing.Domain.PricingPolicy> PricingPolicies => Set<BemAqui.Pricing.Domain.PricingPolicy>();

    public DbSet<BemAqui.Pricing.Domain.PricingCategoryRule> PricingCategoryRules => Set<BemAqui.Pricing.Domain.PricingCategoryRule>();

    public DbSet<BemAqui.Pricing.Domain.CostSheet> CostSheets => Set<BemAqui.Pricing.Domain.CostSheet>();

    public DbSet<BemAqui.Pricing.Domain.CostSheetLine> CostSheetLines => Set<BemAqui.Pricing.Domain.CostSheetLine>();

    public DbSet<BemAqui.Pricing.Domain.ItemPrice> ItemPrices => Set<BemAqui.Pricing.Domain.ItemPrice>();

    public DbSet<BemAqui.Pricing.Domain.PriceReview> PriceReviews => Set<BemAqui.Pricing.Domain.PriceReview>();

    public DbSet<BemAqui.Pricing.Domain.PriceRecalcRequest> PriceRecalcRequests => Set<BemAqui.Pricing.Domain.PriceRecalcRequest>();

    public DbSet<BemAqui.Pricing.Domain.PriceRecalcSchedule> PriceRecalcSchedules => Set<BemAqui.Pricing.Domain.PriceRecalcSchedule>();

    public DbSet<BemAqui.Pos.Domain.Store> Stores => Set<BemAqui.Pos.Domain.Store>();

    public DbSet<BemAqui.Pos.Domain.Register> Registers => Set<BemAqui.Pos.Domain.Register>();

    public DbSet<BemAqui.Pos.Domain.CatalogItem> CatalogItems => Set<BemAqui.Pos.Domain.CatalogItem>();

    public DbSet<BemAqui.Pos.Domain.CatalogStoreBuild> CatalogStoreBuilds => Set<BemAqui.Pos.Domain.CatalogStoreBuild>();

    public DbSet<BemAqui.Pos.Domain.CashSession> CashSessions => Set<BemAqui.Pos.Domain.CashSession>();

    public DbSet<BemAqui.Pos.Domain.CashMovement> CashMovements => Set<BemAqui.Pos.Domain.CashMovement>();

    public DbSet<BemAqui.Pos.Domain.CashCount> CashCounts => Set<BemAqui.Pos.Domain.CashCount>();

    public DbSet<BemAqui.Pos.Domain.CashPixCheck> CashPixChecks => Set<BemAqui.Pos.Domain.CashPixCheck>();

    public DbSet<BemAqui.Pos.Domain.Printer> Printers => Set<BemAqui.Pos.Domain.Printer>();

    public DbSet<BemAqui.Pos.Domain.PrintRecord> PrintRecords => Set<BemAqui.Pos.Domain.PrintRecord>();

    public DbSet<BemAqui.Pos.Domain.DeviceEvent> DeviceEvents => Set<BemAqui.Pos.Domain.DeviceEvent>();

    public DbSet<BemAqui.Pos.Domain.SyncDivergence> SyncDivergences => Set<BemAqui.Pos.Domain.SyncDivergence>();

    public DbSet<BemAqui.Pos.Domain.OperatorIncident> OperatorIncidents => Set<BemAqui.Pos.Domain.OperatorIncident>();

    public DbSet<BemAqui.Pos.Domain.SessionSale> SessionSales => Set<BemAqui.Pos.Domain.SessionSale>();

    public DbSet<BemAqui.Pos.Domain.SupervisorApproval> SupervisorApprovals => Set<BemAqui.Pos.Domain.SupervisorApproval>();

    public DbSet<BemAqui.Sales.Domain.Sale> Sales => Set<BemAqui.Sales.Domain.Sale>();

    public DbSet<BemAqui.Sales.Domain.SaleLine> SaleLines => Set<BemAqui.Sales.Domain.SaleLine>();

    public DbSet<BemAqui.Sales.Domain.SalePart> SaleParts => Set<BemAqui.Sales.Domain.SalePart>();

    public DbSet<BemAqui.Sales.Domain.SalePayment> SalePayments => Set<BemAqui.Sales.Domain.SalePayment>();

    public DbSet<BemAqui.Sales.Domain.SaleCustomerDocument> SaleCustomerDocuments => Set<BemAqui.Sales.Domain.SaleCustomerDocument>();

    public DbSet<BemAqui.Sales.Domain.BlindIndexKey> BlindIndexKeys => Set<BemAqui.Sales.Domain.BlindIndexKey>();

    public DbSet<BemAqui.Sales.Domain.SaleStockPosting> SaleStockPostings => Set<BemAqui.Sales.Domain.SaleStockPosting>();

    public DbSet<BemAqui.Sales.Domain.SaleReturn> SaleReturns => Set<BemAqui.Sales.Domain.SaleReturn>();

    public DbSet<BemAqui.Sales.Domain.SaleReturnLine> SaleReturnLines => Set<BemAqui.Sales.Domain.SaleReturnLine>();

    public DbSet<BemAqui.Sales.Domain.StoreCredit> StoreCredits => Set<BemAqui.Sales.Domain.StoreCredit>();

    public DbSet<BemAqui.Sales.Domain.StoreCreditMovement> StoreCreditMovements => Set<BemAqui.Sales.Domain.StoreCreditMovement>();

    public DbSet<BemAqui.Sales.Domain.SalesOrder> SalesOrders => Set<BemAqui.Sales.Domain.SalesOrder>();

    public DbSet<BemAqui.Sales.Domain.SalesOrderLine> SalesOrderLines => Set<BemAqui.Sales.Domain.SalesOrderLine>();

    public DbSet<BemAqui.Sales.Domain.SalesOrderTransition> SalesOrderTransitions => Set<BemAqui.Sales.Domain.SalesOrderTransition>();

    public DbSet<BemAqui.Sales.Domain.SalesOrderParameters> SalesOrderParameters => Set<BemAqui.Sales.Domain.SalesOrderParameters>();

    public DbSet<BemAqui.Assets.Domain.Asset> Assets => Set<BemAqui.Assets.Domain.Asset>();

    public DbSet<BemAqui.Assets.Domain.AssetSite> AssetSites => Set<BemAqui.Assets.Domain.AssetSite>();

    public DbSet<BemAqui.Assets.Domain.AssetParameter> AssetParameters => Set<BemAqui.Assets.Domain.AssetParameter>();

    public DbSet<BemAqui.Assets.Domain.AssetMovement> AssetMovements => Set<BemAqui.Assets.Domain.AssetMovement>();

    public DbSet<BemAqui.Assets.Domain.MaintenancePlan> MaintenancePlans => Set<BemAqui.Assets.Domain.MaintenancePlan>();

    public DbSet<BemAqui.Assets.Domain.AssetMeterReading> AssetMeterReadings => Set<BemAqui.Assets.Domain.AssetMeterReading>();

    public DbSet<BemAqui.Assets.Domain.MaintenanceOrder> MaintenanceOrders => Set<BemAqui.Assets.Domain.MaintenanceOrder>();

    public DbSet<BemAqui.Assets.Domain.MaintenanceOrderChecklistItem> MaintenanceOrderChecklist => Set<BemAqui.Assets.Domain.MaintenanceOrderChecklistItem>();

    public DbSet<BemAqui.Assets.Domain.MaintenanceOrderCost> MaintenanceOrderCosts => Set<BemAqui.Assets.Domain.MaintenanceOrderCost>();

    // CAT-01: catálogo de produtos (schema catalog_products).
    public DbSet<BemAqui.Catalog.Domain.ProductCategory> ProductCategories => Set<BemAqui.Catalog.Domain.ProductCategory>();

    public DbSet<BemAqui.Catalog.Domain.Product> Products => Set<BemAqui.Catalog.Domain.Product>();

    public DbSet<BemAqui.Catalog.Domain.ProductBarcode> ProductBarcodes => Set<BemAqui.Catalog.Domain.ProductBarcode>();

    // CAT-10a: marcas.
    public DbSet<BemAqui.Catalog.Domain.Brand> ProductBrands => Set<BemAqui.Catalog.Domain.Brand>();

    public DbSet<BemAqui.Catalog.Domain.KitComponent> KitComponents => Set<BemAqui.Catalog.Domain.KitComponent>();

    public DbSet<BemAqui.Catalog.Domain.ProductPhoto> ProductPhotos => Set<BemAqui.Catalog.Domain.ProductPhoto>();

    public DbSet<BemAqui.Catalog.Domain.PriceList> PriceLists => Set<BemAqui.Catalog.Domain.PriceList>();

    public DbSet<BemAqui.Catalog.Domain.PriceListItem> PriceListItems => Set<BemAqui.Catalog.Domain.PriceListItem>();

    public DbSet<BemAqui.Catalog.Domain.PriceChange> PriceChanges => Set<BemAqui.Catalog.Domain.PriceChange>();

    // CAT-03a: tabela de preço do cliente.
    public DbSet<BemAqui.Catalog.Domain.CustomerPriceList> CustomerPriceLists => Set<BemAqui.Catalog.Domain.CustomerPriceList>();

    // CAT-02: importação de produtos por planilha.
    public DbSet<BemAqui.Catalog.Domain.ProductImportRun> ProductImportRuns => Set<BemAqui.Catalog.Domain.ProductImportRun>();

    public DbSet<BemAqui.Production.Domain.Downtime> Downtimes => Set<BemAqui.Production.Domain.Downtime>();

    public DbSet<JobPosition> JobPositions => Set<JobPosition>();

    public DbSet<WorkSchedule> WorkSchedules => Set<WorkSchedule>();

    public DbSet<LaborUnion> LaborUnions => Set<LaborUnion>();

    public DbSet<Employee> Employees => Set<Employee>();

    public DbSet<EmployeeHistoryEntry> EmployeeHistory => Set<EmployeeHistoryEntry>();

    public DbSet<EmployeeDependent> EmployeeDependents => Set<EmployeeDependent>();

    public DbSet<PayrollItem> PayrollItems => Set<PayrollItem>();

    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();

    public DbSet<Payslip> Payslips => Set<Payslip>();

    public DbSet<PayslipLine> PayslipLines => Set<PayslipLine>();

    public DbSet<PayrollRunCharge> PayrollRunCharges => Set<PayrollRunCharge>();

    public DbSet<HrParameter> HrParameters => Set<HrParameter>();

    public DbSet<PayrollForecast> PayrollForecasts => Set<PayrollForecast>();

    public DbSet<TimeEntry> TimeEntries => Set<TimeEntry>();

    public DbSet<TimeClockGeoConsent> TimeClockGeoConsents => Set<TimeClockGeoConsent>();

    public DbSet<TimeAdjustment> TimeAdjustments => Set<TimeAdjustment>();

    public DbSet<Timesheet> Timesheets => Set<Timesheet>();

    public DbSet<TimesheetDayReview> TimesheetDayReviews => Set<TimesheetDayReview>();

    public DbSet<PayrollTaxTable> PayrollTaxTables => Set<PayrollTaxTable>();

    public DbSet<PayrollTaxTableDataset> PayrollTaxTableDatasets => Set<PayrollTaxTableDataset>();

    public DbSet<PayrollCalculationLog> PayrollCalculationLogs => Set<PayrollCalculationLog>();

    public DbSet<PayrollParallelRun> PayrollParallelRuns => Set<PayrollParallelRun>();

    public DbSet<PayrollParallelDifference> PayrollParallelDifferences => Set<PayrollParallelDifference>();

    public DbSet<PayrollItemMapping> PayrollItemMappings => Set<PayrollItemMapping>();

    public DbSet<PayrollModeChange> PayrollModeChanges => Set<PayrollModeChange>();

    public DbSet<VacationPeriod> VacationPeriods => Set<VacationPeriod>();

    public DbSet<VacationSchedule> VacationSchedules => Set<VacationSchedule>();

    public DbSet<EmployeeTermination> EmployeeTerminations => Set<EmployeeTermination>();

    public DbSet<ImportRun> ImportRuns => Set<ImportRun>();

    public DbSet<ImportItem> ImportItems => Set<ImportItem>();

    public DbSet<ExternalRef> ExternalRefs => Set<ExternalRef>();

    protected override void ConfigureModules(ModelBuilder modelBuilder)
    {
        // Busca por parte do nome e do CNPJ (CAD-01a CA 18). pg_trgm é extensão confiável: o dono do banco cria.
        modelBuilder.HasPostgresExtension("pg_trgm");
        // OFF-01: cursor do catálogo do caixa (pos.catalog_items.change_seq), em série pela trava do tenant.
        modelBuilder.HasSequence<long>("catalog_change_seq", BemAqui.Pos.Application.PosSchema.Name);
        foreach (var module in ModuleRegistry.All)
        {
            if (module.PersistenceAssembly is { } assembly)
            {
                modelBuilder.ApplyConfigurationsFromAssembly(assembly);
            }
        }
    }
}
