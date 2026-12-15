using BemAqui.BuildingBlocks.Integration;
using BemAqui.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Parte do Identity na evidência do checklist de homologação (INT-17, itens 1 e 2): conexão desconectada e renovação do token, inclusive depois de o token de
/// acesso vencer. Só leitura, no banco da empresa de teste; os tokens saem em 30 dias, então a evidência é dos últimos 30 dias.
/// </summary>
public sealed class PartnerConnectionEvidence(IIdentityDb db) : IPartnerEvidenceSource
{
    /// <summary>Teto de tokens lidos (empresa de teste, 30 dias).</summary>
    public const int MaxTokens = 2000;

    public async Task<IReadOnlyList<PartnerEvidence>> CollectAsync(string clientId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        var appId = await db.ConnectedApps.AsNoTracking().Where(a => a.ClientId == clientId).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken);
        if (appId is null)
        {
            return [];
        }

        var facts = new List<PartnerEvidence>();
        var revoked = await db.AppConnections.AsNoTracking().Where(c => c.AppId == appId && c.RevokedAt != null && c.RevokedAt >= since)
            .MaxAsync(c => c.RevokedAt, cancellationToken);
        if (revoked is { } at)
        {
            facts.Add(new PartnerEvidence(PartnerEvidenceCodes.ConnectionRevoked, at, "Conexão desconectada"));
        }

        var tokens = await (from t in db.AppTokens.AsNoTracking()
                            join c in db.AppConnections.AsNoTracking() on t.ConnectionId equals c.Id
                            where c.AppId == appId && t.CreatedAt >= since
                            orderby t.CreatedAt descending
                            select new TokenRow(t.FamilyId, t.Kind, t.CreatedAt, t.ExpiresAt, t.ReplacedAt))
            .Take(MaxTokens).ToListAsync(cancellationToken);
        var refreshed = tokens.Where(t => t.Kind == AppTokenKind.Refresh && t.ReplacedAt is not null).Max(t => t.ReplacedAt);
        if (refreshed is { } r)
        {
            facts.Add(new PartnerEvidence(PartnerEvidenceCodes.TokenRefreshed, r, "POST /api/v1/oauth/token (refresh_token)"));
        }

        if (RefreshedAfterExpiry(tokens) is { } late)
        {
            facts.Add(new PartnerEvidence(PartnerEvidenceCodes.TokenRefreshedAfterExpiry, late, "POST /api/v1/oauth/token (refresh_token) depois de o acesso vencer"));
        }

        return facts;
    }

    public sealed record TokenRow(Guid FamilyId, AppTokenKind Kind, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ReplacedAt);

    /// <summary>
    /// Renovou depois de o acesso vencer (pura): a renovação mais recente em que o último token de acesso da mesma família, emitido antes dela, já tinha vencido.
    /// É o caminho do aplicativo que recebe 401 por token vencido e renova sozinho.
    /// </summary>
    public static DateTimeOffset? RefreshedAfterExpiry(IReadOnlyList<TokenRow> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        DateTimeOffset? found = null;
        foreach (var family in tokens.GroupBy(t => t.FamilyId))
        {
            var access = family.Where(t => t.Kind == AppTokenKind.Access).OrderBy(t => t.CreatedAt).ToList();
            foreach (var refresh in family.Where(t => t.Kind == AppTokenKind.Refresh && t.ReplacedAt is not null))
            {
                var at = refresh.ReplacedAt!.Value;
                var last = access.LastOrDefault(a => a.CreatedAt < at);
                if (last is not null && last.ExpiresAt <= at && (found is null || at > found))
                {
                    found = at;
                }
            }
        }

        return found;
    }
}
