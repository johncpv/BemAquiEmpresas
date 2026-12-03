using BemAqui.BuildingBlocks.Integration;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>Tabelas dos aplicativos parceiros no catálogo (INT-06a-2; a tela de cadastro é da INT-11).</summary>
public interface IPartnerAppsDb
{
    DbSet<PartnerApp> PartnerApps { get; }

    DbSet<PartnerAppSecret> PartnerAppSecrets { get; }

    DbSet<TenantPartnerApp> TenantPartnerApps { get; }
}

/// <summary>Leitura do catálogo para a foto em memória. Os testes trocam por um repositório falso (catálogo fora do ar, CA 3).</summary>
public interface IPartnerAppStore
{
    Task<IReadOnlyList<PartnerAppRecord>> LoadAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>
/// Os aplicativos com os hashes ainda válidos (nem revogados nem vencidos). O vencimento de cada hash segue na definição e é conferido de novo na hora da
/// autenticação (sobreposição de 24 h, CA 10).
/// </summary>
public sealed class CatalogPartnerAppStore(IPartnerAppsDb db) : IPartnerAppStore
{
    public async Task<IReadOnlyList<PartnerAppRecord>> LoadAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var apps = await db.PartnerApps.AsNoTracking().OrderBy(a => a.ClientId).ToListAsync(cancellationToken);
        var secrets = (await db.PartnerAppSecrets.AsNoTracking().Where(s => s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now)).ToListAsync(cancellationToken))
            .ToLookup(s => s.PartnerAppId);
        return apps.Select(a => new PartnerAppRecord(a.ClientId, a.Name, Status(a.Status), a.RedirectUris, a.StartUrl, a.WebhookUrl, a.WebhookAllowedHosts, a.AllowedScopes,
                a.EventTypes, a.RequiresPairing,
                secrets[a.Id].Select(s => new AppSecretHash(s.SecretHash, s.ExpiresAt,
                    s.Environment == PartnerAppEnvironment.Production ? AppCredentialEnvironment.Production : AppCredentialEnvironment.Test)).ToList()))
            .ToList();
    }

    private static AppStatus Status(PartnerAppStatus status) => status switch
    {
        PartnerAppStatus.Homologated => AppStatus.Homologated,
        PartnerAppStatus.Suspended => AppStatus.Suspended,
        PartnerAppStatus.Testing => AppStatus.Testing,
        PartnerAppStatus.Certifying => AppStatus.Certifying,
        _ => AppStatus.Draft,
    };
}
