using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Finance.Application;

public sealed record OverdueNoticeArgs;

/// <summary>
/// Aviso dos títulos a receber que venceram ontem num tenant (FIN-06a CA 4) e, na mesma rotina diária, o aviso <c>receivable.overdue</c> dos títulos de aplicativo
/// (INT-10 CA 2); argumentos só de ids (o job recebe o <c>tenantId</c>).
/// </summary>
public sealed partial class OverdueReceivablesNoticeJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<OverdueReceivablesNoticeJob> logger)
    : TenantJob<OverdueNoticeArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, OverdueNoticeArgs args, CancellationToken cancellationToken)
    {
        // Independentes: a falha de um não segura o outro, e nenhuma falha esconde a outra (a primeira fica no log e as duas sobem juntas).
        var failures = new List<Exception>();
        try
        {
            await services.GetRequiredService<AgingService>().NotifyOverdueAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogInternalFailed(services.GetRequiredService<ILogger<OverdueReceivablesNoticeJob>>(), ex, tenant.Id);
            failures.Add(ex);
        }

        try
        {
            await services.GetRequiredService<PartnerReceivables.PartnerReceivableOverdueNotices>().RunAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add(ex);
        }

        if (failures.Count == 1)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        if (failures.Count > 1)
        {
            throw new AggregateException("Os dois avisos de títulos vencidos falharam.", failures);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Aviso interno de títulos vencidos falhou no tenant {TenantId}; segue o aviso dos aplicativos.")]
    private static partial void LogInternalFailed(ILogger logger, Exception exception, Guid tenantId);
}

/// <summary>Recorrente global diário (08:00 de São Paulo) que enfileira o aviso por tenant ativo.</summary>
public sealed class OverdueReceivablesRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<OverdueReceivablesNoticeJob, OverdueNoticeArgs>(directory, jobs)
{
    public const string Id = "finance-overdue-receivables";
    public const string Cron = "0 8 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override OverdueNoticeArgs ArgsFor(TenantInfo tenant) => new();
}
