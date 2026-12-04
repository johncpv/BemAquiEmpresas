using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Guarda única do <c>clientId</c> nas rotas de pessoa sobre um aplicativo parceiro (INT-06b CA 7): a página, o logo, o desconectar e as rotas de avisos
/// enviados passam por aqui antes de qualquer consulta com o <c>clientId</c> da URL. Visível = tem definição na foto do catálogo, não é o Conecta, está liberado
/// para <b>este</b> tenant e está Homologado, ou Suspenso com conexão não revogada neste tenant (D5). Tudo o mais responde 404, com o mesmo corpo
/// (<see cref="NotFound"/>), sem distinguir "não existe" de "não é seu".
/// </summary>
public sealed class PartnerAppAccess(IAppDefinitions apps, TenantContextHolder tenant, IIdentityDb db) : IPartnerAppAccess
{
    /// <summary>Mesmo corpo para todo caso (CA 7).</summary>
    public static Error NotFound => PartnerAppErrors.NotFound;

    private const int MaxClientIdLength = 40;

    public async Task<AppDefinition?> FindVisibleAsync(string? clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(clientId) || clientId.Length > MaxClientIdLength || apps.Find(clientId) is not { } app)
        {
            return null;
        }

        return await IsVisibleAsync(app, cancellationToken) ? app : null;
    }

    /// <summary>A regra do CA 2 e 3 para um aplicativo já resolvido (a lista usa a mesma).</summary>
    public async Task<bool> IsVisibleAsync(AppDefinition app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.IsFirstParty || !app.RequiresTenantRelease || string.Equals(app.ClientId, apps.Conecta.ClientId, StringComparison.Ordinal)
            || tenant.Resolved?.IsPartnerAppReleased(app.ClientId) != true)
        {
            return false;
        }

        // INT-12a CA 22: fonte única (AcceptedStatuses), somando a regra que já existe: Suspenso com conexão viva continua visível (D5 da INT-06b).
        if (PartnerAppRules.AcceptedStatuses(tenant.Resolved).Contains(app.Status))
        {
            return true;
        }

        return app.Status == AppStatus.Suspended && await HasLiveConnectionAsync(app.ClientId, cancellationToken);
    }

    private Task<bool> HasLiveConnectionAsync(string clientId, CancellationToken cancellationToken) =>
        db.AppConnections.AsNoTracking().AnyAsync(
            c => c.Status != AppConnectionStatus.Revoked && db.ConnectedApps.Any(a => a.Id == c.AppId && a.ClientId == clientId), cancellationToken);
}
