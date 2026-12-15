using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Stock;

public sealed record StockSweepArgs;

/// <summary>
/// Conferência periódica do estoque por tenant (MKT-00g2 CA 9): confere de novo o módulo e, para cada conta "Conectada", com o canal liberado e "Enviar estoque"
/// ligada, enfileira <c>stock.sweep</c> (junta com a que já estiver na fila). Só enfileira; a fila faz o resto em janelas, com lote, tempo e rodízio entre contas.
/// </summary>
public sealed class StockSweepJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<StockSweepJob> logger)
    : TenantJob<StockSweepArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, StockSweepArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var db = services.GetRequiredService<IMarketplacesDb>();
        var resolver = services.GetRequiredService<ConnectorResolver>();
        var signals = services.GetRequiredService<StockSignals>();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status == ChannelAccountStatus.Connected && a.PublishStockEnabled)
            .Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken);
        foreach (var account in accounts.Where(a => resolver.IsChannelReleased(a.Channel)))
        {
            await signals.EnqueueSweepAsync(account.Id, StockCauses.Sweep, cancellationToken);
        }
    }
}

/// <summary>Recorrente global (a cada 15 minutos) da conferência do estoque: um job por tenant ativo com o módulo <c>marketplaces</c> liberado, com o id do tenant.</summary>
public sealed class StockSweepRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<StockSweepJob, StockSweepArgs>(directory, jobs)
{
    public const string Id = "marketplaces-stock-sweep";
    public const string Cron = "*/15 * * * *";

    protected override string Queue => JobQueues.Channels;

    protected override StockSweepArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
