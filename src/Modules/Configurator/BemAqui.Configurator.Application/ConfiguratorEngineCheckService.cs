using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Conferência na troca de versão do motor (CFG-02c CA 13 a 15, M-7): roda os casos de teste das revisões liberadas vigentes do tenant e grava um relatório por
/// configurador. Não recalcula memorial gravado, não altera revisão e não bloqueia o deploy. A semântica de cada versão do motor é congelada; mudar o resultado
/// para as mesmas entradas sobe a versão, e é isto que a conferência acusa. Idempotente por tenant e versão (a marca "última versão conferida" fica no schema do módulo).
/// </summary>
public sealed class ConfiguratorEngineCheckService(
    IConfiguratorDb db, ConfiguratorTestCaseRunner runner, IUserDirectory users, INotificationService notifications, TimeProvider clock, ILogger<ConfiguratorEngineCheckService> logger)
{
    public const string NotificationType = "configurator.engine_check";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Confere o tenant inteiro. Sem <see cref="ConfiguratorEngineCheckArgs.Force"/>, termina sem fazer nada se a versão já foi conferida.</summary>
    public async Task<int> RunAsync(ConfiguratorEngineCheckArgs args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        var state = await db.EngineCheckStates.FirstOrDefaultAsync(cancellationToken);
        var from = state?.LastCheckedVersion ?? 0;
        if (!args.Force && from >= args.ToVersion)
        {
            return 0;
        }

        var released = await db.ConfiguratorRevisions.AsNoTracking()
            .Where(r => r.Status == RevisionStatus.Released && db.Configurators.Any(c => c.Id == r.ConfiguratorId && !c.IsDeleted))
            .ToListAsync(cancellationToken);
        var failedTotal = 0;
        foreach (var revision in released)
        {
            failedTotal += await CheckRevisionAsync(revision, from, args.ToVersion, cancellationToken) is { } check ? check.Failed : 0;
        }

        state ??= db.EngineCheckStates.Add(new EngineCheckState()).Entity;
        state.LastCheckedVersion = Math.Max(state.LastCheckedVersion, args.ToVersion);
        state.UpdatedAt = clock.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfiguratorRules.EngineCheckStateIndex))
        {
            // Outro job do mesmo tenant já gravou a marca: a versão está conferida.
            db.Entry(state).State = EntityState.Detached;
        }

        LogDone(logger, args.ToVersion, released.Count, failedTotal);
        return released.Count;
    }

    /// <summary>"Rodar de novo" (CA 15): confere a revisão liberada de um configurador e troca o relatório dela.</summary>
    public async Task<Result<EngineCheckView?>> RerunAsync(Guid configuratorId, CancellationToken cancellationToken = default)
    {
        var configurator = await db.Configurators.AsNoTracking().AnyAsync(c => c.Id == configuratorId, cancellationToken);
        var revision = configurator ? await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.ConfiguratorId == configuratorId && r.Status == RevisionStatus.Released, cancellationToken) : null;
        if (!configurator)
        {
            return ConfiguratorRules.NotFound();
        }

        if (revision is null)
        {
            return Error.NotFound("released_revision_not_found", "Este configurador não tem revisão liberada para conferir.");
        }

        var state = await db.EngineCheckStates.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var check = await CheckRevisionAsync(revision, state?.LastCheckedVersion ?? 0, EngineLimits.EngineVersion, cancellationToken);
        return check is null ? (EngineCheckView?)null : ToView(check, revision.Revision);
    }

    public async Task<Result<IReadOnlyList<EngineCheckView>>> ListAsync(Guid configuratorId, CancellationToken cancellationToken = default)
    {
        if (!await db.Configurators.AsNoTracking().AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var rows = await (from e in db.EngineChecks.AsNoTracking()
                          join r in db.ConfiguratorRevisions.AsNoTracking() on e.RevisionId equals r.Id
                          where e.ConfiguratorId == configuratorId
                          orderby e.RanAt descending
                          select new { Check = e, r.Revision }).Take(20).ToListAsync(cancellationToken);
        return rows.Select(x => ToView(x.Check, x.Revision)).ToList();
    }

    private async Task<EngineCheck?> CheckRevisionAsync(ConfiguratorRevision revision, int from, int to, CancellationToken cancellationToken)
    {
        var cases = revision.Definition.Scenarios.Where(s => s.IsTestCase).ToList();
        if (cases.Count == 0)
        {
            return null;
        }

        List<EngineCheckFailure> failures;
        try
        {
            var ran = await runner.RunAllAsync(revision, cases, cancellationToken);
            if (ran.IsFailure && ran.Error!.Code == EngineErrorCodes.CalculationBusy)
            {
                // Só a porta de cálculo cheia (ou o orçamento de tempo) adia: o Hangfire tenta de novo; a marca de versão só avança quando termina.
                throw new InvalidOperationException("A conferência dos casos de teste foi adiada: calculation_busy.");
            }

            // Qualquer outro erro (compilação, item desativado etc.) vira falha registrada desta revisão, com mensagem neutra, e o laço segue.
            failures = ran.IsFailure
                ? [new EngineCheckFailure(Guid.Empty, "Casos de teste", "A conferência não conseguiu calcular esta revisão. Abra o modelo e confira os itens e as regras.", 0, false)]
                : ran.Value.Where(v => !v.Passed)
                    .Select(v => new EngineCheckFailure(v.Scenario.Id ?? Guid.Empty, v.Scenario.Name, v.Message, v.Comparison?.DifferentRows ?? 0, v.Comparison is { ProductEqual: false })).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not InvalidOperationException)
        {
            ConfiguratorEngineCheckLog.Failed(logger, revision.Id, ex);
            failures = [new EngineCheckFailure(Guid.Empty, "Casos de teste", "A conferência não conseguiu calcular esta revisão. Abra o modelo e confira os itens e as regras.", 0, false)];
        }

        var check = await SaveCheckAsync(revision, from, to, cases.Count, failures, cancellationToken);
        if (check is not null && failures.Count > 0)
        {
            await WarnAsync(revision.ConfiguratorId, to, failures.Count, cancellationToken);
        }

        return check;
    }

    private async Task<EngineCheck?> SaveCheckAsync(ConfiguratorRevision revision, int from, int to, int total, List<EngineCheckFailure> failures, CancellationToken cancellationToken)
    {
        var existing = await db.EngineChecks.FirstOrDefaultAsync(e => e.RevisionId == revision.Id && e.ToVersion == to, cancellationToken);
        var check = existing ?? db.EngineChecks.Add(new EngineCheck { ConfiguratorId = revision.ConfiguratorId, RevisionId = revision.Id, ToVersion = to }).Entity;
        check.FromVersion = from;
        check.Failed = failures.Count;
        check.Passed = Math.Max(0, total - failures.Count);
        check.Summary = JsonSerializer.Serialize(failures, Json);
        check.RanAt = clock.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfiguratorRules.EngineCheckIndex))
        {
            // Outro job gravou a mesma conferência agora: já conferido, sem exceção.
            db.Entry(check).State = EntityState.Detached;
            return await db.EngineChecks.AsNoTracking().FirstOrDefaultAsync(e => e.RevisionId == revision.Id && e.ToVersion == to, cancellationToken);
        }

        return check;
    }

    private async Task WarnAsync(Guid configuratorId, int to, int failed, CancellationToken cancellationToken)
    {
        var title = failed == 1 ? "A conferência encontrou diferença em 1 caso de teste." : $"A conferência encontrou diferença em {failed} casos de teste.";
        foreach (var user in await users.UsersWithPermissionAsync("configurator.approve", cancellationToken))
        {
            await notifications.NotifyOnceAsync(user, NotificationType, title, $"/app/configurador/modelos/{configuratorId}", $"cfg-engine:{configuratorId:N}:{to}", cancellationToken);
        }
    }

    private static EngineCheckView ToView(EngineCheck check, int revision) =>
        new(check.Id, check.ConfiguratorId, check.RevisionId, revision, check.FromVersion, check.ToVersion, check.Passed, check.Failed, check.RanAt,
            JsonSerializer.Deserialize<List<EngineCheckFailure>>(check.Summary, Json) ?? []);

    private static void LogDone(ILogger logger, int version, int revisions, int failed) => ConfiguratorEngineCheckLog.Done(logger, version, revisions, failed);
}

internal static partial class ConfiguratorEngineCheckLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Conferência do motor v{Version}: {Revisions} revisão(ões) conferida(s), {Failed} caso(s) falhando.")]
    internal static partial void Done(ILogger logger, int version, int revisions, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conferência do motor: a revisão {RevisionId} não pôde ser calculada.")]
    internal static partial void Failed(ILogger logger, Guid revisionId, Exception exception);
}

/// <summary>
/// Job por tenant (ADR 0006): sempre com <c>tenantId</c>. Abre o escopo do tenant e confere de novo que o módulo <c>configurator</c> está liberado (pode ter sido
/// desligado entre o enfileiramento e a execução) antes de rodar os casos.
/// </summary>
public sealed class ConfiguratorEngineCheckJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ConfiguratorEngineCheckJob> logger)
    : TenantJob<ConfiguratorEngineCheckArgs>(directory, scopes, logger)
{
    public const string Module = "configurator";

    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ConfiguratorEngineCheckArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(Module) != true)
        {
            return;
        }

        await services.GetRequiredService<ConfiguratorEngineCheckService>().RunAsync(args, cancellationToken);
    }
}

/// <summary>
/// Recorrente global que enfileira <see cref="ConfiguratorEngineCheckJob"/> por tenant ativo com o módulo liberado e com a versão do motor ainda não conferida
/// (CA 13). Dispara na subida (depois do deploy) e todo dia de madrugada; sem mudança de versão, nenhum job é enfileirado.
/// </summary>
public sealed class ConfiguratorEngineCheckRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver, ITenantScopeFactory scopes)
    : GlobalRecurringJob<ConfiguratorEngineCheckJob, ConfiguratorEngineCheckArgs>(directory, jobs)
{
    public const string Id = "configurator-engine-check";
    public const string Cron = "20 4 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override ConfiguratorEngineCheckArgs ArgsFor(TenantInfo tenant) => new(EngineLimits.EngineVersion);

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        if ((await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConfiguratorEngineCheckJob.Module) != true)
        {
            return false;
        }

        await using var scope = await scopes.CreateScopeAsync(tenant, cancellationToken);
        var last = await scope.ServiceProvider.GetRequiredService<IConfiguratorDb>().EngineCheckStates.AsNoTracking().Select(s => (int?)s.LastCheckedVersion).FirstOrDefaultAsync(cancellationToken);
        return (last ?? 0) < EngineLimits.EngineVersion;
    }
}
