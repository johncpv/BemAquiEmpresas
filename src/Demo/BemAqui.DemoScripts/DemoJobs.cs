using System.Linq.Expressions;
using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.Platform.Application.Demo;
using BemAqui.SharedKernel;
using Hangfire;
using Microsoft.Extensions.Options;

namespace BemAqui.DemoScripts;

/// <summary>Argumentos dos jobs do motor: sempre o tenant (regra dos jobs), mais quem pediu e o hash da senha quando o modelo nasce.</summary>
public sealed record DemoJobArgs(Guid TenantId, string RequestedBy, string? PasswordHash = null, bool Rebuild = false, string? Branch = null, string? Confirmation = null);

/// <summary>
/// <c>demo.model.build</c> (CA 7), disparado pelo CLI: o roteiro roda na API, que compõe todos os módulos. O <see cref="DemoJobArgs.TenantId"/> é
/// <see cref="Guid.Empty"/> só quando o modelo ainda não existe (o ramo vai em <see cref="DemoJobArgs.Branch"/>).
/// </summary>
public sealed class DemoModelBuildJob(DemoEngine engine) : PlatformJob<DemoJobArgs>
{
    [AutomaticRetry(Attempts = 0)]
    [Queue(JobQueues.Maintenance)]
    public override async Task ExecuteAsync(DemoJobArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        (await engine.BuildModelAsync(args.Branch!, args.PasswordHash, args.Rebuild, args.RequestedBy, cancellationToken)).ThrowIfFailure("demo model build");
    }
}

/// <summary><c>demo.model.advance(tenantId)</c> (CA 8).</summary>
public sealed class DemoModelAdvanceJob(DemoEngine engine) : PlatformJob<DemoJobArgs>
{
    [AutomaticRetry(Attempts = 2, DelaysInSeconds = [120, 600], OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    [Queue(JobQueues.Maintenance)]
    public override async Task ExecuteAsync(DemoJobArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        (await engine.AdvanceModelAsync(args.TenantId, args.RequestedBy, cancellationToken)).ThrowIfFailure("demo model advance");
    }
}

/// <summary><c>demo.showcase.restore(tenantId)</c> (CA 10 e 11): mais duas tentativas, com espera; até lá a vitrine fica em preparo.</summary>
public sealed class DemoShowcaseRestoreJob(DemoRestore restore) : PlatformJob<DemoJobArgs>
{
    [AutomaticRetry(Attempts = 2, DelaysInSeconds = [120, 600], OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    [Queue(JobQueues.Maintenance)]
    public override async Task ExecuteAsync(DemoJobArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = await restore.RestoreShowcaseAsync(args.TenantId, args.RequestedBy, cancellationToken);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error!.Message);
        }
    }
}

/// <summary>Recarga do laboratório (D10, CA 14): só a pedido (CLI ou super admin na Plataforma), com a chave digitada; sem nova tentativa automática.</summary>
public sealed class DemoLabReloadJob(DemoRestore restore) : PlatformJob<DemoJobArgs>
{
    [AutomaticRetry(Attempts = 0)]
    [Queue(JobQueues.Maintenance)]
    public override async Task ExecuteAsync(DemoJobArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = await restore.ReloadLabAsync(args.TenantId, args.Confirmation ?? string.Empty, args.RequestedBy, cancellationToken);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(result.Error!.Message);
        }
    }
}

/// <summary>
/// Madrugada (03:00, CA 13): <b>um ramo por vez</b>. Para cada ramo, avança o modelo e, na continuação, restaura a vitrine; o ramo seguinte só começa
/// quando o anterior termina (continuação do Hangfire). O laboratório não é tocado (CA 14). Desligado, não faz nada.
/// </summary>
public sealed class DemoNightlyJob(IDemoCatalog catalog, IBackgroundJobClient jobs, IOptions<DemoOptions> options) : PlatformJob<DemoNightlyArgs>
{
    public const string Id = "demo-nightly";
    public const string Cron = "0 3 * * *";

    [AutomaticRetry(Attempts = 0)]
    [Queue(JobQueues.Maintenance)]
    public override async Task ExecuteAsync(DemoNightlyArgs args, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        var tenants = await catalog.DemoTenantsAsync(cancellationToken);
        string? previous = null;
        foreach (var branch in DemoTenants.Branches)
        {
            var model = tenants.FirstOrDefault(t => t.DemoBranch == branch && t.DemoRole == DemoRole.Model);
            if (model is null)
            {
                continue;
            }

            var advance = new DemoJobArgs(model.Id, "job");
            Expression<Func<DemoModelAdvanceJob, Task>> advanceCall = j => j.ExecuteAsync(advance, CancellationToken.None);
            previous = previous is null
                ? jobs.Enqueue(advanceCall)
                : jobs.ContinueJobWith(previous, advanceCall, new Hangfire.States.EnqueuedState(JobQueues.Maintenance), JobContinuationOptions.OnAnyFinishedState);
            if (tenants.FirstOrDefault(t => t.DemoBranch == branch && t.DemoRole == DemoRole.Showcase) is { } showcase)
            {
                var restore = new DemoJobArgs(showcase.Id, "job");
                Expression<Func<DemoShowcaseRestoreJob, Task>> restoreCall = j => j.ExecuteAsync(restore, CancellationToken.None);
                previous = jobs.ContinueJobWith(previous, restoreCall, new Hangfire.States.EnqueuedState(JobQueues.Maintenance), JobContinuationOptions.OnlyOnSucceededState);
            }
        }
    }
}

/// <summary>Sem argumento: a madrugada percorre os ramos (cada job filho leva o tenantId).</summary>
public sealed record DemoNightlyArgs;
