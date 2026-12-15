using BemAqui.BuildingBlocks.Integration;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>
/// Aba Credenciais (INT-11 CA 12 a 15): gerar, trocar e revogar o segredo por ambiente, sempre com 2FA de novo e com a linha do aplicativo travada
/// (<c>FOR UPDATE</c>) para duas chamadas ao mesmo tempo nunca deixarem dois segredos "primeiros". O segredo sai uma vez, na resposta; no banco só o SHA-256.
/// Nada do segredo ou do hash vai para auditoria, log, argumento de job ou leitura.
/// </summary>
public sealed class PartnerAppCredentialService(PartnerAppSupport support)
{
    public static Error NotAllowed { get; } = Error.Conflict("partner_app_credential_not_allowed", "Esta credencial não pode ser gerada na situação atual do aplicativo.");

    public static Error Exists { get; } = Error.Conflict("partner_app_credential_exists", "Este ambiente já tem um segredo valendo. Use \"Trocar segredo\".");

    public static Error SecretNotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Segredo não encontrado.");

    private IPartnerAppsDb Db => support.Db;

    public async Task<Result<IReadOnlyList<PartnerAppSecretRow>>> ListAsync(string clientId, CancellationToken cancellationToken = default)
    {
        var app = await support.ReadAsync(clientId, cancellationToken);
        if (app is null)
        {
            return PartnerAppSupport.NotFound;
        }

        var now = support.Now;
        var rows = await Db.PartnerAppSecrets.AsNoTracking().Where(s => s.PartnerAppId == app.Id).OrderByDescending(s => s.CreatedAt)
            .Select(s => new { s.Id, s.Environment, s.CreatedAt, s.CreatedByAdminId, s.ExpiresAt, s.RevokedAt }).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.CreatedByAdminId).OfType<Guid>().Distinct().ToList();
        var emails = await Db.PlatformAdmins.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Email, cancellationToken);
        return rows.Select(r => new PartnerAppSecretRow(r.Id, PartnerAppSecretFormat.Label(r.Id), r.Environment.ToString(), r.CreatedAt,
                r.CreatedByAdminId is { } by && emails.TryGetValue(by, out var email) ? email : null, r.ExpiresAt, r.RevokedAt,
                r.RevokedAt is not null ? "Revoked" : r.ExpiresAt is { } until ? until > now ? "Overlap" : "Expired" : "Active"))
            .ToList();
    }

    /// <summary>"Gerar credencial" (CA 12): só sem segredo vivo no ambiente, e quem decide é o servidor, com a linha travada.</summary>
    public async Task<Result<PartnerAppSecretIssued>> GenerateAsync(Guid adminId, string clientId, string? environment, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (!TryEnvironment(environment, out var env) || !PartnerAppLifecycle.CanGenerate(current.Status, env))
        {
            return NotAllowed;
        }

        if (await HasLiveAsync(current.Id, env, cancellationToken))
        {
            return Exists;
        }

        if (await support.StepUpAsync(adminId, totpCode, PartnerAppLifecycle.ActionGenerate, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        string secret;
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var app = await support.LockAsync(current.Id, cancellationToken);
            if (app is null || !PartnerAppLifecycle.CanGenerate(app.Status, env))
            {
                return NotAllowed;
            }

            if (await HasLiveAsync(app.Id, env, cancellationToken))
            {
                return Exists;
            }

            secret = PartnerAppSecretFormat.New(env);
            var row = new PartnerAppSecret
            {
                PartnerAppId = app.Id, Environment = env, SecretHash = PartnerAppSecretFormat.Hash(secret), CreatedAt = support.Now, CreatedByAdminId = adminId,
            };
            Db.PartnerAppSecrets.Add(row);
            support.Audit(app, "PartnerAppCredentialGenerated", adminId, ip, new { clientId = app.ClientId, environment = env.ToString(), secretId = row.Id });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await support.RefreshAsync(_ => true, cancellationToken);
        return new PartnerAppSecretIssued(current.ClientId, env.ToString(), secret, null, null);
    }

    /// <summary>
    /// "Trocar segredo" (CA 13): nasce um segredo novo e o anterior vale mais 24 h; no máximo dois vivos por ambiente (o mais antigo para na hora). Vale em Em
    /// teste, Em homologação, Homologado e Suspenso, sempre sobre um ambiente que já tem segredo vivo.
    /// </summary>
    public async Task<Result<PartnerAppSecretIssued>> RotateAsync(Guid adminId, string clientId, string? environment, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (!TryEnvironment(environment, out var env) || !PartnerAppLifecycle.CanRotate(current.Status) || !await HasLiveAsync(current.Id, env, cancellationToken))
        {
            return NotAllowed;
        }

        if (await support.StepUpAsync(adminId, totpCode, PartnerAppLifecycle.ActionRotate, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        string secret;
        string newHash;
        DateTimeOffset previousUntil;
        List<string> stopped;
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var app = await support.LockAsync(current.Id, cancellationToken);
            var now = support.Now;
            var live = app is null
                ? []
                : (await Db.PartnerAppSecrets.Where(s => s.PartnerAppId == app.Id && s.Environment == env && s.RevokedAt == null).ToListAsync(cancellationToken))
                    .Where(s => s.IsLive(now)).OrderByDescending(s => s.CreatedAt).ToList();
            if (app is null || !PartnerAppLifecycle.CanRotate(app.Status) || live.Count == 0)
            {
                return NotAllowed;
            }

            var previous = live[0];
            previousUntil = previous.ExpiresAt is { } until && until < now + PartnerAppSecret.RotationOverlap ? until : now + PartnerAppSecret.RotationOverlap;
            previous.ExpiresAt = previousUntil;
            stopped = [];
            foreach (var older in live.Skip(1))
            {
                older.RevokedAt = now; // no máximo dois vivos: o mais antigo para agora
                older.RevokedByAdminId = adminId;
                stopped.Add(older.SecretHash);
            }

            secret = PartnerAppSecretFormat.New(env);
            newHash = PartnerAppSecretFormat.Hash(secret);
            var row = new PartnerAppSecret { PartnerAppId = app.Id, Environment = env, SecretHash = newHash, CreatedAt = now, CreatedByAdminId = adminId };
            Db.PartnerAppSecrets.Add(row);
            support.Audit(app, "PartnerAppSecretRotated", adminId, ip, new
            {
                clientId = app.ClientId, environment = env.ToString(), secretId = row.Id, previousId = previous.Id, previousValidUntil = previousUntil,
                stoppedNow = live.Skip(1).Select(s => s.Id).ToList(),
            });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var applied = await support.RefreshAsync(snapshot => Reflects(snapshot, current.ClientId, env, present: newHash, absent: stopped), cancellationToken);
        return new PartnerAppSecretIssued(current.ClientId, env.ToString(), secret, previousUntil, applied);
    }

    /// <summary>
    /// "Revogar" (CA 13): em qualquer situação, para na hora, sem sobreposição. O segredo tem de ser deste aplicativo: de outro, inexistente ou já revogado
    /// responde 404, igual. Não derruba os acessos já emitidos (a tela oferece "Suspender também").
    /// </summary>
    public async Task<Result<PartnerAppRevokeResult>> RevokeAsync(Guid adminId, string clientId, Guid secretId, string? reason, string? totpCode, string? ip,
        CancellationToken cancellationToken = default)
    {
        var current = await support.ReadAsync(clientId, cancellationToken);
        if (current is null)
        {
            return PartnerAppSupport.NotFound;
        }

        if (!await Db.PartnerAppSecrets.AnyAsync(s => s.Id == secretId && s.PartnerAppId == current.Id && s.RevokedAt == null, cancellationToken))
        {
            return SecretNotFound;
        }

        if (PartnerAppSupport.ReasonProblem(reason, required: true) is { } reasonProblem)
        {
            return reasonProblem;
        }

        if (await support.StepUpAsync(adminId, totpCode, PartnerAppLifecycle.ActionRevoke, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        string hash;
        PartnerAppEnvironment env;
        await using (var transaction = await Db.Database.BeginTransactionAsync(cancellationToken))
        {
            var app = await support.LockAsync(current.Id, cancellationToken);
            var secret = app is null
                ? null
                : await Db.PartnerAppSecrets.FirstOrDefaultAsync(s => s.Id == secretId && s.PartnerAppId == app.Id && s.RevokedAt == null, cancellationToken);
            if (app is null || secret is null)
            {
                return SecretNotFound;
            }

            secret.RevokedAt = support.Now;
            secret.RevokedByAdminId = adminId;
            hash = secret.SecretHash;
            env = secret.Environment;
            support.Audit(app, "PartnerAppSecretRevoked", adminId, ip,
                new { clientId = app.ClientId, environment = env.ToString(), secretId = secret.Id, reason = PartnerAppSupport.CleanReason(reason) });
            await Db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var applied = await support.RefreshAsync(snapshot => Reflects(snapshot, current.ClientId, env, present: null, absent: [hash]), cancellationToken);
        return new PartnerAppRevokeResult(applied);
    }

    /// <summary>A foto deste processo já tem o hash novo (quando a definição carrega) e não tem nenhum dos parados.</summary>
    private static bool Reflects(IReadOnlyList<AppDefinition> snapshot, string clientId, PartnerAppEnvironment env, string? present, IReadOnlyCollection<string> absent)
    {
        var definition = snapshot.FirstOrDefault(d => d.ClientId == clientId);
        var hashes = definition?.SecretHashes.Select(h => h.Hash).ToHashSet(StringComparer.Ordinal) ?? [];
        return !absent.Any(hashes.Contains) && (present is null || definition is null || hashes.Contains(present));
    }

    private async Task<bool> HasLiveAsync(Guid appId, PartnerAppEnvironment env, CancellationToken cancellationToken)
    {
        var now = support.Now;
        return await Db.PartnerAppSecrets.AnyAsync(s => s.PartnerAppId == appId && s.Environment == env && s.RevokedAt == null && (s.ExpiresAt == null || s.ExpiresAt > now),
            cancellationToken);
    }

    private static bool TryEnvironment(string? value, out PartnerAppEnvironment environment)
    {
        environment = default;
        return value switch
        {
            "test" or "Test" => (environment = PartnerAppEnvironment.Test) == PartnerAppEnvironment.Test,
            "production" or "Production" => (environment = PartnerAppEnvironment.Production) == PartnerAppEnvironment.Production,
            _ => false,
        };
    }
}
