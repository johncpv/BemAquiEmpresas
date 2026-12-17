using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Releases;

/// <summary>
/// Lado do tenant da liberação (LIB-01 CA 1 a 3, 6, 8 e 9; ADR 0064): mostra a situação e as pré-condições de agora e grava o pedido no catálogo. Só membro do
/// Proprietário pede, com a prova recente do 2FA (no endpoint) e a ciência; token de aplicativo nunca pede. A evidência vem do módulo dono, sem segredo.
/// </summary>
public sealed class ProductionReleaseRequests(
    IProductionReleasesDb db,
    TenantContextHolder tenant,
    ICurrentUser currentUser,
    IPermissionService permissions,
    IUserDirectory users,
    IEnumerable<IProductionReleaseEvidenceSource> sources,
    IEnumerable<IProductionReleaseDocumentSource> documents,
    IAuditWriter audit,
    IAlertSink alerts,
    BemAqui.BuildingBlocks.Integration.Overview.IIntegrationOverviewCache overviewCache,
    TimeProvider clock)
{
    public const string QueueLink = "/plataforma/liberacoes";
    public const string InvalidatedReason = "A credencial, o certificado ou a configuração mudou depois do pedido.";

    public static Error AppNotAllowed { get; } = Error.Forbidden("production_release_app_not_allowed", "Aplicativo conectado não pede liberação. Só uma pessoa do grupo Proprietário pede.");

    public static Error OwnerOnly { get; } = Error.Forbidden(Error.Codes.Forbidden, "Só quem é do grupo Proprietário pede a liberação.");

    public async Task<Result<ProductionReleaseView>> GetAsync(string kind, Guid? subjectId, CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved is not { } resolved)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre na empresa para ver a liberação.");
        }

        var evidence = await EvidenceAsync(kind, subjectId, cancellationToken);
        var catalog = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == resolved.Tenant.Id, cancellationToken);
        var rows = await RowsAsync(resolved.Tenant.Id, kind, cancellationToken);
        string? notice = null;
        if (rows.FirstOrDefault(r => r.Status == ProductionReleaseStatus.Pending) is { } pending && pending.SubjectId == subjectId
            && (evidence is null || !string.Equals(evidence.Fingerprint, pending.Fingerprint, StringComparison.Ordinal)))
        {
            // CA 6: a credencial ou o certificado mudou depois do pedido: o pedido cai e precisa ser refeito.
            // Condicional: se o BemAqui decidiu o pedido nesse meio tempo, a decisão dele vale e não aparece aviso de queda.
            if (await InvalidateAsync(resolved, pending, cancellationToken))
            {
                notice = $"O pedido nº {pending.Number.ToString(CultureInfo.InvariantCulture)} caiu porque a credencial, o certificado ou a configuração mudou depois dele. Confira e peça de novo.";
            }

            rows = await RowsAsync(resolved.Tenant.Id, kind, cancellationToken);
            catalog = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == resolved.Tenant.Id, cancellationToken);
        }

        return await ViewAsync(kind, IsReleased(catalog, kind), rows, evidence, notice, cancellationToken);
    }

    /// <summary>
    /// "Pedir liberação" (CA 2 e 3): pessoa do Proprietário, ciência marcada, pré-condições atendidas e um pendente por tipo; pedir de novo devolve o pendente.
    /// Grava o pedido com a evidência e a impressão digital, audita nos dois lados e alerta os super admins.
    /// </summary>
    public async Task<Result<ProductionReleaseView>> RequestAsync(string kind, Guid? subjectId, bool acknowledged, CancellationToken cancellationToken = default)
    {
        if (currentUser.ConnectionId is not null)
        {
            return AppNotAllowed;
        }

        if (tenant.Resolved is not { } resolved || currentUser.UserId is not { } userId)
        {
            return OwnerOnly;
        }

        if (!(await permissions.GetAsync(userId, cancellationToken)).IsOwner)
        {
            return OwnerOnly;
        }

        if (!SandboxEffects.IsLive(resolved))
        {
            return SandboxErrors.LiveOnly("Empresa de teste ou de demonstração não pede liberação: o banco e a nota são simulados.");
        }

        if (!acknowledged)
        {
            var message = "Marque a ciência: " + ProductionReleaseRules.Acknowledgement(kind);
            return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["acknowledged"] = [message] });
        }

        var catalog = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == resolved.Tenant.Id, cancellationToken);
        if (IsReleased(catalog, kind))
        {
            return Error.Conflict("production_release_already_released", $"A {ProductionReleaseKinds.Label(kind)} desta empresa já está liberada.");
        }

        var rows = await RowsAsync(resolved.Tenant.Id, kind, cancellationToken);
        if (rows.Any(r => r.Status == ProductionReleaseStatus.Pending))
        {
            return await GetAsync(kind, subjectId, cancellationToken); // CA 3: o pedido existente (ou ele cai, se a evidência mudou, e aí pede de novo)
        }

        var evidence = await EvidenceAsync(kind, subjectId, cancellationToken);
        if (evidence is null || !evidence.Ready)
        {
            var missing = evidence?.Checks.Where(c => !c.Ok).Select(c => c.Label).ToList() ?? ["a integração configurada"];
            return Error.Conflict("production_release_preconditions", "Ainda falta: " + string.Join("; ", missing) + ".");
        }

        var now = clock.GetUtcNow();
        if (await db.ProductionReleaseRequests.CountAsync(r => r.TenantId == resolved.Tenant.Id && r.Kind == kind && !r.Manual && r.RequestedAt > now.AddDays(-1), cancellationToken)
            >= ProductionReleaseRules.DailyLimit)
        {
            return Error.Conflict("production_release_limit", $"Esta empresa já fez {ProductionReleaseRules.DailyLimit} pedidos nas últimas 24 horas. Fale com o suporte do BemAqui.");
        }

        var name = await users.DisplayNameAsync(userId, cancellationToken);
        var request = new ProductionReleaseRequest
        {
            TenantId = resolved.Tenant.Id, Kind = kind, SubjectId = evidence.SubjectId, SubjectName = Trim(evidence.SubjectName, 200),
            Evidence = ProductionReleaseRules.Serialize(evidence), Fingerprint = evidence.Fingerprint, RequestedAt = now, RequestedByUserId = userId,
            RequestedByName = Trim(name, 200),
        };
        ProductionReleaseDocument? document = null;
        if (documents.FirstOrDefault(d => d.Kind == kind) is { } source)
        {
            // LIB-02 CA 3: o PDF da contadora do momento do pedido, gravado junto (o super admin confere o mesmo que a empresa marcou).
            var content = await source.RenderAsync(cancellationToken);
            if (content.Length > ProductionReleaseRules.MaxDocumentBytes)
            {
                return Error.Conflict("production_release_document_too_large",
                    "O PDF para a contadora passou de 2 MB e não pode ir com o pedido. Fale com o suporte do BemAqui.");
            }

            document = new ProductionReleaseDocument { RequestId = request.Id, Content = content, FileName = source.FileName, CreatedAt = now };
        }

        db.ProductionReleaseRequests.Add(request);
        if (document is not null)
        {
            db.ProductionReleaseDocuments.Add(document);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Dois pedidos ao mesmo tempo: o índice único parcial deixa um; o outro recebe o pendente.
            db.ProductionReleaseRequests.Entry(request).State = EntityState.Detached;
            if (document is not null)
            {
                db.ProductionReleaseDocuments.Entry(document).State = EntityState.Detached;
            }

            return await GetAsync(kind, subjectId, cancellationToken);
        }

        CatalogAudit(request.Id, "ProductionReleaseRequested", new { tenant = resolved.Tenant.Key, kind, number = request.Number, subject = request.SubjectName, requestedBy = name });
        await db.SaveChangesAsync(cancellationToken);
        overviewCache.Invalidate(resolved.Tenant.Id); // Central de integrações (ITG-02): o cartão mostra o pedido já no próximo GET
        await audit.RecordEventAsync("ProductionRelease", kind, "ProductionReleaseRequested", new Dictionary<string, object?>
        {
            ["number"] = request.Number, ["subject"] = request.SubjectName, ["requestedBy"] = name,
        }, cancellationToken);
        await alerts.RaiseAsync(new Alert(AlertKinds.ProductionRelease, resolved.Tenant.Key,
            $"Pedido nº {request.Number.ToString(CultureInfo.InvariantCulture)} de liberação da {ProductionReleaseKinds.Label(kind)} ({resolved.TradeName ?? resolved.LegalName})",
            $"Pedido por {name ?? "usuário"}. Confira a evidência e aprove ou recuse no painel da plataforma.", QueueLink), cancellationToken);
        return await GetAsync(kind, subjectId, cancellationToken);
    }

    public static bool IsReleased(Tenant catalog, string kind)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return kind == ProductionReleaseKinds.Fiscal ? catalog.FiscalEnvironmentAllowed == FiscalEnvironmentAllowance.Production : catalog.BankProductionAllowed;
    }

    private async Task<ProductionReleaseEvidence?> EvidenceAsync(string kind, Guid? subjectId, CancellationToken cancellationToken) =>
        sources.FirstOrDefault(s => s.Kind == kind) is { } source ? await source.CollectAsync(subjectId, cancellationToken) : null;

    private Task<List<ProductionReleaseRequest>> RowsAsync(Guid tenantId, string kind, CancellationToken cancellationToken) =>
        db.ProductionReleaseRequests.AsNoTracking().Where(r => r.TenantId == tenantId && r.Kind == kind).OrderByDescending(r => r.RequestedAt).Take(50).ToListAsync(cancellationToken);

    /// <summary>Derruba o pedido só se ele ainda estiver pendente (UPDATE condicional); devolve se derrubou.</summary>
    private async Task<bool> InvalidateAsync(ResolvedTenant resolved, ProductionReleaseRequest pending, CancellationToken cancellationToken)
    {
        if (await ProductionReleaseTransitions.CloseAsync(db, pending.Id, ProductionReleaseStatus.Invalidated, clock.GetUtcNow(), null, InvalidatedReason, cancellationToken) == 0)
        {
            return false;
        }

        CatalogAudit(pending.Id, "ProductionReleaseInvalidated", new { tenant = resolved.Tenant.Key, kind = pending.Kind, number = pending.Number, reason = InvalidatedReason });
        await db.SaveChangesAsync(cancellationToken);
        overviewCache.Invalidate(resolved.Tenant.Id);
        await audit.RecordEventAsync("ProductionRelease", pending.Kind, "ProductionReleaseInvalidated", new Dictionary<string, object?>
        {
            ["number"] = pending.Number, ["reason"] = InvalidatedReason,
        }, cancellationToken);
        return true;
    }

    private async Task<ProductionReleaseView> ViewAsync(string kind, bool released, IReadOnlyList<ProductionReleaseRequest> rows, ProductionReleaseEvidence? evidence, string? notice,
        CancellationToken cancellationToken)
    {
        var (state, row) = ProductionReleaseRules.StateOf(released, rows);
        var owner = currentUser.UserId is { } me && currentUser.ConnectionId is null && (await permissions.GetAsync(me, cancellationToken)).IsOwner;
        var checks = evidence?.Checks ?? [new ProductionReleaseCheck("configured", "Integração configurada nesta conta", false, "Configure a integração primeiro.")];
        var ready = evidence?.Ready == true;
        var open = state is ProductionReleaseStates.NotReleased or ProductionReleaseStates.Refused or ProductionReleaseStates.Suspended;
        var shown = state is ProductionReleaseStates.Pending or ProductionReleaseStates.Released or ProductionReleaseStates.Refused or ProductionReleaseStates.Suspended ? row : null;
        return new ProductionReleaseView(kind, state, ProductionReleaseRules.ReasonOf(state, row), notice, shown?.Number, shown?.RequestedAt, shown?.RequestedByName,
            shown?.DecidedAt ?? shown?.SuspendedAt, state == ProductionReleaseStates.Pending ? row?.SubjectName : null, checks, ready, owner, owner && open && ready && SandboxEffects.IsLive(tenant.Resolved),
            ProductionReleaseRules.Acknowledgement(kind));
    }

    private void CatalogAudit(Guid requestId, string action, object details) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "ProductionReleaseRequest", EntityId = requestId.ToString(), Action = action, UserId = null, At = clock.GetUtcNow(), Ip = currentUser.IpAddress,
            Origin = Trim("Tenant " + tenant.Resolved?.Tenant.Key + " · " + currentUser.UserId, 300), Changes = JsonSerializer.Serialize(details),
        });

    private static string? Trim(string? text, int max) => text is { Length: > 0 } t && t.Length > max ? t[..max] : text;
}
