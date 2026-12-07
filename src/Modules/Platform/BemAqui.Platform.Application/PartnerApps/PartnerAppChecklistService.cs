using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>Fatos do aplicativo em todas as empresas de teste liberadas para ele, e quais delas foram lidas.</summary>
public sealed record PartnerEvidenceSet(IReadOnlyList<PartnerEvidence> Facts, IReadOnlyList<PartnerChecklistSandbox> Sandboxes);

/// <summary>Quem junta a evidência do checklist (INT-17). Os testes trocam por um falso; a implementação lê as empresas de teste.</summary>
public interface IPartnerAppEvidenceCollector
{
    Task<PartnerEvidenceSet> CollectAsync(Guid partnerAppId, string clientId, DateTimeOffset since, CancellationToken cancellationToken = default);
}

/// <summary>
/// Lê a evidência nas empresas de teste liberadas para o aplicativo (INT-17 CA 2): num escopo de cada tenant, chama todo <see cref="IPartnerEvidenceSource"/>
/// (Identity, Financeiro e BuildingBlocks), só leitura. Só empresa de teste (<c>is_sandbox</c>): empresa real nunca é aberta. Empresa não Ativa, com esquema
/// desatualizado, lenta (5 s) ou com erro fica "não lida" e o checklist mostra isso; nunca falha a tela.
/// </summary>
public sealed partial class SandboxPartnerEvidenceCollector(
    IPartnerAppsDb db, ITenantResolver resolver, ITenantScopeFactory scopes, IServiceProvider services, ILogger<SandboxPartnerEvidenceCollector> logger)
    : IPartnerAppEvidenceCollector
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Empresa de teste {TenantKey} não lida para o checklist de homologação ({ExceptionType}).")]
    private static partial void LogNotRead(ILogger logger, string tenantKey, string exceptionType);

    public static readonly TimeSpan PerTenant = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Total = TimeSpan.FromSeconds(10);

    public async Task<PartnerEvidenceSet> CollectAsync(Guid partnerAppId, string clientId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        var tenants = await (from r in db.TenantPartnerApps.AsNoTracking()
                             join t in db.Tenants.AsNoTracking() on r.TenantId equals t.Id
                             where r.PartnerAppId == partnerAppId && t.IsSandbox
                             orderby t.Key
                             select new { t.Id, t.Key, Name = t.TradeName ?? t.LegalName }).ToListAsync(cancellationToken);
        var expected = services.GetService<ITenantSchemaVersion>()?.Expected;
        var facts = new List<PartnerEvidence>();
        var read = new List<PartnerChecklistSandbox>();
        using var total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        total.CancelAfter(Total);
        foreach (var tenant in tenants)
        {
            var ok = false;
            try
            {
                var resolved = await resolver.FindByIdAsync(tenant.Id, total.Token);
                if (resolved is not null && resolved.IsSandbox && resolved.Tenant.Status == TenantStatus.Active
                    && (expected is null || string.CompareOrdinal(resolved.SchemaVersion ?? string.Empty, expected) >= 0))
                {
                    using var one = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
                    one.CancelAfter(PerTenant);
                    await using var scope = await scopes.CreateScopeAsync(resolved.Tenant, one.Token);
                    // B3 da revisão: os fatos da empresa só contam se todas as fontes responderem; estourou o prazo no meio, nada dela entra.
                    var own = new List<PartnerEvidence>();
                    foreach (var source in scope.ServiceProvider.GetServices<IPartnerEvidenceSource>())
                    {
                        own.AddRange(await source.CollectAsync(clientId, since, one.Token));
                    }

                    facts.AddRange(own);
                    ok = true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // empresa de teste não lida: aparece assim na tela, bloqueia a promoção e no log vai só o tipo da exceção
                LogNotRead(logger, tenant.Key, ex.GetType().Name);
            }

            read.Add(new PartnerChecklistSandbox(tenant.Key, tenant.Name, ok));
        }

        return new PartnerEvidenceSet(facts, read);
    }
}

