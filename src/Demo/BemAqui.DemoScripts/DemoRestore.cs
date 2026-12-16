using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Application;
using BemAqui.Platform.Application.Demo;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.DemoScripts;

/// <summary>
/// Volta diária da vitrine e recarga do laboratório (DEMO-03 CA 10 a 12 e 14): marca "em preparo" (a API responde 503 <c>demo_preparing</c>), copia o banco do
/// modelo (<c>CREATE DATABASE … TEMPLATE</c>), abre o dia de hoje pelo roteiro, roda a fumaça e só então reativa. Falhou, fica em preparo e sai alerta; o job
/// tenta de novo. Cada etapa vai para o <see cref="DemoRun"/>. A cópia nasce ao lado e só troca de nome no fim (M2): falhou antes, o banco atual fica intacto.
/// </summary>
public sealed class DemoRestore(IDemoCatalog catalog, IDemoDatabaseAdmin databases, IDemoBranchLock locks, ITenantResolver resolver, DemoEngine engine,
    IAlertSink alerts, IOptions<DemoOptions> options, TimeProvider clock, Microsoft.Extensions.Logging.ILogger<DemoRestore> logger)
{
    public const string LabReviewCode = "demo_lab_review";

    /// <summary>Restaura a vitrine (job da madrugada ou "Restaurar a vitrine agora").</summary>
    public Task<Result> RestoreShowcaseAsync(Guid tenantId, string requestedBy, CancellationToken cancellationToken = default) =>
        RunAsync(tenantId, DemoRole.Showcase, null, requestedBy, cancellationToken);

    /// <summary>
    /// Recarrega o laboratório do modelo (D10): só a pedido, com a chave digitada; guarda antes uma cópia do banco atual (<c>_antes</c>), porque o laboratório
    /// tem dado que alguém escolheu guardar.
    /// </summary>
    public Task<Result> ReloadLabAsync(Guid tenantId, string confirmationKey, string requestedBy, CancellationToken cancellationToken = default) =>
        RunAsync(tenantId, DemoRole.Lab, confirmationKey, requestedBy, cancellationToken);

    private async Task<Result> RunAsync(Guid tenantId, DemoRole role, string? confirmationKey, string requestedBy, CancellationToken cancellationToken)
    {
        var tenant = await catalog.FindDemoAsync(tenantId, cancellationToken);
        if (tenant is null || tenant.DemoRole != role)
        {
            return Error.Forbidden("demo_only", role == DemoRole.Lab ? "Só o laboratório de demonstração é recarregado." : "Só a vitrine de demonstração é restaurada.");
        }

        if (DemoActions.Unavailable(options.Value, databases) is { } unavailable)
        {
            return unavailable; // B8
        }

        // M1: a trava do ramo fica segura até a reativação.
        await using var held = await locks.AcquireAsync(catalog, tenant.DemoBranch!, clock, cancellationToken);
        return held is null ? DemoActions.Busy() : await RunCoreAsync(tenantId, role, confirmationKey, requestedBy, cancellationToken);
    }

    /// <summary>A restauração com a trava do ramo já segura (pela entrada pública ou pela madrugada).</summary>
    internal async Task<Result> RunCoreAsync(Guid tenantId, DemoRole role, string? confirmationKey, string requestedBy, CancellationToken cancellationToken)
    {
        var tenant = await catalog.FindDemoAsync(tenantId, cancellationToken);
        if (tenant is null || tenant.DemoRole != role)
        {
            return Error.Forbidden("demo_only", role == DemoRole.Lab ? "Só o laboratório de demonstração é recarregado." : "Só a vitrine de demonstração é restaurada.");
        }

        if (role == DemoRole.Lab && !string.Equals(confirmationKey?.Trim(), tenant.Key, StringComparison.Ordinal))
        {
            return Error.Validation("demo_confirmation", "Digite a chave da empresa (" + tenant.Key + ") para confirmar.");
        }

        // M2: recarga que falhou deixou o laboratório de antes só na cópia _antes; outra recarga em cima dela a apagaria. Recarga que falha nunca reativa,
        // então "em preparo" é o sinal da falha; quem opera confere pelo runbook e reativa. Recarga ainda em andamento também recusa.
        if (role == DemoRole.Lab && (tenant.Status == TenantLifecycle.Provisioning
            || await catalog.LastRunAsync(tenant.Id, DemoRunKind.LabReload, cancellationToken) is { Status: DemoRunStatus.Running } last
                && !last.IsOrphan(clock.GetUtcNow())))
        {
            return Error.Conflict(LabReviewCode, "A última recarga deste laboratório não terminou bem: o laboratório anterior está na cópia _antes. Confira pelo runbook antes de recarregar de novo.");
        }

        var model = await catalog.FindDemoAsync(DemoTenants.KeyFor(DemoRole.Model, tenant.DemoBranch!), cancellationToken);
        var state = model is null ? null : await catalog.ModelAsync(model.Id, cancellationToken);
        if (model is null || state?.LastDay is null || engine.ScriptFor(tenant.DemoBranch) is not { } script)
        {
            return Error.Conflict("demo_model_missing", "O modelo do ramo ainda não foi gerado: rode demo model build --branch " + tenant.DemoBranch + ".");
        }

        var run = new DemoRun { TenantId = tenant.Id, Kind = role == DemoRole.Lab ? DemoRunKind.LabReload : DemoRunKind.ShowcaseRestore, RequestedBy = requestedBy, StartedAt = clock.GetUtcNow() };
        catalog.Add(run);
        var step = "preparo";
        try
        {
            await StepAsync(run, step, () =>
            {
                tenant.BeginDemoPreparation();
                return Task.CompletedTask;
            }, cancellationToken);
            resolver.Invalidate();

            // M2: a cópia nasce como _novo e só então troca de nome; no laboratório o banco atual vira _antes (CA 14), na vitrine é apagado no fim.
            var target = catalog.DatabaseOf(tenant);
            step = "cópia do modelo";
            await StepAsync(run, step, () => databases.CloneAsync(catalog.DatabaseOf(model), target, keepPrevious: role == DemoRole.Lab, cancellationToken), cancellationToken);

            step = "dia de hoje";
            await StepAsync(run, step, () => engine.InFrameAsync(tenant, clock.GetUtcNow(), async scope =>
            {
                var users = await scope.GetRequiredService<DemoUsers>().MapAsync(script.Users.Select(u => u.Email.ToLowerInvariant()), cancellationToken);
                await script.OpenTodayAsync(DemoEngine.NewDay(scope, tenant, script, engine.Today(), false, users), cancellationToken);
                return true;
            }, cancellationToken), cancellationToken);

            step = "fumaça";
            var ready = await engine.InFrameAsync(tenant, clock.GetUtcNow(), scope => scope.GetRequiredService<DemoUsers>().OwnerReadyAsync(cancellationToken), cancellationToken);
            if (!ready)
            {
                throw new InvalidOperationException("O dono não entra na empresa restaurada.");
            }

            step = "reativação";
            await StepAsync(run, step, () =>
            {
                tenant.Activate();
                run.Succeed(clock.GetUtcNow());
                return Task.CompletedTask;
            }, cancellationToken);
            resolver.Invalidate();
            return Result.Success();
        }
        catch (Exception ex) when (ex is OperationCanceledException)
        {
            // 16/12/2026: cancelada também fecha o registro (antes ficava "em andamento"); a vitrine fica em preparo como numa falha.
            run.Fail(clock.GetUtcNow(), step + ": " + DemoRun.InterruptedMessage);
            await DemoEngine.TrySaveAsync(catalog, logger, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            // CA 11: continua em preparo (nunca reativa sem a fumaça) e avisa a plataforma com a etapa.
            run.Fail(clock.GetUtcNow(), step + ": " + ex.Message);
            await catalog.SaveAsync(CancellationToken.None);
            await alerts.RaiseAsync(new Alert(AlertKinds.Demo, tenant.Key, "Demonstração: falha em " + step, ex.Message), CancellationToken.None);
            throw;
        }
    }

    private async Task StepAsync(DemoRun run, string name, Func<Task> work, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        await work();
        run.Step(name, started, clock.GetUtcNow(), "ok");
        await catalog.SaveAsync(cancellationToken);
    }
}
