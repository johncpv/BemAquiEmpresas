using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Platform.Application.Releases;

/// <summary>Decisão da plataforma avisada ao tenant (LIB-01 CA 5 e 8; ADR 0064 §6).</summary>
public enum ProductionReleaseDecision
{
    Approved,
    Refused,
    Suspended,
}

/// <summary>
/// Dentro do escopo do tenant: aviso aos Proprietários no sino e por e-mail, com o próximo passo, e a linha da auditoria do tenant com a origem "Plataforma
/// BemAqui". Nunca leva segredo nem o e-mail do super admin.
/// </summary>
public static class ProductionReleaseNotices
{
    public const string NotificationType = "platform.production_release";
    public const string Template = "production-release-decided";
    public const string Origin = "Plataforma BemAqui";

    /// <summary>Configurações → Fiscal: o bloco da liberação e o diálogo "Ligar a emissão com valor fiscal" (LIB-02 CA 2).</summary>
    public const string FiscalLink = "/app/configuracoes/fiscal";

    /// <summary>Tela do bloco no tenant (banco: a conta do pedido; fiscal: Configurações → Fiscal, onde se liga o ambiente Produção).</summary>
    public static string LinkFor(string kind, Guid? subjectId) => kind == ProductionReleaseKinds.Fiscal
        ? FiscalLink
        : subjectId is { } account ? "/app/configuracoes/integracoes/inter/" + account : "/app/configuracoes/integracoes/inter";

    public static string NextStep(string kind, ProductionReleaseDecision decision) => decision switch
    {
        ProductionReleaseDecision.Approved when kind == ProductionReleaseKinds.Fiscal => "Ligar a emissão com valor fiscal em Configurações → Fiscal (ambiente Produção).",
        ProductionReleaseDecision.Approved => "Ativar o aviso de pagamento na conta do Inter.",
        ProductionReleaseDecision.Refused => "Corrigir o que o BemAqui apontou e pedir de novo.",
        _ => "Ver o motivo e falar com o suporte do BemAqui antes de pedir de novo.",
    };

    public static string Title(string kind, ProductionReleaseDecision decision, string? reason)
    {
        var label = ProductionReleaseKinds.Label(kind);
        return decision switch
        {
            ProductionReleaseDecision.Approved => $"A {label} foi liberada pelo BemAqui. Próximo passo: {NextStep(kind, decision)}",
            ProductionReleaseDecision.Refused => $"O pedido de liberação da {label} foi recusado: {reason}",
            _ => $"A {label} foi suspensa pelo BemAqui: {reason}",
        };
    }

    public static async Task SendAsync(IServiceProvider tenantScope, string kind, Guid? subjectId, long number, ProductionReleaseDecision decision, string? reason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantScope);
        var db = tenantScope.GetRequiredService<BemAquiDbContext>();
        var notifications = tenantScope.GetRequiredService<INotificationService>();
        var users = tenantScope.GetRequiredService<IUserDirectory>();
        var email = tenantScope.GetRequiredService<IEmailSender>();
        var links = tenantScope.GetRequiredService<TenantLinks>();
        var clock = tenantScope.GetRequiredService<TimeProvider>();
        var resolved = tenantScope.GetRequiredService<TenantContextHolder>().Resolved;
        var link = LinkFor(kind, subjectId);
        var title = Title(kind, decision, reason);
        var model = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tenant_name"] = resolved?.TradeName ?? resolved?.LegalName,
            ["kind_label"] = ProductionReleaseKinds.Label(kind),
            ["decision"] = decision switch { ProductionReleaseDecision.Approved => "aprovada", ProductionReleaseDecision.Refused => "recusada", _ => "suspensa" },
            ["number"] = number.ToString(CultureInfo.InvariantCulture),
            ["reason"] = reason,
            ["next_step"] = NextStep(kind, decision),
            ["link"] = links.Absolute(link),
        };
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            notifications.Notify(owner, NotificationType, title, link);
            if (await users.EmailOfAsync(owner, cancellationToken) is { Length: > 0 } to)
            {
                email.Enqueue(Template, to, model, "ProductionRelease");
            }
        }

        var action = "ProductionRelease" + decision;
        var details = new Dictionary<string, object?> { ["number"] = number, ["reason"] = reason };
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "ProductionRelease", EntityId = kind, Action = action, UserId = null, At = clock.GetUtcNow(), Origin = Origin,
            Changes = JsonSerializer.Serialize(details.ToDictionary(d => d.Key, d => (object)new { old = (object?)null, @new = d.Value })),
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
