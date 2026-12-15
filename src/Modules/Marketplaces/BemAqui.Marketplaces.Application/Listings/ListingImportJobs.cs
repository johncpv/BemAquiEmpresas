using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Primeira importação (MKT-00e1 CA 3): quando a conta é conectada (<c>ChannelAccountConnected</c>), nasce o pedido <c>listings.import</c>. Só enfileira; quem chama o canal
/// é o executor da fila. Com o módulo desligado, a fila recusa (403) e nada nasce.
/// </summary>
public sealed class ListingImportConsumer(ISyncQueue queue) : IIntegrationEventConsumer<ChannelAccountConnected>
{
    public async Task HandleAsync(ChannelAccountConnected integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        await queue.EnqueueAsync(new SyncEnqueueRequest(integrationEvent.AccountId, ListingSyncKinds.Import, ListingSyncKinds.ImportKey, SyncRequestOrigin.System), cancellationToken);
    }
}

public sealed record ListingImportArgs;

/// <summary>Job por tenant da importação diária: para cada conta conectada com o canal liberado, enfileira o pedido de importação (um por conta). Confere o módulo no início (CA 1).</summary>
public sealed class ListingImportJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ListingImportJob> logger)
    : TenantJob<ListingImportArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ListingImportArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var db = services.GetRequiredService<IMarketplacesDb>();
        var resolver = services.GetRequiredService<ConnectorResolver>();
        var queue = services.GetRequiredService<ISyncQueue>();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status == ChannelAccountStatus.Connected).Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken);
        foreach (var account in accounts.Where(a => resolver.IsChannelReleased(a.Channel)))
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSyncKinds.Import, ListingSyncKinds.ImportKey, SyncRequestOrigin.System), cancellationToken);
        }

        // MKT-06d CA 11: a conferência diária da revisão do canal (aviso perdido) e das conferências sem resposta.
        await services.GetRequiredService<ListingPublishTracker>().DailyAsync(cancellationToken);
    }
}

/// <summary>Recorrente global diário (04:10 de São Paulo) da importação de anúncios: um job por tenant ativo com o módulo <c>marketplaces</c> liberado.</summary>
public sealed class ListingImportRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<ListingImportJob, ListingImportArgs>(directory, jobs)
{
    public const string Id = "marketplaces-listings-import";
    public const string Cron = "10 4 * * *";

    protected override string Queue => JobQueues.Channels;

    protected override ListingImportArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
