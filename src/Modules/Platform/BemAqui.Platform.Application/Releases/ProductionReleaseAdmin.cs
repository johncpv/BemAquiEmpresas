using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Platform.Application.Releases;

/// <summary>
/// Lado da plataforma da liberação (LIB-01 CA 4 a 8; ADR 0064 §4 e §5): fila de pedidos, aba "Liberações" do tenant, aprovar, recusar e suspender, com o 2FA no
/// ato do super admin. Aprovar relê a evidência no escopo do tenant e só liga a marca com a mesma impressão digital; a marca vale sem deploy (invalidação do
/// resolvedor aqui e NOTIFY do catálogo nas outras instâncias).
/// </summary>
public sealed partial class ProductionReleaseAdmin(
    IProductionReleasesDb db, PlatformAuthService auth, ITenantResolver resolver, ITenantScopeFactory scopes, TimeProvider clock, ILogger<ProductionReleaseAdmin> logger,
    BemAqui.BuildingBlocks.Integration.Overview.IIntegrationOverviewCache overviewCache)
{
    public const string ApproveAction = "production_release.approve";
    public const string RefuseAction = "production_release.refuse";
    public const string SuspendAction = "production_release.suspend";

    /// <summary>Tempo máximo para ler a evidência no banco do tenant antes de aprovar.</summary>
    public static readonly TimeSpan EvidenceLimit = TimeSpan.FromSeconds(10);

    public static Error NotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Pedido de liberação não encontrado.");

    public static Error NotPending { get; } = Error.Conflict("production_release_not_pending", "Este pedido não está mais aguardando o BemAqui.");

    public static Error EvidenceChanged { get; } =
        Error.Conflict("production_release_evidence_changed", "A credencial, o certificado ou a configuração mudou depois do pedido. O pedido caiu e a empresa precisa pedir de novo.");

    public static Error TenantNotActive { get; } =
        Error.Conflict("production_release_tenant_not_active", "Esta empresa não está ativa (em implantação ou suspensa). Nada foi ligado; recuse com o motivo ou espere ela voltar a ficar ativa.");

    public static Error Unreadable { get; } =
        Error.Conflict("production_release_unreadable", "Não foi possível conferir a evidência no banco da empresa agora. Nada foi ligado; tente de novo em instantes.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Liberação {Kind} do tenant {TenantKey}: aviso ao tenant não enviado ({ExceptionType}).")]
    private static partial void LogNoticeFailed(ILogger logger, string kind, string tenantKey, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Liberação {Kind} do tenant {TenantKey}: evidência não lida ({ExceptionType}).")]
    private static partial void LogEvidenceFailed(ILogger logger, string kind, string tenantKey, string exceptionType);

    /// <summary>Fila "Pedidos de liberação": os pendentes de todos os tenants, do mais antigo para o mais novo.</summary>
    public async Task<IReadOnlyList<PlatformReleaseRequestRow>> QueueAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.ProductionReleaseRequests.AsNoTracking().Where(r => r.Status == ProductionReleaseStatus.Pending).OrderBy(r => r.RequestedAt).Take(200).ToListAsync(cancellationToken);
        return await RowsAsync(rows, cancellationToken);
    }

    public async Task<Result<PlatformTenantReleases>> TenantAsync(string key, CancellationToken cancellationToken = default)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Key == key, cancellationToken);
        if (tenant is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Tenant não encontrado.");
        }

        var all = await db.ProductionReleaseRequests.AsNoTracking().Where(r => r.TenantId == tenant.Id).OrderByDescending(r => r.RequestedAt).Take(100).ToListAsync(cancellationToken);
        var history = await RowsAsync(all, cancellationToken);
        var kinds = new List<PlatformReleaseKindView>();
        foreach (var kind in ProductionReleaseKinds.All)
        {
            var mine = all.Where(r => r.Kind == kind).ToList();
            var released = ProductionReleaseRequests.IsReleased(tenant, kind);
            var (state, row) = ProductionReleaseRules.StateOf(released, mine);
            var pending = mine.FirstOrDefault(r => r.Status == ProductionReleaseStatus.Pending) is { } p ? history.First(h => h.Id == p.Id) : null;
            kinds.Add(new PlatformReleaseKindView(kind, ProductionReleaseKinds.Label(kind), released, state, ProductionReleaseRules.ReasonOf(state, row), pending));
        }

        return new PlatformTenantReleases(tenant.Key, tenant.IsSandbox, kinds, history);
    }

    /// <summary>
    /// "Aprovar" (CA 4 a 6): pedido pendente, empresa real, 2FA no ato; relê a evidência no tenant e, com a mesma impressão digital e as pré-condições atendidas,
    /// liga a marca na mesma transação que fecha o pedido. Avisa os Proprietários com o próximo passo.
    /// </summary>
    public async Task<Result<PlatformReleaseRequestRow>> ApproveAsync(Guid adminId, Guid requestId, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var (request, tenant, refused) = await PendingAsync(requestId, forApproval: true, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        if (await StepUpAsync(adminId, totpCode, ApproveAction, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        ProductionReleaseEvidence? evidence;
        try
        {
            evidence = await CollectAsync(tenant!, request!.Kind, request.SubjectId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogEvidenceFailed(logger, request!.Kind, tenant!.Key, ex.GetType().Name);
            return Unreadable;
        }

        var now = clock.GetUtcNow();
        if (evidence is null || !string.Equals(evidence.Fingerprint, request!.Fingerprint, StringComparison.Ordinal))
        {
            // Condicional: se outra decisão fechou o pedido antes, nada muda e a decisão dela vale.
            if (await ProductionReleaseTransitions.CloseAsync(db, request.Id, ProductionReleaseStatus.Invalidated, now, adminId, ProductionReleaseRequests.InvalidatedReason, cancellationToken) == 0)
            {
                return NotPending;
            }

            Audit(request.Id, "ProductionReleaseInvalidated", adminId, ip, new { tenant = tenant!.Key, kind = request.Kind, number = request.Number, reason = ProductionReleaseRequests.InvalidatedReason });
            await db.SaveChangesAsync(cancellationToken);
            return EvidenceChanged;
        }

        if (ProductionReleaseRules.MissingAtApproval(evidence) is { Count: > 0 } missing)
        {
            return Error.Conflict("production_release_preconditions",
                "Agora falta: " + string.Join("; ", missing.Select(m => m.Label)) + ". Recuse com o motivo ou espere a empresa corrigir.");
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await LockAsync(tenant!.Id, cancellationToken);
            var catalog = await db.Tenants.FirstAsync(t => t.Id == tenant.Id, cancellationToken);
            if (catalog.Status != TenantLifecycle.Active)
            {
                return TenantNotActive; // sem commit: a transação desfaz ao sair
            }

            var fiscal = request.Kind == ProductionReleaseKinds.Fiscal;
            if (await ProductionReleaseTransitions.ApproveAsync(db, request.Id, now, adminId, fiscal ? catalog.FiscalEnvironmentAllowed.ToString() : null, cancellationToken) == 0)
            {
                return NotPending;
            }

            if (fiscal)
            {
                catalog.FiscalEnvironmentAllowed = FiscalEnvironmentAllowance.Production;
            }
            else
            {
                catalog.BankProductionAllowed = true;
            }

            Audit(request.Id, "ProductionReleaseApproved", adminId, ip, new { tenant = tenant.Key, kind = request.Kind, number = request.Number });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        resolver.Invalidate(); // nesta instância já no próximo request; nas outras, pelo NOTIFY do catálogo
        overviewCache.Invalidate(tenant.Id); // Central de integrações (ITG-02): nesta instância; nas outras, o cache de 30 s
        await NotifyAsync(tenant, request.Kind, request.SubjectId, request.Number, ProductionReleaseDecision.Approved, null, cancellationToken);
        return await RowAsync(request.Id, cancellationToken);
    }

    /// <summary>"Recusar" (CA 4): motivo obrigatório, 2FA no ato; o motivo aparece na tela do tenant e ele pode pedir de novo.</summary>
    public async Task<Result<PlatformReleaseRequestRow>> RefuseAsync(Guid adminId, Guid requestId, string? reason, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        if (ProductionReleaseRules.ReasonProblem(reason) is { } problem)
        {
            return problem;
        }

        var (request, tenant, refused) = await PendingAsync(requestId, forApproval: false, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        if (await StepUpAsync(adminId, totpCode, RefuseAction, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        var text = reason!.Trim();
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // Mesmo trinco do "Aprovar": as duas decisões do mesmo tenant passam uma de cada vez, e o UPDATE condicional decide quem fecha o pedido.
            await LockAsync(tenant!.Id, cancellationToken);
            if (await ProductionReleaseTransitions.CloseAsync(db, request!.Id, ProductionReleaseStatus.Refused, clock.GetUtcNow(), adminId, text, cancellationToken) == 0)
            {
                return NotPending;
            }

            Audit(request.Id, "ProductionReleaseRefused", adminId, ip, new { tenant = tenant.Key, kind = request.Kind, number = request.Number, reason = text });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            overviewCache.Invalidate(tenant.Id);
        }

        await NotifyAsync(tenant, request.Kind, request.SubjectId, request.Number, ProductionReleaseDecision.Refused, text, cancellationToken);
        return await RowAsync(request.Id, cancellationToken);
    }

    /// <summary>
    /// "Suspender" (CA 7, freio de emergência): marca ligada, motivo obrigatório, 2FA no ato. Desliga a marca (o fiscal volta ao valor anterior à aprovação) e
    /// marca o pedido aprovado como suspenso; liberação feita por SQL, sem pedido, ganha uma linha manual para o histórico.
    /// </summary>
    public async Task<Result<PlatformTenantReleases>> SuspendAsync(Guid adminId, string key, string kind, string? reason, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        if (!ProductionReleaseKinds.IsKnown(kind))
        {
            return NotFound;
        }

        if (ProductionReleaseRules.ReasonProblem(reason) is { } problem)
        {
            return problem;
        }

        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Key == key, cancellationToken);
        if (tenant is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Tenant não encontrado.");
        }

        if (!ProductionReleaseRequests.IsReleased(tenant, kind))
        {
            return Error.Conflict("production_release_not_released", $"A {ProductionReleaseKinds.Label(kind)} desta empresa não está liberada.");
        }

        if (await StepUpAsync(adminId, totpCode, SuspendAction, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        var text = reason!.Trim();
        var now = clock.GetUtcNow();
        ProductionReleaseRequest row;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await LockAsync(tenant.Id, cancellationToken);
            var catalog = await db.Tenants.FirstAsync(t => t.Id == tenant.Id, cancellationToken);
            if (!ProductionReleaseRequests.IsReleased(catalog, kind))
            {
                return Error.Conflict("production_release_not_released", $"A {ProductionReleaseKinds.Label(kind)} desta empresa não está liberada.");
            }

            var approved = await db.ProductionReleaseRequests.Where(r => r.TenantId == tenant.Id && r.Kind == kind && r.Status == ProductionReleaseStatus.Approved)
                .OrderByDescending(r => r.DecidedAt).FirstOrDefaultAsync(cancellationToken);
            if (kind == ProductionReleaseKinds.Fiscal)
            {
                catalog.FiscalEnvironmentAllowed = Enum.TryParse<FiscalEnvironmentAllowance>(approved?.PreviousValue, out var previous) && previous != FiscalEnvironmentAllowance.Production
                    ? previous
                    : FiscalEnvironmentAllowance.None;
            }
            else
            {
                catalog.BankProductionAllowed = false;
            }

            if (approved is null)
            {
                row = ProductionReleaseRequest.ManualSuspension(tenant.Id, kind, now, adminId, text);
                db.ProductionReleaseRequests.Add(row);
            }
            else
            {
                approved.Suspend(now, adminId, text);
                row = approved;
            }

            await db.SaveChangesAsync(cancellationToken);
            Audit(row.Id, "ProductionReleaseSuspended", adminId, ip, new { tenant = tenant.Key, kind, number = row.Number, manual = approved is null, reason = text });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            overviewCache.Invalidate(tenant.Id);
        }

        resolver.Invalidate();
        await NotifyAsync(tenant, kind, row.SubjectId, row.Number, ProductionReleaseDecision.Suspended, text, cancellationToken);
        return await TenantAsync(key, cancellationToken);
    }

    /// <summary>
    /// "Baixar o PDF para a contadora" do pedido (LIB-02 CA 3): o arquivo gravado no momento do pedido, não o de agora. Cada download fica na auditoria do catálogo.
    /// </summary>
    public async Task<Result<ProductionReleaseDocumentFile>> DocumentAsync(Guid adminId, Guid requestId, string? ip, CancellationToken cancellationToken = default)
    {
        var request = await db.ProductionReleaseRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        var document = request is null ? null : await db.ProductionReleaseDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.RequestId == requestId, cancellationToken);
        if (request is null || document is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Este pedido não tem documento.");
        }

        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == request.TenantId).Select(t => t.Key).FirstOrDefaultAsync(cancellationToken);
        Audit(request.Id, "ProductionReleaseDocumentDownloaded", adminId, ip, new { tenant, kind = request.Kind, number = request.Number, file = document.FileName });
        await db.SaveChangesAsync(cancellationToken);
        return new ProductionReleaseDocumentFile(document.Content, document.FileName);
    }

    /// <summary>Pedido pendente e o tenant dele; para aprovar, a empresa precisa ser real e estar ativa (recusar vale sempre).</summary>
    private async Task<(ProductionReleaseRequest? Request, Tenant? Tenant, Error? Refused)> PendingAsync(Guid requestId, bool forApproval, CancellationToken cancellationToken)
    {
        var request = await db.ProductionReleaseRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (request is null)
        {
            return (null, null, NotFound);
        }

        if (request.Status != ProductionReleaseStatus.Pending)
        {
            return (null, null, NotPending);
        }

        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == request.TenantId, cancellationToken);
        if (forApproval && (tenant.IsSandbox || tenant.Kind != TenantKind.Live))
        {
            return (null, null, SandboxErrors.LiveOnly("Empresa de teste ou de demonstração não recebe liberação: o banco e a nota são simulados."));
        }

        return forApproval && tenant.Status != TenantLifecycle.Active ? (null, null, TenantNotActive) : (request, tenant, null);
    }

    private async Task<Error?> StepUpAsync(Guid adminId, string? totpCode, string action, string? ip, CancellationToken cancellationToken)
    {
        var result = await auth.VerifyStepUpAsync(adminId, totpCode, action, ip, cancellationToken);
        return result.IsFailure ? result.Error : null;
    }

    private Task<int> LockAsync(Guid tenantId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM catalog.tenants WHERE id = {tenantId} FOR UPDATE", cancellationToken);

    /// <summary>Evidência de agora, lida no escopo do tenant pelo módulo dono (só leitura, com tempo máximo).</summary>
    private async Task<ProductionReleaseEvidence?> CollectAsync(Tenant tenant, string kind, Guid? subjectId, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(EvidenceLimit);
        await using var scope = await scopes.CreateScopeAsync(new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Active), limit.Token);
        var source = scope.ServiceProvider.GetServices<IProductionReleaseEvidenceSource>().FirstOrDefault(s => s.Kind == kind)
            ?? throw new InvalidOperationException("Sem fonte de evidência para " + kind + ".");
        return await source.CollectAsync(subjectId, limit.Token);
    }

    /// <summary>Aviso ao tenant depois de gravar: falhar aqui não desfaz a decisão (vai para o log, sem dado do pedido).</summary>
    private async Task NotifyAsync(Tenant tenant, string kind, Guid? subjectId, long number, ProductionReleaseDecision decision, string? reason, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = await scopes.CreateScopeAsync(new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Active), cancellationToken);
            await ProductionReleaseNotices.SendAsync(scope.ServiceProvider, kind, subjectId, number, decision, reason, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogNoticeFailed(logger, kind, tenant.Key, ex.GetType().Name);
        }
    }

    private async Task<PlatformReleaseRequestRow> RowAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await db.ProductionReleaseRequests.AsNoTracking().FirstAsync(r => r.Id == id, cancellationToken);
        return (await RowsAsync([row], cancellationToken))[0];
    }

    private async Task<IReadOnlyList<PlatformReleaseRequestRow>> RowsAsync(IReadOnlyList<ProductionReleaseRequest> rows, CancellationToken cancellationToken)
    {
        var tenantIds = rows.Select(r => r.TenantId).Distinct().ToList();
        var tenants = await db.Tenants.AsNoTracking().Where(t => tenantIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, cancellationToken);
        var adminIds = rows.SelectMany(r => new[] { r.DecidedByAdminId, r.SuspendedByAdminId }).OfType<Guid>().Distinct().ToList();
        var admins = await db.PlatformAdmins.AsNoTracking().Where(a => adminIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Email, cancellationToken);
        var requestIds = rows.Select(r => r.Id).ToList();
        var documents = (await db.ProductionReleaseDocuments.AsNoTracking().Where(d => requestIds.Contains(d.RequestId)).Select(d => d.RequestId).ToListAsync(cancellationToken)).ToHashSet();
        return rows.Select(r =>
        {
            var tenant = tenants.GetValueOrDefault(r.TenantId);
            var (checks, facts) = ProductionReleaseRules.Deserialize(r.Evidence);
            return new PlatformReleaseRequestRow(r.Id, r.Number, tenant?.Key ?? string.Empty, tenant?.TradeName ?? tenant?.LegalName ?? string.Empty, r.Kind, r.Status.ToString(), r.Manual,
                r.RequestedAt, r.RequestedByName, r.SubjectName, r.DecidedAt, r.DecidedByAdminId is { } d ? admins.GetValueOrDefault(d) : null, r.DecisionReason, r.SuspendedAt,
                r.SuspendedByAdminId is { } s ? admins.GetValueOrDefault(s) : null, r.SuspensionReason, checks, facts, documents.Contains(r.Id));
        }).ToList();
    }

    private void Audit(Guid requestId, string action, Guid adminId, string? ip, object details) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "ProductionReleaseRequest", EntityId = requestId.ToString(), Action = action, UserId = adminId, At = clock.GetUtcNow(), Ip = ip, Origin = "Plataforma",
            Changes = JsonSerializer.Serialize(details),
        });
}
