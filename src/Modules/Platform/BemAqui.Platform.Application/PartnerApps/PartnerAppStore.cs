using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>Tabelas dos aplicativos parceiros no catálogo (INT-06a-2) e o que a tela de cadastro da INT-11 lê e grava.</summary>
public interface IPartnerAppsDb
{
    DbSet<Tenant> Tenants { get; }

    DbSet<TenantDomain> TenantDomains { get; }

    DbSet<PlatformAdmin> PlatformAdmins { get; }

    DbSet<PartnerAppWithdrawal> PartnerAppWithdrawals { get; }

    DbSet<AuditEntry> AuditEntries { get; }

    Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade Database { get; }

    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    DbSet<PartnerApp> PartnerApps { get; }

    DbSet<PartnerAppSecret> PartnerAppSecrets { get; }

    DbSet<TenantPartnerApp> TenantPartnerApps { get; }

    /// <summary>Itens manuais do checklist de homologação (INT-17 CA 3).</summary>
    DbSet<PartnerAppChecklistMark> PartnerAppChecklistMarks { get; }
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
    /// <summary>Colunas que a foto usa (a carga a cada 30 s nunca lê o logo nem o contato técnico).</summary>
    public sealed record AppRow(Guid Id, string ClientId, string Name, PartnerAppStatus Status, string[] RedirectUris, string StartUrl, string WebhookUrl,
        string[] WebhookAllowedHosts, string[] AllowedScopes, string[] EventTypes, bool RequiresPairing, string Description, bool HasLogo);

    /// <summary>A consulta dos aplicativos da foto, projetada (público para o teste conferir o SQL).</summary>
    public static IQueryable<AppRow> AppsQuery(IPartnerAppsDb db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.PartnerApps.AsNoTracking().OrderBy(a => a.ClientId)
            .Select(a => new AppRow(a.Id, a.ClientId, a.Name, a.Status, a.RedirectUris, a.StartUrl, a.WebhookUrl, a.WebhookAllowedHosts, a.AllowedScopes, a.EventTypes,
                a.RequiresPairing, a.Description, a.Logo != null));
    }

    public async Task<IReadOnlyList<PartnerAppRecord>> LoadAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var apps = await AppsQuery(db).ToListAsync(cancellationToken);
        var secrets = (await db.PartnerAppSecrets.AsNoTracking().Where(s => s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now)).ToListAsync(cancellationToken))
            .ToLookup(s => s.PartnerAppId);
        return apps.Select(a => new PartnerAppRecord(a.ClientId, a.Name, Status(a.Status), a.RedirectUris, a.StartUrl, a.WebhookUrl, a.WebhookAllowedHosts, a.AllowedScopes,
                a.EventTypes, a.RequiresPairing,
                secrets[a.Id].Select(s => new AppSecretHash(s.SecretHash, s.ExpiresAt,
                    s.Environment == PartnerAppEnvironment.Production ? AppCredentialEnvironment.Production : AppCredentialEnvironment.Test)).ToList(),
                a.Description, a.HasLogo))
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
