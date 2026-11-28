using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Parties.Application;

public sealed record IdentityChallengePurgeArgs;

/// <summary>Expurgo dos códigos de identidade de um tenant (INT-04, revisão de segurança): vencidos ou encerrados há mais de 24 h.</summary>
public sealed partial class IdentityChallengePurgeJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<IdentityChallengePurgeJob> logger)
    : TenantJob<IdentityChallengePurgeArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, IdentityChallengePurgeArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(tenant);
        var deleted = await IdentityChallengeService.PurgeAsync(services.GetRequiredService<IPartiesDb>(), services.GetRequiredService<TimeProvider>().GetUtcNow(), cancellationToken);
        LogPurged(logger, deleted, tenant.Key);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Expurgo dos códigos de identidade: {Deleted} desafios apagados no tenant {Tenant}.")]
    private static partial void LogPurged(ILogger logger, int deleted, string tenant);
}

/// <summary>Recorrente global de hora em hora que enfileira o expurgo por tenant ativo.</summary>
public sealed class IdentityChallengePurgeRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<IdentityChallengePurgeJob, IdentityChallengePurgeArgs>(directory, jobs)
{
    public const string Id = "identity-challenges-purge";
    public const string Cron = "25 * * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override IdentityChallengePurgeArgs ArgsFor(TenantInfo tenant) => new();
}