/// <summary>
/// Aba Homologação do aplicativo parceiro (INT-17): monta o checklist do plano §8 com a evidência das empresas de teste (CA 1 e 2), marca e desmarca item manual
/// com observação e auditoria (CA 3) e diz se a promoção a Homologado pode seguir (CA 4). Só super admin (rota da plataforma).
/// </summary>
public sealed class PartnerAppChecklistService(PartnerAppSupport support, IPartnerAppEvidenceCollector collector)
{
    public static Error Closed { get; } = Error.Conflict("partner_app_checklist_closed", "O checklist só muda com o aplicativo Em teste ou Em homologação.");

    public static Error Automatic { get; } = Error.Conflict("partner_app_checklist_automatic", "Este item é conferido pelo sistema e não é marcado à mão.");

    public static Error AlreadyMarked { get; } = Error.Conflict("partner_app_checklist_marked", "Este item já está marcado. Desmarque para marcar de novo.");

    public static Error NotMarked { get; } = Error.Conflict("partner_app_checklist_not_marked", "Este item não está marcado.");

    public static Error ItemNotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Item do checklist não encontrado.");

    public static Error Pending(string reason) => Error.Conflict("partner_app_checklist_pending", reason);

    private IPartnerAppsDb Db => support.Db;

    public async Task<Result<PartnerAppChecklistView>> GetAsync(string clientId, CancellationToken cancellationToken = default) =>
        await support.ReadAsync(clientId, cancellationToken) is { } app ? (await EvaluateAsync(app, cancellationToken)).View : PartnerAppSupport.NotFound;

    /// <summary>A avaliação completa: os fatos lidos agora e as marcas do catálogo.</summary>
    public async Task<(PartnerAppChecklistView View, PartnerEvidenceSet Evidence)> EvaluateAsync(PartnerApp app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var now = support.Now;
        var evidence = await collector.CollectAsync(app.Id, app.ClientId, now.AddDays(-PartnerAppChecklist.WindowDays), cancellationToken);
        return (await ViewAsync(app, evidence, now, cancellationToken), evidence);
    }

