using System.Linq.Expressions;
using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.Platform.Application.Demo;
using BemAqui.SharedKernel;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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
/// Madrugada (03:00, CA 13): <b>um job só</b>, que percorre os ramos em sequência (M3 da revisão do #484: a corrente de continuações parava no primeiro ramo que
/// falhava). Em cada ramo, com a trava do ramo segura (M1), avança o modelo e restaura a vitrine; falha num ramo vira alerta na Saúde da Plataforma e o
/// ramo seguinte roda. A vitrine que falhou ganha uma nova tentativa em 10 minutos (o job da restauração ainda tenta mais duas vezes). O laboratório não é
/// tocado (CA 14). Desligado, não faz nada.
/// </summary>
public sealed partial class DemoNightlyJob(IDemoCatalog catalog, IDemoBranchLock locks, IServiceScopeFactory scopes, IBackgroundJobClient jobs, IAlertSink alerts,
    IOptions<DemoOptions> options, TimeProvider clock, ILogger<DemoNightlyJob> logger) : PlatformJob<DemoNightlyArgs>
{
    public const string Id = "demo-nightly";
    public const string Cron = "0 3 * * *";

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(10);

    [AutomaticRetry(Attempts = 0)]
    [Queue(JobQueues.Maintenance)]
    public override async Task ExecuteAsync(DemoNightlyArgs args, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        var tenants = await catalog.DemoTenantsAsync(cancellationToken);
        foreach (var branch in DemoTenants.Branches)
        {
            var model = tenants.FirstOrDefault(t => t.DemoBranch == branch && t.DemoRole == DemoRole.Model);
            if (model is null)
            {
                continue;
            }

            var showcase = tenants.FirstOrDefault(t => t.DemoBranch == branch && t.DemoRole == DemoRole.Showcase);
            await using var held = await locks.AcquireAsync(catalog, branch, clock, cancellationToken);
            if (held is null)
            {
                await AlertAsync(model.Key, "Demonstração: madrugada pulou o ramo " + branch, DemoActions.BusyMessage);
                continue;
            }

            // Escopo novo por etapa: o que ficou rastreado de uma etapa que falhou não vai para a seguinte.
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var advanced = await scope.ServiceProvider.GetRequiredService<DemoEngine>().AdvanceCoreAsync(model.Id, "job", cancellationToken);
                if (advanced.IsFailure)
                {
                    await AlertAsync(model.Key, "Demonstração: falha ao avançar o modelo " + model.Key, advanced.Error!.Message);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogBranchFailed(logger, branch, "avanço", ex);
                await AlertAsync(model.Key, "Demonstração: falha ao avançar o modelo " + model.Key, ex.Message);
            }

            if (showcase is null)
            {
                continue;
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var restored = await scope.ServiceProvider.GetRequiredService<DemoRestore>().RunCoreAsync(showcase.Id, DemoRole.Showcase, null, "job", cancellationToken);
                if (restored.IsFailure)
                {
                    await AlertAsync(showcase.Key, "Demonstração: vitrine " + showcase.Key + " não restaurada", restored.Error!.Message);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A restauração já registrou a etapa e o alerta; a vitrine fica em preparo até a nova tentativa.
                LogBranchFailed(logger, branch, "restauração", ex);
                var retry = new DemoJobArgs(showcase.Id, "job");
                Expression<Func<DemoShowcaseRestoreJob, Task>> call = j => j.ExecuteAsync(retry, CancellationToken.None);
                jobs.Schedule(call, RetryDelay);
            }
        }
    }

    private Task AlertAsync(string key, string title, string detail) => alerts.RaiseAsync(new Alert(AlertKinds.Demo, key, title, detail), CancellationToken.None);

    [LoggerMessage(Level = LogLevel.Error, Message = "Madrugada da demonstração: falha no ramo {Branch} ({Stage})")]
    private static partial void LogBranchFailed(ILogger logger, string branch, string stage, Exception exception);
}

/// <summary>Sem argumento: a madrugada percorre os ramos (cada job filho leva o tenantId).</summary>
public sealed record DemoNightlyArgs;
