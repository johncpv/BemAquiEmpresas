using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>
/// Aba Empresas (INT-11 CA 3 e 16 a 18): quem enxerga o aplicativo. Liberar e retirar pedem 2FA de novo e, depois do commit, invalidam o cache do resolvedor de
/// tenant neste processo. Retirar revoga as conexões da empresa no próprio pedido; o <see cref="PartnerAppWithdrawnJob"/> é sempre agendado como segunda
/// tentativa, e enquanto a revogação não é confirmada, liberar de novo a mesma empresa é recusado.
/// </summary>
public sealed class PartnerAppReleaseService(
    PartnerAppSupport support,
    ITenantResolver resolver,
    ITenantScopeFactory scopes,
    IBackgroundJobClient jobs,
    IMemoryCache cache,
    IServiceProvider services)
{
    public static readonly TimeSpan UsageCache = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan UsagePerTenant = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan UsageTotal = TimeSpan.FromSeconds(5);
    public const int UsageParallel = 4;

    /// <summary>Teto da revogação dentro do pedido (CA 18): passado, a resposta leva <c>revoked: false</c> e o job conclui.</summary>
    public static readonly TimeSpan RevokeLimit = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Espera da segunda tentativa (revisão B2): o job é agendado <b>antes</b> da tentativa no pedido, para que cancelamento ou queda do processo não deixe a
    /// retirada sem job; o atraso (bem maior que o <see cref="RevokeLimit"/>) evita que as duas rodem juntas. Já confirmada, o job não faz nada.
    /// </summary>
    public static readonly TimeSpan SecondAttemptDelay = TimeSpan.FromMinutes(1);

    public static Error AlreadyReleased { get; } = Error.Conflict("partner_app_already_released", "Este aplicativo já está liberado para esta empresa.");

    public static Error NotAllowed { get; } = Error.Conflict("partner_app_release_not_allowed",
        "Empresa real só recebe aplicativo homologado. Empresa de teste recebe aplicativo em teste, em homologação ou homologado.");

    public static Error WithdrawalPending { get; } = Error.Conflict("partner_app_withdrawal_pending",
        "A retirada anterior ainda não terminou nesta empresa. Tente de novo em instantes.");

    public static Error TenantNotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Empresa não encontrada ou sem liberação deste aplicativo.");

    private IPartnerAppsDb Db => support.Db;

    public async Task<Result<PartnerAppReleasesView>> ListAsync(string clientId, CancellationToken cancellationToken = default)
    {
        var app = await support.ReadAsync(clientId, cancellationToken);
        if (app is null)
        {
            return PartnerAppSupport.NotFound;
        }

        var rows = await (from r in Db.TenantPartnerApps.AsNoTracking()
                          join t in Db.Tenants.AsNoTracking() on r.TenantId equals t.Id
                          where r.PartnerAppId == app.Id
                          orderby t.TradeName ?? t.LegalName
                          select new { r.TenantId, t.Key, Name = t.TradeName ?? t.LegalName, r.ReleasedAt, r.ReleasedByAdminId }).ToListAsync(cancellationToken);
        var pending = await (from w in Db.PartnerAppWithdrawals.AsNoTracking()
                             join t in Db.Tenants.AsNoTracking() on w.TenantId equals t.Id
                             where w.PartnerAppId == app.Id && w.ConfirmedAt == null
                             orderby w.WithdrawnAt
                             select new PartnerAppWithdrawalRow(w.TenantId, t.Key, t.TradeName ?? t.LegalName, w.WithdrawnAt)).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.ReleasedByAdminId).OfType<Guid>().Distinct().ToList();
        var emails = await Db.PlatformAdmins.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Email, cancellationToken);
        var usage = await UsageAsync(app.ClientId, rows.Select(r => r.TenantId).ToList(), cancellationToken);
        var result = new List<PartnerAppReleaseRow>();
        foreach (var r in rows)
        {
            var module = (await resolver.FindByIdAsync(r.TenantId, cancellationToken))?.IsReleased(ModuleCatalog.PartnerAppsCode) == true;
            var use = usage.GetValueOrDefault(r.TenantId);
            result.Add(new PartnerAppReleaseRow(r.TenantId, r.Key, r.Name, r.ReleasedAt, r.ReleasedByAdminId is { } by && emails.TryGetValue(by, out var e) ? e : null,
                module, use?.Connection.ToString(), use?.LastUsedAt, use is null));
        }

        var last = result.Select(r => r.LastUsedAt).Where(v => v is not null).DefaultIfEmpty(null).Max();
        return new PartnerAppReleasesView(result, pending, last);
    }

    /// <summary>
    /// "Liberar para empresa" (CA 16): só empresa ativa, aplicativo Homologado (empresa de teste também Em teste e Em homologação, INT-12a CA 25, e um aplicativo
    /// só por empresa de teste), sem liberação nem retirada pendente.
    /// </summary>
    public async Task<Result<PartnerAppReleaseRow>> ReleaseAsync(Guid adminId, string clientId, string? tenantKey, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        var tenant = await Db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Key == (tenantKey ?? string.Empty).Trim() && t.Status == TenantLifecycle.Active, cancellationToken);
        if (tenant is null)
        {
            return Error.Validation(Error.Codes.Validation, "Escolha uma empresa ativa.", new Dictionary<string, string[]> { ["tenantKey"] = ["Escolha uma empresa ativa."] });
        }

        if (await RefusalAsync(current.Status, current.Id, tenant, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (await support.StepUpAsync(adminId, totpCode, PartnerAppLifecycle.ActionRelease, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        var row = new TenantPartnerApp { TenantId = tenant.Id, PartnerAppId = current.Id, ReleasedAt = support.Now, ReleasedByAdminId = adminId };
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var app = await support.LockAsync(current.Id, cancellationToken);
            if (app is null)
            {
                return PartnerAppSupport.NotFound;
            }

            if (tenant.IsSandbox)
            {
                // INT-12a CA 25: trava na linha do tenant; dois pedidos de aplicativos diferentes para a mesma empresa de teste se enfileiram aqui.
                await Db.Database.ExecuteSqlAsync($"SELECT id FROM catalog.tenants WHERE id = {tenant.Id} FOR UPDATE", cancellationToken);
            }

            if (await RefusalAsync(app.Status, app.Id, tenant, cancellationToken) is { } again)
            {
                return again;
            }

            Db.TenantPartnerApps.Add(row);
            support.Audit(app, "PartnerAppReleased", adminId, ip, new { clientId = app.ClientId, tenantId = tenant.Id, tenantKey = tenant.Key });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        resolver.Invalidate(); // CA 16: vale neste processo na requisição seguinte (os outros, pelo NOTIFY)
        cache.Remove(UsageKey(current.ClientId));
        var module = (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ModuleCatalog.PartnerAppsCode) == true;
        return new PartnerAppReleaseRow(tenant.Id, tenant.Key, tenant.TradeName ?? tenant.LegalName, row.ReleasedAt, await support.AdminEmailAsync(adminId, cancellationToken),
            module, null, null, true);
    }

    /// <summary>
    /// "Retirar liberação" (CA 18, decisão P1): apaga a liberação e abre a retirada pendente numa transação do catálogo; invalida o resolvedor; revoga no tenant
    /// dentro do pedido e, se der certo, confirma. O job é agendado antes da tentativa, como segunda (B2).
    /// </summary>
    public async Task<Result<PartnerAppWithdrawResult>> WithdrawAsync(Guid adminId, string clientId, string tenantKey, string? reason, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        var tenant = await Db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Key == tenantKey, cancellationToken);
        if (tenant is null || !await Db.TenantPartnerApps.AnyAsync(r => r.TenantId == tenant.Id && r.PartnerAppId == current.Id, cancellationToken))
        {
            return TenantNotFound;
        }

        if (PartnerAppSupport.ReasonProblem(reason, required: true) is { } reasonProblem)
        {
            return reasonProblem;
        }

        if (await support.StepUpAsync(adminId, totpCode, PartnerAppLifecycle.ActionWithdraw, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        var withdrawnAt = support.Now;
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var app = await support.LockAsync(current.Id, cancellationToken);
            var row = app is null ? null : await Db.TenantPartnerApps.FirstOrDefaultAsync(r => r.TenantId == tenant.Id && r.PartnerAppId == app.Id, cancellationToken);
            if (app is null || row is null)
            {
                return TenantNotFound;
            }

            Db.TenantPartnerApps.Remove(row);
            Db.PartnerAppWithdrawals.Add(new PartnerAppWithdrawal { PartnerAppId = app.Id, TenantId = tenant.Id, WithdrawnAt = withdrawnAt, WithdrawnByAdminId = adminId });
            support.Audit(app, "PartnerAppReleaseWithdrawn", adminId, ip,
                new { clientId = app.ClientId, tenantId = tenant.Id, tenantKey = tenant.Key, reason = PartnerAppSupport.CleanReason(reason) });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        resolver.Invalidate();
        cache.Remove(UsageKey(current.ClientId));

        // B2: a segunda tentativa nasce antes da primeira; cancelar o pedido ou derrubar o processo daqui em diante não deixa a retirada sem job.
        Enqueue(tenant.Id, current.ClientId, withdrawnAt, SecondAttemptDelay);
        var revoked = false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(RevokeLimit);
            var info = new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Active);
            await using var scope = await scopes.CreateScopeAsync(info, limit.Token);
            var count = await scope.ServiceProvider.GetRequiredService<IPartnerAppTenantOps>().RevokeForWithdrawalAsync(current.ClientId, support.Now, limit.Token);
            // Revogado no tenant: a confirmação não depende mais do pedido (cancelar agora deixaria a revogação feita e a retirada aberta).
            await PartnerAppWithdrawals.ConfirmAsync(Db, current.ClientId, tenant.Id, withdrawnAt, count, "pedido", support.Now, CancellationToken.None);
            revoked = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // O acesso já está cortado pela falta da liberação; o job agendado conclui (CA 18).
            Db.ChangeTracker.Clear();
        }

        return new PartnerAppWithdrawResult(revoked);
    }

    /// <summary>"Tentar de novo" (CA 18): reenfileira o job de uma retirada pendente. Sem 2FA: só conclui o que já foi decidido.</summary>
    public async Task<Result> RetryWithdrawalAsync(string clientId, string tenantKey, CancellationToken cancellationToken = default)
    {
        var app = await support.ReadAsync(clientId, cancellationToken);
        var pending = app is null
            ? null
            : await (from w in Db.PartnerAppWithdrawals.AsNoTracking()
                     join t in Db.Tenants.AsNoTracking() on w.TenantId equals t.Id
                     where w.PartnerAppId == app.Id && t.Key == tenantKey && w.ConfirmedAt == null
                     orderby w.WithdrawnAt
                     select new { w.TenantId, w.WithdrawnAt }).FirstOrDefaultAsync(cancellationToken);
        if (app is null || pending is null)
        {
            return TenantNotFound;
        }

        Enqueue(pending.TenantId, app.ClientId, pending.WithdrawnAt);
        return Result.Success();
    }

    private void Enqueue(Guid tenantId, string clientId, DateTimeOffset withdrawnAt, TimeSpan? delay = null)
    {
        var args = new PartnerAppWithdrawnArgs(clientId, withdrawnAt);
        IState state = delay is { } wait ? new ScheduledState(wait) : new EnqueuedState(BemAqui.BuildingBlocks.Jobs.JobQueues.Default);
        jobs.Create<PartnerAppWithdrawnJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), state);
    }

    /// <summary>Uma empresa de teste aceita um aplicativo só (INT-12a CA 25, P5).</summary>
    public static Error SandboxAppLimit => BemAqui.BuildingBlocks.Sandbox.SandboxErrors.AppLimit;

    private async Task<Error?> RefusalAsync(PartnerAppStatus status, Guid appId, Tenant tenant, CancellationToken cancellationToken)
    {
        var tenantId = tenant.Id;
        if (tenant.IsDemo || !PartnerAppLifecycle.CanRelease(status, tenant.IsSandbox)) // DEMO-02: não há aplicativo parceiro em demonstração
        {
            return NotAllowed;
        }

        if (tenant.IsSandbox && await Db.TenantPartnerApps.AnyAsync(r => r.TenantId == tenantId && r.PartnerAppId != appId, cancellationToken))
        {
            return SandboxAppLimit;
        }

        if (await Db.TenantPartnerApps.AnyAsync(r => r.TenantId == tenantId && r.PartnerAppId == appId, cancellationToken))
        {
            return AlreadyReleased;
        }

        return await Db.PartnerAppWithdrawals.AnyAsync(w => w.TenantId == tenantId && w.PartnerAppId == appId && w.ConfirmedAt == null, cancellationToken)
            ? WithdrawalPending
            : null;
    }

    private static string UsageKey(string clientId) => "partner-app-usage:" + clientId;

    /// <summary>
    /// Uso por empresa (CA 3, T4): sob demanda, no máximo 4 empresas em paralelo, 2 s por empresa, 5 s no total, cache de 5 min por aplicativo. Empresa não
    /// Ativa ou com esquema desatualizado é pulada sem abrir conexão; pulada, lenta ou com erro fica fora do resultado ("indisponível").
    /// </summary>
    private async Task<Dictionary<Guid, PartnerAppTenantUsage>> UsageAsync(string clientId, IReadOnlyList<Guid> tenantIds, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(UsageKey(clientId), out Dictionary<Guid, PartnerAppTenantUsage>? cached) && cached is not null
            && tenantIds.All(cached.ContainsKey))
        {
            return cached;
        }

        var expected = services.GetService<ITenantSchemaVersion>()?.Expected;
        var found = new System.Collections.Concurrent.ConcurrentDictionary<Guid, PartnerAppTenantUsage>();
        using var total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        total.CancelAfter(UsageTotal);
        using var gate = new SemaphoreSlim(UsageParallel);
        var tasks = tenantIds.Select(async id =>
        {
            try
            {
                await gate.WaitAsync(total.Token);
                try
                {
                    var tenant = await resolver.FindByIdAsync(id, total.Token);
                    if (tenant is null || tenant.Tenant.Status != TenantStatus.Active
                        || (expected is not null && string.CompareOrdinal(tenant.SchemaVersion ?? string.Empty, expected) < 0))
                    {
                        return;
                    }

                    using var one = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
                    one.CancelAfter(UsagePerTenant);
                    await using var scope = await scopes.CreateScopeAsync(tenant.Tenant, one.Token);
                    found[id] = await scope.ServiceProvider.GetRequiredService<IPartnerAppTenantOps>().UsageAsync(clientId, one.Token);
                }
                finally
                {
                    gate.Release();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // indisponível nesta linha; a aba nunca falha por isso
            }
        }).ToList();
        await Task.WhenAll(tasks);
        var result = new Dictionary<Guid, PartnerAppTenantUsage>(found);
        cache.Set(UsageKey(clientId), result, UsageCache);
        return result;
    }
}

