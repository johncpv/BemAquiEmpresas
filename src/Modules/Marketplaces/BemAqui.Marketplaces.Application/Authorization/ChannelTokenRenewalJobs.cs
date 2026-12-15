using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Authorization;

public sealed record ChannelTokenRenewalArgs;

/// <summary>
/// Renovação do acesso às contas de um tenant (MKT-00b2 CA 9): confere o módulo no início (enfileirado e depois desligado, sai sem decifrar token, CA 1) e chama
/// <see cref="ChannelTokenRenewal.RenewDueAsync"/>.
/// </summary>
public sealed class ChannelTokenRenewalJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ChannelTokenRenewalJob> logger)
    : TenantJob<ChannelTokenRenewalArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ChannelTokenRenewalArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        await services.GetRequiredService<ChannelTokenRenewal>().RenewDueAsync(cancellationToken);
    }
}

/// <summary>Recorrente global (a cada 10 minutos) que enfileira o <see cref="ChannelTokenRenewalJob"/> por tenant ativo com o módulo <c>marketplaces</c> liberado.</summary>
public sealed class ChannelTokenRenewalRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<ChannelTokenRenewalJob, ChannelTokenRenewalArgs>(directory, jobs)
{
    public const string Id = "marketplaces-token-renewal";
    public const string Cron = "*/10 * * * *";

    protected override string Queue => JobQueues.Channels;

    protected override ChannelTokenRenewalArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