    /// <summary>Monta a tela com os fatos já lidos e as marcas atuais (a promoção chama de novo dentro da transação, com as marcas relidas).</summary>
    public async Task<PartnerAppChecklistView> ViewAsync(PartnerApp app, PartnerEvidenceSet evidence, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(evidence);
        var rows = await Db.PartnerAppChecklistMarks.AsNoTracking().Where(m => m.PartnerAppId == app.Id).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.MarkedByAdminId).Distinct().ToList();
        var emails = await Db.PlatformAdmins.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Email, cancellationToken);
        var marks = rows.ToDictionary(r => r.Item, r => new PartnerChecklistMarkView(r.MarkedAt, emails.GetValueOrDefault(r.MarkedByAdminId), r.Note), StringComparer.Ordinal);
        var unread = evidence.Sandboxes.Where(s => !s.Read).Select(s => s.Name).ToList();
        var items = PartnerAppChecklist.Evaluate(app.Status, app.AllowedScopes, HasWebhook(app), evidence.Facts, marks, now, unread);
        var blocked = PartnerAppChecklist.PromoteBlocked(app.Status, items);
        if (app.Status == PartnerAppStatus.Certifying && unread.Count > 0)
        {
            // M4 da revisão: empresa de teste não lida pode esconder uma recusa; a promoção espera ler todas.
            blocked = PartnerAppChecklist.UnreadReason(unread[0]);
        }
        else if (blocked is null && evidence.Sandboxes.Count == 0)
        {
            blocked = "Nenhuma empresa de teste liberada para o aplicativo.";
        }

        var pending = items.Count(i => i.State is not (nameof(PartnerChecklistState.Fulfilled) or nameof(PartnerChecklistState.NotApplicable)));
        return new PartnerAppChecklistView(app.ClientId, app.Status.ToString(), PartnerAppChecklist.WindowDays, now, evidence.Sandboxes, items, pending, blocked is null, blocked,
            app.Version);
    }

    /// <summary>"Marcar como conferido" (CA 3): item manual ou guiado, Em teste ou Em homologação, observação obrigatória; grava quem e quando e audita.</summary>
    public async Task<Result<PartnerAppChecklistView>> MarkAsync(Guid adminId, string clientId, string item, string? note, string? ip, CancellationToken cancellationToken = default)
    {
        var app = await support.ReadAsync(clientId, cancellationToken);
        if (app is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (PartnerAppChecklist.Find(item) is not { } definition)
        {
            return ItemNotFound;
        }

        if (app.Status is not (PartnerAppStatus.Testing or PartnerAppStatus.Certifying))
        {
            return Closed;
        }

        if (!PartnerAppChecklist.CanMark(definition, app.Status, app.AllowedScopes)
            || (definition.Kind == PartnerChecklistKind.Guided && definition.Requirements.All(r => r.NeedsWebhook) && !HasWebhook(app)))
        {
            return Automatic;
        }

        if (PartnerAppSupport.ReasonProblem(note, required: true, field: "note") is { } problem)
        {
            return problem;
        }

        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var locked = await support.LockAsync(app.Id, cancellationToken);
            if (locked is null || locked.Status is not (PartnerAppStatus.Testing or PartnerAppStatus.Certifying))
            {
                return Closed;
            }

            if (await Db.PartnerAppChecklistMarks.AnyAsync(m => m.PartnerAppId == app.Id && m.Item == definition.Code, cancellationToken))
            {
                return AlreadyMarked;
            }

            var text = PartnerAppSupport.CleanReason(note)!;
            Db.PartnerAppChecklistMarks.Add(new PartnerAppChecklistMark
            {
                PartnerAppId = app.Id, Item = definition.Code, Note = text, MarkedAt = support.Now, MarkedByAdminId = adminId,
            });
            support.Audit(locked, "PartnerAppChecklistItemMarked", adminId, ip, new { clientId = app.ClientId, item = definition.Code, title = definition.Title, note = text });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return (await EvaluateAsync(app, cancellationToken)).View;
    }

    /// <summary>"Desmarcar" (engano na marca): só Em teste ou Em homologação; a auditoria guarda a observação de antes.</summary>
    public async Task<Result<PartnerAppChecklistView>> UnmarkAsync(Guid adminId, string clientId, string item, string? ip, CancellationToken cancellationToken = default)
    {
        var app = await support.ReadAsync(clientId, cancellationToken);
        if (app is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (PartnerAppChecklist.Find(item) is not { } definition)
        {
            return ItemNotFound;
        }

        if (app.Status is not (PartnerAppStatus.Testing or PartnerAppStatus.Certifying))
        {
            return Closed;
        }

        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var locked = await support.LockAsync(app.Id, cancellationToken);
            if (locked is null || locked.Status is not (PartnerAppStatus.Testing or PartnerAppStatus.Certifying))
            {
                return Closed;
            }

            var mark = await Db.PartnerAppChecklistMarks.FirstOrDefaultAsync(m => m.PartnerAppId == app.Id && m.Item == definition.Code, cancellationToken);
            if (mark is null)
            {
                return NotMarked;
            }

            Db.PartnerAppChecklistMarks.Remove(mark);
            support.Audit(locked, "PartnerAppChecklistItemUnmarked", adminId, ip,
                new { clientId = app.ClientId, item = definition.Code, title = definition.Title, previousNote = mark.Note, markedAt = mark.MarkedAt });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return (await EvaluateAsync(app, cancellationToken)).View;
    }

    /// <summary>O aplicativo recebe avisos (tem URL): sem URL, os passos de aviso não se aplicam.</summary>
    public static bool HasWebhook(PartnerApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return !string.IsNullOrWhiteSpace(app.WebhookUrl);
    }
}