/// <summary>Confirmação da retirada no catálogo (CA 18): fecha a pendente uma vez só e audita quantas conexões foram revogadas e por onde.</summary>
public static class PartnerAppWithdrawals
{
    /// <summary>Há retirada deste aplicativo nesta empresa, feita até <paramref name="withdrawnAt"/>, ainda sem confirmação (o job só age nesse caso, B1).</summary>
    public static async Task<bool> IsOpenAsync(IPartnerAppsDb db, string clientId, Guid tenantId, DateTimeOffset withdrawnAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await (from w in db.PartnerAppWithdrawals.AsNoTracking()
                      join a in db.PartnerApps.AsNoTracking() on w.PartnerAppId equals a.Id
                      where a.ClientId == clientId && w.TenantId == tenantId && w.WithdrawnAt <= withdrawnAt && w.ConfirmedAt == null
                      select w.Id).AnyAsync(cancellationToken);
    }

    public static async Task<bool> ConfirmAsync(IPartnerAppsDb db, string clientId, Guid tenantId, DateTimeOffset withdrawnAt, int revoked, string via, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var app = await db.PartnerApps.AsNoTracking().FirstOrDefaultAsync(a => a.ClientId == clientId, cancellationToken);
        if (app is null)
        {
            return false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var closed = await db.PartnerAppWithdrawals
            .Where(w => w.PartnerAppId == app.Id && w.TenantId == tenantId && w.WithdrawnAt <= withdrawnAt && w.ConfirmedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.ConfirmedAt, now), cancellationToken);
        if (closed == 0)
        {
            return false;
        }

        var key = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Key).FirstOrDefaultAsync(cancellationToken);
        db.AuditEntries.Add(new BemAqui.BuildingBlocks.Persistence.Auditing.AuditEntry
        {
            Entity = "PartnerApp",
            EntityId = app.Id.ToString(),
            Action = "PartnerAppWithdrawalConfirmed",
            At = now,
            Origin = "Plataforma",
            Changes = System.Text.Json.JsonSerializer.Serialize(new { clientId, tenantId, tenantKey = key, revokedConnections = revoked, via }),
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
