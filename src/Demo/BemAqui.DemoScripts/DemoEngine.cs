using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Identity.Application;
using BemAqui.Platform.Application.Demo;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.DemoScripts;

/// <summary>
/// Motor dos roteiros (DEMO-03 CA 2 a 8): gera e avança o tenant-modelo de um ramo, um dia por vez, cada dia num escopo novo do tenant e dentro do quadro do
/// <see cref="ScriptScope"/> (relógio do dia e ator). Só toca tenant de demonstração de papel Modelo: o <see cref="IDemoCatalog"/> nem devolve outro tipo, e o
/// papel é conferido de novo antes de abrir qualquer escopo (CA 5).
/// </summary>
public sealed partial class DemoEngine(
    IDemoCatalog catalog,
    IDemoDatabaseAdmin databases,
    IDemoBranchLock locks,
    ITenantScopeFactory scopes,
    ITenantResolver resolver,
    IEnumerable<IDemoScript> scripts,
    IServiceProvider services,
    IOptions<DemoOptions> options,
    TimeProvider clock,
    ILogger<DemoEngine> logger)
{
    /// <summary>História máxima antes de refazer o modelo do zero (CA 8).</summary>
    public const int MaxHistoryDays = 120;

    public const int MaxOutboxRounds = 200;

    public IDemoScript? ScriptFor(string? branch) => scripts.FirstOrDefault(s => s.Branch == branch);

    /// <summary>
    /// <c>demo model build</c> (CA 7): provisiona o modelo se faltar, semeia e roda os dias até ontem. <paramref name="rebuild"/> apaga o modelo e refaz.
    /// <paramref name="passwordHash"/> é o hash da senha comum (o CLI faz); sem ele, reaproveita o do modelo anterior.
    /// </summary>
    public async Task<Result<DemoModel>> BuildModelAsync(string branch, string? passwordHash, bool rebuild, string requestedBy, CancellationToken cancellationToken = default)
    {
        if (DemoActions.Unavailable(options.Value, databases) is { } unavailable)
        {
            return unavailable;
        }

        if (ScriptFor(branch) is null)
        {
            return Error.Validation("demo_branch", "Ramo sem roteiro: " + branch + ".");
        }

        // M1: gerar, avançar, restaurar e recarregar nunca rodam juntos no mesmo ramo.
        await using var held = await locks.AcquireAsync(catalog, branch, clock, cancellationToken);
        return held is null ? DemoActions.Busy() : await BuildCoreAsync(branch, passwordHash, rebuild, requestedBy, cancellationToken);
    }

    /// <summary>A geração com a trava do ramo já segura (pela entrada pública ou pela madrugada).</summary>
    internal async Task<Result<DemoModel>> BuildCoreAsync(string branch, string? passwordHash, bool rebuild, string requestedBy, CancellationToken cancellationToken)
    {
        if (ScriptFor(branch) is not { } script)
        {
            return Error.Validation("demo_branch", "Ramo sem roteiro: " + branch + ".");
        }

        var tenant = await catalog.FindDemoAsync(DemoTenants.KeyFor(DemoRole.Model, branch), cancellationToken);
        var model = tenant is null ? null : await catalog.ModelAsync(tenant.Id, cancellationToken);
        if (tenant is not null && model is not null && (rebuild || NeedsRebuild(model, script, Today().AddDays(-1))))
        {
            // B7: sem a senha (a nova ou a do dono atual), o modelo não é apagado: refazer sem ela deixaria o ramo sem modelo.
            passwordHash ??= await OwnerHashAsync(tenant, cancellationToken);
            if (string.IsNullOrEmpty(passwordHash))
            {
                return Error.Validation("demo_password", "O dono do modelo está sem senha: refaça com BQ_DEMO_PASSWORD ou --password-file. O modelo atual não foi apagado.");
            }

            await DropModelAsync(tenant, cancellationToken);
            tenant = null;
        }

        if (string.IsNullOrEmpty(passwordHash) && (tenant is null || model?.LastDay is null))
        {
            return Error.Validation("demo_password", "Informe a senha das demonstrações (BQ_DEMO_PASSWORD ou --password-file).");
        }

        if (tenant is null)
        {
            var provisioning = services.GetRequiredService<ProvisioningService>();
            var result = await provisioning.ProvisionAsync(
                new ProvisionRequest(string.Empty, script.CompanyName, null, string.Empty, DemoTenants.OwnerEmail, null, DemoRole: DemoRole.Model, DemoBranch: branch,
                    TradeName: script.CompanyName),
                cancellationToken);
            if (!result.Success)
            {
                return Error.Conflict("demo_provision_failed", result.Error ?? "Falha ao provisionar o modelo.");
            }

            tenant = await catalog.FindDemoAsync(DemoTenants.KeyFor(DemoRole.Model, branch), cancellationToken);
        }

        if (tenant is not { DemoRole: DemoRole.Model })
        {
            return Error.Forbidden("demo_only", "O motor de roteiros só roda no tenant-modelo de demonstração.");
        }

        if (SchemaProblem(tenant) is { } schemaProblem)
        {
            return schemaProblem;
        }

        model = await catalog.ModelAsync(tenant.Id, cancellationToken);
        if (model is null)
        {
            model = new DemoModel { TenantId = tenant.Id, Branch = branch, ScriptVersion = script.Version, UpdatedAt = clock.GetUtcNow() };
            catalog.Add(model);
            await catalog.SaveAsync(cancellationToken);
        }

        return await RunDaysAsync(tenant, model, script, passwordHash, DemoRunKind.ModelBuild, requestedBy, cancellationToken);
    }

    /// <summary>
    /// <c>demo.model.advance(tenantId)</c> às 03:00 (CA 8): roda os dias que faltam até ontem; versão nova do roteiro ou história acima de 120 dias, refaz.
    /// </summary>
    public async Task<Result<DemoModel>> AdvanceModelAsync(Guid tenantId, string requestedBy, CancellationToken cancellationToken = default)
    {
        var tenant = await catalog.FindDemoAsync(tenantId, cancellationToken);
        if (tenant is not { DemoRole: DemoRole.Model } || !options.Value.Enabled)
        {
            return Error.Forbidden("demo_only", "O motor de roteiros só roda no tenant-modelo de demonstração.");
        }

        if (DemoActions.Unavailable(options.Value, databases) is { } unavailable)
        {
            return unavailable;
        }

        await using var held = await locks.AcquireAsync(catalog, tenant.DemoBranch!, clock, cancellationToken);
        return held is null ? DemoActions.Busy() : await AdvanceCoreAsync(tenantId, requestedBy, cancellationToken);
    }

    /// <summary>O avanço com a trava do ramo já segura.</summary>
    internal async Task<Result<DemoModel>> AdvanceCoreAsync(Guid tenantId, string requestedBy, CancellationToken cancellationToken)
    {
        var tenant = await catalog.FindDemoAsync(tenantId, cancellationToken);
        if (tenant is not { DemoRole: DemoRole.Model })
        {
            return Error.Forbidden("demo_only", "O motor de roteiros só roda no tenant-modelo de demonstração.");
        }

        var model = await catalog.ModelAsync(tenant.Id, cancellationToken);
        if (ScriptFor(tenant.DemoBranch) is not { } script || model is null)
        {
            return Error.Conflict("demo_model_missing", "Modelo sem roteiro ou nunca gerado: rode demo model build.");
        }

        if (NeedsRebuild(model, script, Today().AddDays(-1)))
        {
            return await BuildCoreAsync(script.Branch, null, rebuild: true, requestedBy, cancellationToken);
        }

        return await RunDaysAsync(tenant, model, script, null, DemoRunKind.ModelAdvance, requestedBy, cancellationToken);
    }

    /// <summary>
    /// Falha cedo (15/12): o roteiro não roda em modelo com o provisionamento pela metade ou com o banco atrás deste build (antes, a falha vinha tarde e sem
    /// pista: "42703: column u.professional_register does not exist"). Sem <see cref="ITenantSchemaVersion"/> registrado (testes sem o Host), não confere.
    /// </summary>
    internal Error? SchemaProblem(Tenant tenant)
    {
        if (tenant.Status != TenantLifecycle.Active)
        {
            return Error.Conflict("demo_model_not_ready", "O modelo " + tenant.Key + " não está ativo (situação: " + tenant.Status + "). Conclua o provisionamento com: tenant provision --key "
                + tenant.Key + " --resume.");
        }

        var expected = services.GetService<ITenantSchemaVersion>()?.Expected;
        return expected is not null && string.CompareOrdinal(tenant.SchemaVersion ?? string.Empty, expected) < 0
            ? Error.Conflict("demo_schema_outdated", "O banco do modelo " + tenant.Key + " está na migration " + (tenant.SchemaVersion ?? "(nenhuma)") + " e este build espera a " + expected
                + ". Conclua as migrations (tenant provision --key " + tenant.Key + " --resume, ou migrate) antes de gerar o modelo.")
            : null;
    }

    /// <summary>Hoje no fuso de negócio (o dia que a vitrine abre).</summary>
    public DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), BusinessTime.Zone).DateTime);

    internal static bool NeedsRebuild(DemoModel model, IDemoScript script, DateOnly? yesterday = null) =>
        model.LastDay is not null && (model.ScriptVersion != script.Version
            || (yesterday is { } y && model.FirstDay is { } first && y.DayNumber - first.DayNumber + 1 > MaxHistoryDays));

    /// <summary>Abre o escopo do tenant e o quadro do roteiro num instante; usado pelo motor e pela restauração (<c>OpenTodayAsync</c>).</summary>
    internal async Task<T> InFrameAsync<T>(Tenant tenant, DateTimeOffset start, Func<IServiceProvider, Task<T>> work, CancellationToken cancellationToken)
    {
        if (!tenant.IsDemo)
        {
            throw new InvalidOperationException("Só tenant de demonstração.");
        }

        var info = new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Active);
        // Deadlock de 16/12/2026: o dispatcher em segundo plano da API entregava o outbox do modelo ao mesmo tempo que o roteiro (a baixa das vendas
        // corria junto com o recebimento do dia seguinte, e com o relógio real). Enquanto o quadro roda, só ele entrega os eventos do modelo.
        using var hold = services.GetService<OutboxHolds>()?.Hold(tenant.Id);
        await using var scope = await scopes.CreateScopeAsync(info, cancellationToken);
        // O modelo não tem domínio, mas os casos de uso montam links de e-mail (TenantLinks) com o host primário: no quadro, o modelo usa o host da
        // vitrine, que é para onde o banco dele é copiado (o e-mail não sai na demonstração; o link só fica coerente depois da cópia).
        var holder = scope.ServiceProvider.GetRequiredService<TenantContextHolder>();
        if (tenant.DemoRole == DemoRole.Model && string.IsNullOrEmpty(holder.Resolved!.PrimaryHost) && tenant.DemoBranch is { } branch)
        {
            var host = options.Value.HostFor(DemoRole.Showcase, branch);
            holder.Set(holder.Resolved with { PrimaryHost = host.Length > 0 ? host : branch + ".demo.invalid" });
        }

        // B5: o quadro nasce preso ao tenant resolvido do escopo, que precisa ser de demonstração.
        using var frame = ScriptScope.Enter(holder.Resolved!, start);
        // O Hold não espera um lote que o dispatcher já tinha pegado: o dia só começa com o outbox drenado, e termina drenado.
        var outbox = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
        await DrainAsync(outbox, info, cancellationToken);
        var result = await work(scope.ServiceProvider);

        // CA 4 e risco do outbox: os eventos do dia são entregues dentro do quadro, com a hora do dia.
        await DrainAsync(outbox, info, cancellationToken);
        return result;
    }

    /// <summary>Espera máxima por um lote que outro processador pegou antes da pausa (o dispatcher de outro processo, ou o desta API no meio de uma passada).</summary>
    internal static readonly TimeSpan DrainWait = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Entrega o outbox do modelo até ele ficar vazio de verdade: <c>ProcessBatchAsync</c> devolver zero só diz que não há mensagem livre (o
    /// <c>SKIP LOCKED</c> pula o lote de outro processador); o dia seguinte só começa quando nenhuma mensagem vencida está pendente, para o roteiro
    /// não correr junto com a baixa das vendas do dia (determinístico, e sem o deadlock de 16/12/2026).
    /// </summary>
    private async Task DrainAsync(OutboxProcessor outbox, TenantInfo info, CancellationToken cancellationToken)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew(); // tempo real: o relógio do quadro é o do roteiro
        for (var round = 0; round < MaxOutboxRounds;)
        {
            if (await outbox.ProcessBatchAsync(info, cancellationToken) > 0)
            {
                round++;
                continue;
            }

            var due = await outbox.DueCountAsync(cancellationToken);
            if (due == 0)
            {
                return;
            }

            if (waited.Elapsed > DrainWait)
            {
                LogDrainGaveUp(logger, info.Key, "tempo de espera (" + DrainWait.TotalMinutes + " min)", due);
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
        }

        if (await outbox.DueCountAsync(cancellationToken) is var left and > 0)
        {
            LogDrainGaveUp(logger, info.Key, MaxOutboxRounds + " lotes", left);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox do modelo {Tenant} não drenou (limite: {Limit}); {Due} mensagem(ns) vencida(s) pendente(s). O roteiro segue, mas pode correr junto com a entrega.")]
    private static partial void LogDrainGaveUp(ILogger logger, string tenant, string limit, int due);

    internal static DemoDay NewDay(IServiceProvider scope, Tenant tenant, IDemoScript script, DateOnly date, bool first, IReadOnlyDictionary<string, Guid> users,
        Func<Task>? deliverEvents = null) =>
        new(scope, tenant.Id, script.Branch, script.Version, date, first, users, deliverEvents);

    private async Task<Result<DemoModel>> RunDaysAsync(Tenant tenant, DemoModel model, IDemoScript script, string? passwordHash, DemoRunKind kind, string requestedBy,
        CancellationToken cancellationToken)
    {
        var today = Today();
        var yesterday = today.AddDays(-1);
        var from = model.LastDay?.AddDays(1) ?? today.AddDays(-script.HistoryDays);
        var run = new DemoRun { TenantId = tenant.Id, Kind = kind, RequestedBy = requestedBy, StartedAt = clock.GetUtcNow() };
        catalog.Add(run);
        await catalog.SaveAsync(cancellationToken);

        var emails = script.Users.Select(u => u.Email.ToLowerInvariant()).ToList();
        try
        {
            for (var date = from; date <= yesterday; date = date.AddDays(1))
            {
                var started = clock.GetUtcNow();
                var first = model.LastDay is null;
                await InFrameAsync(tenant, StartOf(date), async scope =>
                {
                    var users = scope.GetRequiredService<DemoUsers>();
                    if (first)
                    {
                        foreach (var spec in script.Users)
                        {
                            (await users.EnsureAsync(spec, passwordHash!, cancellationToken)).ThrowIfFailure("usuário " + spec.Email);
                        }
                    }

                    var info = new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Active);
                    var day = NewDay(scope, tenant, script, date, first, await users.MapAsync(emails, cancellationToken),
                        () => DrainAsync(scope.GetRequiredService<OutboxProcessor>(), info, cancellationToken));
                    if (first)
                    {
                        await script.SeedAsync(day, cancellationToken);
                    }

                    await script.RunDayAsync(day, cancellationToken);
                    return true;
                }, cancellationToken);

                model.FirstDay ??= date;
                model.LastDay = date;
                model.ScriptVersion = script.Version;
                model.UpdatedAt = clock.GetUtcNow();
                run.Step("dia " + date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), started, clock.GetUtcNow(), "ok");
                await catalog.SaveAsync(cancellationToken);
            }

            run.Succeed(clock.GetUtcNow());
            await catalog.SaveAsync(cancellationToken);
            LogModelDone(logger, script.Branch, model.LastDay);
            return model;
        }
        catch (Exception ex)
        {
            // 16/12/2026: cancelada (job abortado pelo Hangfire, API desligando) também fecha o registro; antes ficava "em andamento" e segurava o ramo.
            run.Fail(clock.GetUtcNow(), ex is OperationCanceledException ? DemoRun.InterruptedMessage : ex.Message);
            await TrySaveAsync(catalog, logger, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Grava o fechamento do registro sem esconder a exceção original (a API desligando pode derrubar a gravação; a próxima trava fecha a órfã).</summary>
    internal static async Task TrySaveAsync(IDemoCatalog catalog, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await catalog.SaveAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            LogRunNotClosed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não deu para fechar o registro da execução de demonstração; a próxima operação do ramo o marca como interrompido.")]
    private static partial void LogRunNotClosed(ILogger logger, Exception exception);

    private async Task<string?> OwnerHashAsync(Tenant tenant, CancellationToken cancellationToken) =>
        await InFrameAsync(tenant, clock.GetUtcNow(), scope => scope.GetRequiredService<DemoUsers>().OwnerPasswordHashAsync(cancellationToken), cancellationToken);

    private async Task DropModelAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        // Banco primeiro: se cair no meio, o catálogo ainda aponta para o modelo e a próxima rodada tenta de novo (nunca reaproveita banco velho).
        var database = catalog.DatabaseOf(tenant);
        await databases.DropModelAsync(database, cancellationToken);
        catalog.RemoveModel(tenant);
        await catalog.SaveAsync(cancellationToken);
        resolver.Invalidate();
    }

    /// <summary>O dia simulado começa às 7h de São Paulo.</summary>
    internal static DateTimeOffset StartOf(DateOnly date) =>
        new(TimeZoneInfo.ConvertTimeToUtc(new DateTime(date, new TimeOnly(7, 0), DateTimeKind.Unspecified), BusinessTime.Zone), TimeSpan.Zero);

    [LoggerMessage(Level = LogLevel.Information, Message = "Modelo de demonstração {Branch} em dia até {LastDay}")]
    private static partial void LogModelDone(ILogger logger, string branch, DateOnly? lastDay);
}

internal static class DemoResultExtensions
{
    public static void ThrowIfFailure<T>(this Result<T> result, string what)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro: falha em {what}: {result.Error!.Message}");
        }
    }
}
