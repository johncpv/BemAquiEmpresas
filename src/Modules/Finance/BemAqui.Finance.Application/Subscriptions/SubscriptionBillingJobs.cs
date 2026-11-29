using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Finance.Contracts;
using Hangfire;
using Hangfire.States;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Finance.Application;

/// <summary>Argumentos dos jobs da cobrança da assinatura: só o id (ADR 0006).</summary>
public sealed record SubscriptionInvoiceJobArgs(Guid InvoiceId);

public sealed record SubscriptionBillingArgs;

/// <summary>Reenvio e consulta da emissão (REC-01b CA 8), depois do commit e sempre com o <c>tenantId</c>.</summary>
public interface ISubscriptionBillingJobs
{
    Task ScheduleAsync(Guid invoiceId, TimeSpan delay, CancellationToken cancellationToken = default);

    /// <summary>
    /// Emissão já, sem esperar o commit (consumidor do <c>SubscriptionInvoiceIssued</c>): o título já está gravado pela transação do job diário, e o job
    /// relê tudo e é idempotente, então uma reentrega do evento não emite outro boleto.
    /// </summary>
    Task EnqueueNowAsync(Guid invoiceId, CancellationToken cancellationToken = default);
}

public sealed partial class HangfireSubscriptionBillingJobs(IAfterCommit afterCommit, TenantContextHolder tenant, IServiceProvider services, ILogger<HangfireSubscriptionBillingJobs> logger)
    : ISubscriptionBillingJobs
{
    public Task EnqueueNowAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        if (tenant.Tenant is not { } info || services.GetService<IBackgroundJobClient>() is not { } jobs)
        {
            LogNoJobs(logger, invoiceId);
            return Task.CompletedTask;
        }

        var tenantId = info.Id;
        var args = new SubscriptionInvoiceJobArgs(invoiceId);
        jobs.Create<SubscriptionInvoiceBillingJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), new EnqueuedState(JobQueues.Default));
        return Task.CompletedTask;
    }

    public Task ScheduleAsync(Guid invoiceId, TimeSpan delay, CancellationToken cancellationToken = default)
    {
        if (tenant.Tenant is not { } info || services.GetService<IBackgroundJobClient>() is not { } jobs)
        {
            LogNoJobs(logger, invoiceId);
            return Task.CompletedTask;
        }

        var tenantId = info.Id;
        var args = new SubscriptionInvoiceJobArgs(invoiceId);
        return afterCommit.RunAsync(ct =>
        {
            // Revisão da REC-01b (B3): a falha ao enfileirar não fica só no aviso genérico do AfterCommit. Vai ao log como erro e a cobrança, parada sem job,
            // é retomada pela rodada diária (SubscriptionInvoiceService.ResumeStalledAsync).
            try
            {
                jobs.Create<SubscriptionInvoiceBillingJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), new ScheduledState(delay));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogScheduleFailed(logger, ex, invoiceId);
            }

            return Task.CompletedTask;
        }, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reenvio da cobrança da assinatura {InvoiceId} não agendado: processo sem Hangfire ou fora de um tenant.")]
    private static partial void LogNoJobs(ILogger logger, Guid invoiceId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Reenvio da cobrança da assinatura {InvoiceId} não entrou na fila do Hangfire; a rodada diária retoma a emissão.")]
    private static partial void LogScheduleFailed(ILogger logger, Exception exception, Guid invoiceId);
}

/// <summary>Nova tentativa ou consulta da emissão de uma cobrança (CA 8).</summary>
public sealed class SubscriptionInvoiceBillingJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<SubscriptionInvoiceBillingJob> logger)
    : TenantJob<SubscriptionInvoiceJobArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, SubscriptionInvoiceJobArgs args, CancellationToken cancellationToken) =>
        services.GetRequiredService<SubscriptionBillingService>().BillAsync(args.InvoiceId, manual: false, cancellationToken);
}

/// <summary>Geração das cobranças das assinaturas de um tenant (CA 1): o que já venceu a antecedência e ainda não tem linha.</summary>
public sealed class GenerateSubscriptionInvoicesJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<GenerateSubscriptionInvoicesJob> logger)
    : TenantJob<SubscriptionBillingArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, SubscriptionBillingArgs args, CancellationToken cancellationToken) =>
        services.GetRequiredService<SubscriptionInvoiceService>().GenerateAsync(cancellationToken);
}

/// <summary>Recorrente global diário (06:00 de São Paulo) que enfileira a geração por tenant ativo (CA 1).</summary>
public sealed class SubscriptionBillingRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<GenerateSubscriptionInvoicesJob, SubscriptionBillingArgs>(directory, jobs)
{
    public const string Id = "finance-subscription-billing";
    public const string Cron = "0 6 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override SubscriptionBillingArgs ArgsFor(TenantInfo tenant) => new();
}

/// <summary>
/// Reações do Finance à cobrança da assinatura (CA 7): o título gerado enfileira a emissão do boleto num job (fora da transação do título e da do outbox,
/// porque a BNK-01b abre a sua); o boleto emitido pelo banco marca a cobrança como <c>Billed</c>. Idempotentes: reentrega não emite outro boleto (o título
/// já tem o boleto em andamento).
/// </summary>
public sealed class SubscriptionBillingConsumer(SubscriptionBillingService billing, ISubscriptionBillingJobs jobs)
    : IIntegrationEventConsumer<SubscriptionInvoiceIssued>, IIntegrationEventConsumer<BillingSlipIssued>
{
    public Task HandleAsync(SubscriptionInvoiceIssued integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return jobs.EnqueueNowAsync(integrationEvent.InvoiceId, cancellationToken);
    }

    public Task HandleAsync(BillingSlipIssued integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return billing.MarkBilledAsync(integrationEvent.ReceivableId, cancellationToken);
    }
}
