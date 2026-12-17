using BemAqui.Migrations.Application;
using Hangfire;

namespace BemAqui.Host;

/// <summary>
/// Recorrentes globais do Hangfire, registrados na subida do processo que roda o servidor de jobs (ADR 0006: um recorrente
/// por rotina, que enfileira um job por tenant). Hoje: o prazo da staging da importação (MIG-01a CA 22), a expiração de orçamentos, as despesas recorrentes, o aviso de vencidos, a "OS atrasada" (PRD-02 CA 11), a recomposição do custo dos apontamentos (PRD-04 CA 12) os eventos de afastamento (CAD-04c1) e o recálculo do plano de produção de hora em hora (PLN-01a).
/// </summary>
internal sealed class RecurringJobsRegistrar(IRecurringJobManager recurring, IConfiguration configuration) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        recurring.AddOrUpdate<MigrationStagingRecurringJob>(MigrationStagingRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            MigrationStagingRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Parties.Application.CnpjLookupPurgeRecurringJob>(BemAqui.Parties.Application.CnpjLookupPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Parties.Application.CnpjLookupPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // INT-04 (revisão de segurança): códigos de identidade vencidos ou encerrados há mais de 24 h, de hora em hora.
        recurring.AddOrUpdate<BemAqui.Parties.Application.IdentityChallengePurgeRecurringJob>(BemAqui.Parties.Application.IdentityChallengePurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Parties.Application.IdentityChallengePurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Código IBGE dos endereços que ficaram sem ele (importação, API): dispara na subida (depois do deploy) e repete de madrugada;
        // só toca o que continua vazio, então depois da primeira execução quase não faz nada.
        recurring.AddOrUpdate<BemAqui.Parties.Application.PartyIbgeBackfillRecurringJob>(BemAqui.Parties.Application.PartyIbgeBackfillRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Parties.Application.PartyIbgeBackfillRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.Trigger(BemAqui.Parties.Application.PartyIbgeBackfillRecurringJob.Id);
        recurring.AddOrUpdate<BemAqui.Finance.Application.RecurringPayablesRecurringJob>(BemAqui.Finance.Application.RecurringPayablesRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Finance.Application.RecurringPayablesRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // REC-01b: assinaturas que começam numa data (05:50) e a cobrança mensal das assinaturas (06:00), um job por tenant.
        recurring.AddOrUpdate<BemAqui.Commercial.Application.SubscriptionStartRecurringJob>(BemAqui.Commercial.Application.SubscriptionStartRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.SubscriptionStartRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // REC-01e: ciclo de vida das assinaturas (05:30): encerramento por prazo, sugestão de suspensão por atraso e conclusão do contrato.
        recurring.AddOrUpdate<BemAqui.Commercial.Application.SubscriptionLifecycleRecurringJob>(BemAqui.Commercial.Application.SubscriptionLifecycleRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.SubscriptionLifecycleRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // REC-01f: fotografia diária da receita recorrente (06:30), um job por tenant, depois da cobrança.
        recurring.AddOrUpdate<BemAqui.Commercial.Application.MrrSnapshotRecurringJob>(BemAqui.Commercial.Application.MrrSnapshotRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.MrrSnapshotRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // REC-01d: propostas de reajuste anual (05:40, todo dia) e variações dos índices do BCB (dia 12, 05:20), um job por tenant.
        recurring.AddOrUpdate<BemAqui.Commercial.Application.SubscriptionAdjustmentRecurringJob>(BemAqui.Commercial.Application.SubscriptionAdjustmentRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.SubscriptionAdjustmentRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Commercial.Application.IndexValuesRecurringJob>(BemAqui.Commercial.Application.IndexValuesRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.IndexValuesRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Finance.Application.SubscriptionBillingRecurringJob>(BemAqui.Finance.Application.SubscriptionBillingRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Finance.Application.SubscriptionBillingRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Vencimento do certificado do Inter (BNK-01a CA 15): 08:00 de São Paulo, um job por tenant.
        recurring.AddOrUpdate<BemAqui.Finance.Application.InterCertificateExpiryRecurringJob>(BemAqui.Finance.Application.InterCertificateExpiryRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Finance.Application.InterCertificateExpiryRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Conferência dos boletos com o Inter (BNK-02 CA 11): 07:00 e 13:00 de São Paulo, um job por tenant com o finance liberado.
        recurring.AddOrUpdate<BemAqui.Finance.Application.InterBillingReconcileRecurringJob>(BemAqui.Finance.Application.InterBillingReconcileRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Finance.Application.InterBillingReconcileRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Extrato do banco pela API do Inter (BNK-03a CA 1): 06:30 de São Paulo, um job por tenant com o finance liberado.
        recurring.AddOrUpdate<BemAqui.Finance.Application.Statements.InterStatementImportRecurringJob>(BemAqui.Finance.Application.Statements.InterStatementImportRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Finance.Application.Statements.InterStatementImportRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Régua de cobrança (FIN-09 CA 4): a cada 15 min das 07:00 às 20:45 de São Paulo; cada tenant envia a partir do horário da régua.
        recurring.AddOrUpdate<BemAqui.Finance.Application.CollectionRemindersRecurringJob>(BemAqui.Finance.Application.CollectionRemindersRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Finance.Application.CollectionRemindersRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Finance.Application.OverdueReceivablesRecurringJob>(BemAqui.Finance.Application.OverdueReceivablesRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Finance.Application.OverdueReceivablesRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // INT-01: conexões de aplicativo (aviso de 30 dias, suspensão aos 12 meses, módulo desligado há 30 dias) e limpeza dos tokens, diária, por tenant.
        recurring.AddOrUpdate<BemAqui.Identity.Application.ConnectedApps.ConnectedAppDailyRecurringJob>(BemAqui.Identity.Application.ConnectedApps.ConnectedAppDailyRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Identity.Application.ConnectedApps.ConnectedAppDailyRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // VND-02a CA 12: pedidos de venda com a reserva vencida são cancelados a cada 15 minutos, um job por tenant.
        recurring.AddOrUpdate<BemAqui.Sales.Application.SalesOrderExpiryRecurringJob>(BemAqui.Sales.Application.SalesOrderExpiryRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Sales.Application.SalesOrderExpiryRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Abatimentos de vale-troca sem venda concluída em 24 h voltam ao vale (PDV-06, revisão de segurança, achado 4): de hora em hora, um job por tenant.
        recurring.AddOrUpdate<BemAqui.Sales.Application.ReleaseStoreCreditOrphansRecurringJob>(BemAqui.Sales.Application.ReleaseStoreCreditOrphansRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Sales.Application.ReleaseStoreCreditOrphansRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // CFG-03d CA 16: vínculo do memorial com o projeto que ficou pendente (aprovação com o Configurador desligado), de hora em hora, um job por tenant.
        recurring.AddOrUpdate<BemAqui.Commercial.Application.LinkConfigurationsRecurringJob>(BemAqui.Commercial.Application.LinkConfigurationsRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.LinkConfigurationsRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // CFG-02c CA 13 (M-7): conferência dos casos de teste quando a versão do motor muda; dispara na subida (depois do deploy) e de madrugada. Só enfileira
        // por tenant com o módulo liberado e a versão ainda não conferida; sem mudança de versão, não enfileira nada.
        recurring.AddOrUpdate<BemAqui.Configurator.Application.ConfiguratorEngineCheckRecurringJob>(BemAqui.Configurator.Application.ConfiguratorEngineCheckRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Configurator.Application.ConfiguratorEngineCheckRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.Trigger(BemAqui.Configurator.Application.ConfiguratorEngineCheckRecurringJob.Id);
        recurring.AddOrUpdate<BemAqui.Commercial.Application.ExpireQuotesRecurringJob>(BemAqui.Commercial.Application.ExpireQuotesRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.ExpireQuotesRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Recomposição do custo dos apontamentos fechados antes da PRD-04 (D3, CA 12): dispara já na subida (depois do deploy) e
        // repete de madrugada; idempotente, termina sem fazer nada quando não há pendente.
        recurring.AddOrUpdate<BemAqui.Production.Application.LaborCostBackfillRecurringJob>(BemAqui.Production.Application.LaborCostBackfillRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Production.Application.LaborCostBackfillRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.Trigger(BemAqui.Production.Application.LaborCostBackfillRecurringJob.Id);
        // Recomposição das reservas das BOMs já liberadas (EST-02 CA 12, D3): dispara na subida e repete de madrugada; depois da
        // primeira execução completa no tenant, não faz nada.
        recurring.AddOrUpdate<BemAqui.Inventory.Application.ReservationBackfillRecurringJob>(BemAqui.Inventory.Application.ReservationBackfillRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Inventory.Application.ReservationBackfillRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.Trigger(BemAqui.Inventory.Application.ReservationBackfillRecurringJob.Id);
        // Recomposição do custo de material das saídas com projeto publicadas antes do consumidor (EST-03 CA 11, D3): dispara na subida e
        // repete de madrugada; sem nada faltando na razão, não grava.
        recurring.AddOrUpdate<BemAqui.Commercial.Application.MaterialCostBackfillRecurringJob>(BemAqui.Commercial.Application.MaterialCostBackfillRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.MaterialCostBackfillRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.Trigger(BemAqui.Commercial.Application.MaterialCostBackfillRecurringJob.Id);
        // EXE-01a CA 5: ajuste automático do tipo do projeto, na subida e de madrugada; com a marca do tenant, termina sem ler nada.
        recurring.AddOrUpdate<BemAqui.Commercial.Application.ExecutionKindBackfillRecurringJob>(BemAqui.Commercial.Application.ExecutionKindBackfillRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Commercial.Application.ExecutionKindBackfillRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.Trigger(BemAqui.Commercial.Application.ExecutionKindBackfillRecurringJob.Id);
        // Afastamentos com data futura (CAD-04c1 CA 7): 00:15 de São Paulo, ou o horário do parâmetro.
        recurring.AddOrUpdate<BemAqui.HR.Application.EmployeeLeaveEventsRecurringJob>(BemAqui.HR.Application.EmployeeLeaveEventsRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            configuration[BemAqui.HR.Application.EmployeeLeaveEventsRecurringJob.CronSetting] ?? BemAqui.HR.Application.EmployeeLeaveEventsRecurringJob.Cron,
            new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Férias (FLH-03 CA 3): períodos, férias gozadas e o aviso de vencimento, 06:20 de São Paulo, ou o horário do parâmetro.
        recurring.AddOrUpdate<BemAqui.HR.Application.VacationDueRecurringJob>(BemAqui.HR.Application.VacationDueRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            configuration[BemAqui.HR.Application.VacationDueRecurringJob.CronSetting] ?? BemAqui.HR.Application.VacationDueRecurringJob.Cron,
            new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.BuildingBlocks.Persistence.IdempotencyPurgeRecurringJob>(BemAqui.BuildingBlocks.Persistence.IdempotencyPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.BuildingBlocks.Persistence.IdempotencyPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Outbox e inbox entregues há mais de 30 dias (ADR 0037 §2, LGPD-01a CA 6): 03:30 de São Paulo.
        recurring.AddOrUpdate<BemAqui.BuildingBlocks.Messaging.OutboxPurgeRecurringJob>(BemAqui.BuildingBlocks.Messaging.OutboxPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.BuildingBlocks.Messaging.OutboxPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Pedidos do titular (LGPD-01a CA 3 e 10): aviso do prazo às 08:00 e expurgo das exportações às 03:45 de São Paulo.
        recurring.AddOrUpdate<BemAqui.Identity.Application.Privacy.PrivacyDueRecurringJob>(BemAqui.Identity.Application.Privacy.PrivacyDueRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Identity.Application.Privacy.PrivacyDueRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Identity.Application.Privacy.PrivacyExportPurgeRecurringJob>(BemAqui.Identity.Application.Privacy.PrivacyExportPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Identity.Application.Privacy.PrivacyExportPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Webhooks (FND-16 CA 11 e 14): expurgo do corpo com mais de 90 dias às 03:00 de São Paulo e varredor de eventos parados a cada 5 min.
        recurring.AddOrUpdate<BemAqui.BuildingBlocks.Webhooks.WebhookEventsPurgeRecurringJob>(BemAqui.BuildingBlocks.Webhooks.WebhookEventsPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.BuildingBlocks.Webhooks.WebhookEventsPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Avisos de saída (INT-02 CA 7 e 14): varredor das entregas paradas a cada 5 min e expurgo do conteúdo com mais de 90 dias às 03:10.
        recurring.AddOrUpdate<BemAqui.BuildingBlocks.Webhooks.OutboundWebhookSweepRecurringJob>(BemAqui.BuildingBlocks.Webhooks.OutboundWebhookSweepRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.BuildingBlocks.Webhooks.OutboundWebhookSweepRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.BuildingBlocks.Webhooks.OutboundWebhookPurgeRecurringJob>(BemAqui.BuildingBlocks.Webhooks.OutboundWebhookPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.BuildingBlocks.Webhooks.OutboundWebhookPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // WhatsApp do ERP pelo Conecta (ATD-06a CA 7 e 8): libera, reenvia o aviso sem confirmação e vence o que passou do prazo, a cada 5 min.
        recurring.AddOrUpdate<BemAqui.BuildingBlocks.WhatsApp.WhatsAppSweepRecurringJob>(BemAqui.BuildingBlocks.WhatsApp.WhatsAppSweepRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.BuildingBlocks.WhatsApp.WhatsAppSweepRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.BuildingBlocks.Webhooks.WebhookStalledSweepRecurringJob>(BemAqui.BuildingBlocks.Webhooks.WebhookStalledSweepRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.BuildingBlocks.Webhooks.WebhookStalledSweepRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Conferência de notas fiscais pendentes (FIS-01 CA 14): a cada 10 min, um job por tenant com o módulo fiscal liberado.
        recurring.AddOrUpdate<BemAqui.Fiscal.Application.Invoices.FiscalPendingCheckRecurringJob>(BemAqui.Fiscal.Application.Invoices.FiscalPendingCheckRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Fiscal.Application.Invoices.FiscalPendingCheckRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // FIS-02a CA 14: aviso do vencimento do certificado A1, diário às 08:00 de São Paulo.
        recurring.AddOrUpdate<BemAqui.Fiscal.Application.Certificates.FiscalCertificateExpiryRecurringJob>(BemAqui.Fiscal.Application.Certificates.FiscalCertificateExpiryRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Fiscal.Application.Certificates.FiscalCertificateExpiryRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // FIS-03b CA 12 e CA 2: lembrete semanal dos números a inutilizar e a expiração dos pedidos de cancelamento, de hora em hora.
        recurring.AddOrUpdate<BemAqui.Fiscal.Application.Invoices.FiscalInvalidationReminderRecurringJob>(BemAqui.Fiscal.Application.Invoices.FiscalInvalidationReminderRecurringJob.Id,
            j => j.ExecuteAsync(CancellationToken.None), BemAqui.Fiscal.Application.Invoices.FiscalInvalidationReminderRecurringJob.Cron,
            new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Fiscal.Application.Invoices.CancellationRequestExpiryRecurringJob>(BemAqui.Fiscal.Application.Invoices.CancellationRequestExpiryRecurringJob.Id,
            j => j.ExecuteAsync(CancellationToken.None), BemAqui.Fiscal.Application.Invoices.CancellationRequestExpiryRecurringJob.Cron,
            new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // 07:00 de São Paulo como valor inicial; o horário é parâmetro (Jobs:Cron:production-late-orders).
        recurring.AddOrUpdate<BemAqui.Production.Application.LateOrdersRecurringJob>(BemAqui.Production.Application.LateOrdersRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            configuration["Jobs:Cron:" + BemAqui.Production.Application.LateOrdersRecurringJob.Id] is { Length: > 0 } cron ? cron : BemAqui.Production.Application.LateOrdersRecurringJob.Cron,
            new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Recálculo do plano de produção de hora em hora (PLN-01a CA 13), fuso de São Paulo; só tenants com a Produção liberada.
        recurring.AddOrUpdate<BemAqui.Production.Application.PlanningRecalculateRecurringJob>(BemAqui.Production.Application.PlanningRecalculateRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Production.Application.PlanningRecalculateRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // PRC-05 (M2): varredura da fila do recálculo de preços a cada 10 min (job perdido); só tenants com a Precificação liberada.
        recurring.AddOrUpdate<BemAqui.Pricing.Application.PriceRecalcSweepRecurringJob>(BemAqui.Pricing.Application.PriceRecalcSweepRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Pricing.Application.PriceRecalcSweepRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Aparelhos da fábrica sem uso há 30 dias ou vencidos (PRD-03b CA 8): 00:30 de São Paulo.
        recurring.AddOrUpdate<BemAqui.Pos.Application.PosSyncAlertRecurringJob>(BemAqui.Pos.Application.PosSyncAlertRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Pos.Application.PosSyncAlertRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Sales.Application.SaleCustomerDocumentPurgeRecurringJob>(BemAqui.Sales.Application.SaleCustomerDocumentPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Sales.Application.SaleCustomerDocumentPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Identity.Application.Shopfloor.ShopfloorDevicesRecurringJob>(BemAqui.Identity.Application.Shopfloor.ShopfloorDevicesRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Identity.Application.Shopfloor.ShopfloorDevicesRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Resumo diário dos lançamentos manuais do estoque ao Proprietário (EST-01a CA 12, D7): 06:30 de São Paulo, valor inicial.
        recurring.AddOrUpdate<BemAqui.Inventory.Application.ManualDigestRecurringJob>(BemAqui.Inventory.Application.ManualDigestRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            configuration["Jobs:Cron:" + BemAqui.Inventory.Application.ManualDigestRecurringJob.Id] is { Length: > 0 } digest ? digest : BemAqui.Inventory.Application.ManualDigestRecurringJob.Cron,
            new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Solicitações de compra (CMP-01): a recomposição das faltas que já existiam (D3, CA 7) dispara na subida e repete às 03:50; o
        // job do estoque mínimo (CA 9) roda às 06:00 de São Paulo (valor inicial; Jobs:Cron:purchasing-min-stock muda) e antes recompõe
        // as faltas de novo (rede de segurança).
        recurring.AddOrUpdate<BemAqui.Purchasing.Application.ShortageBackfillRecurringJob>(BemAqui.Purchasing.Application.ShortageBackfillRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Purchasing.Application.ShortageBackfillRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.Trigger(BemAqui.Purchasing.Application.ShortageBackfillRecurringJob.Id);
        recurring.AddOrUpdate<BemAqui.Purchasing.Application.MinStockPurchaseRequestRecurringJob>(BemAqui.Purchasing.Application.MinStockPurchaseRequestRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            configuration["Jobs:Cron:" + BemAqui.Purchasing.Application.MinStockPurchaseRequestRecurringJob.Id] is { Length: > 0 } minStock ? minStock : BemAqui.Purchasing.Application.MinStockPurchaseRequestRecurringJob.Cron,
            new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Manutenção preventiva (PAT-03a CA 3): 06:00 de São Paulo, um job por tenant com o assets liberado (aviso na antecedência e OS no vencimento).
        recurring.AddOrUpdate<BemAqui.Assets.Application.MaintenanceDueRecurringJob>(BemAqui.Assets.Application.MaintenanceDueRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Assets.Application.MaintenanceDueRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Fila de chamadas ao canal de venda (MKT-00d1): a varredura que acorda as contas com pedido vencido (a cada minuto) e o expurgo diário (03:20), um job por tenant
        // com o módulo marketplaces liberado.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Queue.ChannelQueueWakeRecurringJob>(BemAqui.Marketplaces.Application.Queue.ChannelQueueWakeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Queue.ChannelQueueWakeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Queue.ChannelQueuePurgeRecurringJob>(BemAqui.Marketplaces.Application.Queue.ChannelQueuePurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Queue.ChannelQueuePurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Importação diária de anúncios (MKT-00e1, 04:10): um job por tenant com o módulo marketplaces liberado; só enfileira o pedido de cada conta conectada.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Listings.ListingImportRecurringJob>(BemAqui.Marketplaces.Application.Listings.ListingImportRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Listings.ListingImportRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Varredura periódica de pedidos (MKT-00j1 revisão M6, a cada 30 minutos): um job por tenant; enfileira orders.sweep nas contas com "Importar pedidos" ligada.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Orders.OrdersSweepRecurringJob>(BemAqui.Marketplaces.Application.Orders.OrdersSweepRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Orders.OrdersSweepRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // MKT-00p2: emissão sem clique por consentimento da conta (a cada 10 minutos), um job por tenant ativo, fora do sandbox, com marketplaces e fiscal liberados.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceRecurringJob>(BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Orders.ChannelAutoInvoiceRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // MKT-00o: eliminação do dado do comprador, diária; a única que roda com o módulo desligado (ADR 0060 §1).
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Orders.BuyerDataPurgeRecurringJob>(BemAqui.Marketplaces.Application.Orders.BuyerDataPurgeRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Orders.BuyerDataPurgeRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // MKT-00m1: importação diária dos repasses (só enfileira payouts.import do dia anterior; a fila chama o canal).
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Payouts.PayoutImportRecurringJob>(BemAqui.Marketplaces.Application.Payouts.PayoutImportRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Payouts.PayoutImportRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Conferência do estoque publicado (MKT-00g2 CA 6, a cada 15 minutos): um job por tenant; enfileira stock.sweep nas contas com "Enviar estoque" ligada.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Stock.StockSweepRecurringJob>(BemAqui.Marketplaces.Application.Stock.StockSweepRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Stock.StockSweepRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Conferência do preço publicado (MKT-00h CA 11 e 15, a cada hora): um job por tenant; enfileira price.sweep nas contas com "Enviar preço" ligada.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Price.PriceSweepRecurringJob>(BemAqui.Marketplaces.Application.Price.PriceSweepRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Price.PriceSweepRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Conferência dos avisos perdidos (MKT-01b2, a cada 10 minutos): job de plataforma, uma conferência por aplicativo quando o intervalo do conector venceu.
        // Mesmo id do recorrente por tenant da MKT-01b: este registro o substitui.
        // MKT-06b (R-07, R-09): job de plataforma do cache de categorias dos canais (sem tenantId: não é de empresa nenhuma e não abre banco de empresa).
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Listings.ChannelCategoriesJob>(BemAqui.Marketplaces.Application.Listings.ChannelCategoriesJob.Id,
            j => j.ExecuteAsync(new BemAqui.Marketplaces.Application.Listings.ChannelCategoriesArgs(), CancellationToken.None),
            BemAqui.Marketplaces.Application.Listings.ChannelCategoriesJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Notices.AppMissedNoticesJob>(BemAqui.Marketplaces.Application.Notices.AppMissedNoticesJob.Id,
            j => j.ExecuteAsync(new BemAqui.Marketplaces.Application.Notices.AppMissedNoticesArgs(), CancellationToken.None),
            BemAqui.Marketplaces.Application.Notices.AppMissedNoticesJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });

        // Renovação do acesso às contas de canal (MKT-00b2 CA 9): a cada 10 minutos, um job por tenant com o módulo marketplaces liberado; e a saída da empresa
        // (CA 19), varredura diária da plataforma que enfileira um job por conta vencida, com o tenantId.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalRecurringJob>(BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Platform.Application.Marketplaces.MarketplaceExitSweepJob>(BemAqui.Platform.Application.Marketplaces.MarketplaceExitSweepJob.Id, j => j.ExecuteAsync(new BemAqui.Platform.Application.Marketplaces.MarketplaceExitSweepArgs(), CancellationToken.None),
            BemAqui.Platform.Application.Marketplaces.MarketplaceExitSweepJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Avisos dos canais (MKT-00c2): a entrega da caixa de entrada do catálogo às empresas a cada minuto (a rota também acorda o job) e o expurgo de hora em hora (minuto 50).
        // Com a recepção desligada a caixa fica vazia e a rodada não faz nada.
        recurring.AddOrUpdate<BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDeliveryJob>(BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDeliveryJob.Id,
            j => j.ExecuteAsync(new BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDeliveryArgs(), CancellationToken.None),
            BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDeliveryJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        recurring.AddOrUpdate<BemAqui.Platform.Application.Marketplaces.MarketplaceNoticePurgeJob>(BemAqui.Platform.Application.Marketplaces.MarketplaceNoticePurgeJob.Id,
            j => j.ExecuteAsync(new BemAqui.Platform.Application.Marketplaces.MarketplaceNoticePurgeArgs(), CancellationToken.None),
            BemAqui.Platform.Application.Marketplaces.MarketplaceNoticePurgeJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Ambientes de demonstração (DEMO-03): às 03:00, um ramo por vez, avança o modelo e restaura a vitrine. Desligado (padrão fora do SaaS), não faz nada.
        recurring.AddOrUpdate<BemAqui.DemoScripts.DemoNightlyJob>(BemAqui.DemoScripts.DemoNightlyJob.Id, j => j.ExecuteAsync(new BemAqui.DemoScripts.DemoNightlyArgs(), CancellationToken.None),
            BemAqui.DemoScripts.DemoNightlyJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // MKT-06g CA 9: o resumo diário de publicações aos Proprietários (e a retomada de lote parado).
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Listings.ListingBatchDigestRecurringJob>(BemAqui.Marketplaces.Application.Listings.ListingBatchDigestRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Listings.ListingBatchDigestRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        // Eventos urgentes da saúde (MKT-00d2): a cada 5 minutos, sino e e-mail agrupado, um job por tenant com o módulo liberado.
        recurring.AddOrUpdate<BemAqui.Marketplaces.Application.Health.UrgentEventRecurringJob>(BemAqui.Marketplaces.Application.Health.UrgentEventRecurringJob.Id, j => j.ExecuteAsync(CancellationToken.None),
            BemAqui.Marketplaces.Application.Health.UrgentEventRecurringJob.Cron, new RecurringJobOptions { TimeZone = BemAqui.BuildingBlocks.Time.BusinessTime.Zone });
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
