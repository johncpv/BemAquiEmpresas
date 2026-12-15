using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Conecta;

public sealed record ConectaRegistrationRow(Guid Id, Guid ConectaEnvironmentId, string Host, string Status, string StatusLabel, DateTimeOffset RegisteredAt,
    DateTimeOffset? ConfirmedAt, DateTimeOffset? RotatedAt, DateTimeOffset? RevokedAt, DateTimeOffset? ConfirmBefore);

public sealed record ConectaRegistrationPage(bool Registered, bool LegacyConfigured, IReadOnlyList<string> Hosts, IReadOnlyList<ConectaRegistrationRow> Registrations);

/// <summary>
/// Plataforma → Conecta (INT-05 CA 13 a 20): registrar, rotacionar, confirmar de novo e revogar o registro deste ambiente no Conecta, e a prova de
/// domínio. Toda ação que mexe na credencial pede o 2FA de novo. Código, <c>proofId</c>, <c>binding</c>, token e hash nunca vão para auditoria ou log.
/// </summary>
public sealed class ConectaRegistrationService(
    IConectaRegistrationDb db,
    PlatformAuthService auth,
    IConectaRegistrationClient conecta,
    IConectaRegistrationState state,
    ISecretProtector secrets,
    IOptions<ConectaRegistrationOptions> options,
    BemAqui.BuildingBlocks.Integration.IAppDefinitions apps,
    TimeProvider clock)
{
    /// <summary>Limite por IP da prova de domínio (CA 15): 20 por minuto.</summary>
    public const string ProofRateLimitPolicy = "conecta-registration-proof";

    public const int ProofPerMinute = 20;

    public const string RefusedText = "Código de registro inválido, vencido ou de outro endereço. Gere um código novo no Conecta.";
    public const string UnreachableText = "Não consegui falar com o Conecta. Tente de novo em alguns minutos.";

    private ConectaRegistrationOptions Options => options.Value;

    public async Task<ConectaRegistrationPage> PageAsync(CancellationToken cancellationToken = default)
    {
        var hosts = await ActiveHosts().OrderBy(h => h).ToListAsync(cancellationToken);
        var rows = await db.ConectaRegistrations.AsNoTracking().OrderBy(r => r.Status == ConectaRegistrationStatus.Revoked ? 1 : 0).ThenByDescending(r => r.RegisteredAt)
            .ToListAsync(cancellationToken);
        return new ConectaRegistrationPage(rows.Any(r => r.Status != ConectaRegistrationStatus.Revoked), ConectaRegistrationRules.IsSecretHash(Options.ClientSecretHash?.Trim()),
            hosts, rows.Select(Row).ToList());
    }

    /// <summary>"Registrar no Conecta" ou "Rotacionar" (CA 14 e 16): 2FA, prova, chamada ao Conecta, gravação do hash pendente e confirmação.</summary>
    public async Task<Result<ConectaRegistrationRow>> RegisterAsync(Guid adminId, string? host, string? code, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var normalizedCode = ConectaRegistrationRules.NormalizeCode(code);
        if (normalizedCode is null)
        {
            return Error.Validation(Error.Codes.Validation, "Use o código de 12 letras e números gerado no Conecta (XXXX-XXXX-XXXX).",
                new Dictionary<string, string[]> { ["code"] = ["Use o código de 12 letras e números gerado no Conecta (XXXX-XXXX-XXXX)."] });
        }

        var normalizedHost = string.IsNullOrWhiteSpace(host) ? string.Empty : TenantDomain.Normalize(host);
        var tenantName = await (from d in db.TenantDomains
                                join t in db.Tenants on d.TenantId equals t.Id
                                where d.Host == normalizedHost && t.Status == TenantLifecycle.Active
                                select t.TradeName ?? t.LegalName).FirstOrDefaultAsync(cancellationToken);
        if (tenantName is null)
        {
            return Error.Validation(Error.Codes.Validation, "Escolha um endereço de empresa ativa deste ambiente.",
                new Dictionary<string, string[]> { ["host"] = ["Escolha um endereço de empresa ativa deste ambiente."] });
        }

        if ((await auth.VerifyStepUpAsync(adminId, totpCode, "conecta.register", ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        var now = clock.GetUtcNow();
        await db.ConectaRegistrationProofs.Where(p => p.ExpiresAt < now.AddDays(-1)).ExecuteDeleteAsync(cancellationToken);
        var proofId = OpaqueToken.New();
        var proof = new ConectaRegistrationProof
        {
            ProofHash = OpaqueToken.Hash(proofId),
            Host = normalizedHost,
            Binding = ConectaRegistrationRules.Binding(normalizedCode, proofId, normalizedHost),
            AdminId = adminId,
            CreatedAt = now,
            ExpiresAt = now + ConectaRegistrationProof.Lifetime,
        };
        db.ConectaRegistrationProofs.Add(proof);
        Audit("ConectaRegistrationStarted", normalizedHost, adminId, ip, new { host = normalizedHost });
        await db.SaveChangesAsync(cancellationToken);

        var call = await conecta.RegisterAsync(Options.RegistrationUrl, new ConectaRegisterRequest(normalizedCode, normalizedHost, proofId, Label(tenantName)), cancellationToken);
        proof.UsedAt ??= clock.GetUtcNow();
        if (!call.Ok || call.Value is not { } response)
        {
            Audit("ConectaRegistrationFailed", normalizedHost, adminId, ip, new { host = normalizedHost, error = call.ErrorCode });
            await db.SaveChangesAsync(cancellationToken);
            return call.ErrorCode switch
            {
                "unreachable" => Error.Unavailable("conecta_unreachable", UnreachableText),
                "domain_proof_failed" => Error.Validation("domain_proof_failed", "O Conecta não confirmou o endereço " + normalizedHost + ". Confira se o endereço escolhido abre este BemAqui Empresas."),
                _ => Error.Validation("registration_refused", RefusedText),
            };
        }

        if (Invalid(response) is { } invalid)
        {
            Audit("ConectaRegistrationFailed", normalizedHost, adminId, ip, new { host = normalizedHost, error = "invalid_response", detail = invalid });
            await db.SaveChangesAsync(cancellationToken);
            return Error.Validation("conecta_invalid_response", "A resposta do Conecta foi recusada (" + invalid + "). Fale com o suporte do BemAqui.");
        }

        var registration = await db.ConectaRegistrations.FirstOrDefaultAsync(r => r.ConectaEnvironmentId == response.EnvironmentId, cancellationToken);
        var rotation = registration is not null;
        if (registration is { Status: ConectaRegistrationStatus.Revoked } || (registration is not null && registration.Host != normalizedHost))
        {
            Audit("ConectaRegistrationFailed", normalizedHost, adminId, ip, new { host = normalizedHost, environment = response.EnvironmentId, error = "registration_mismatch" });
            await db.SaveChangesAsync(cancellationToken);
            return Error.Conflict("registration_mismatch", "Este ambiente do Conecta foi revogado aqui ou é de outro endereço. Gere um ambiente novo no Conecta.");
        }

        if (registration is null)
        {
            registration = new ConectaRegistration { ConectaEnvironmentId = response.EnvironmentId, Host = normalizedHost, RegisteredAt = now, RegisteredByAdminId = adminId };
            db.ConectaRegistrations.Add(registration);
        }

        registration.Receive(response.ClientSecretSha256.ToLowerInvariant(), secrets.Protect(SecretScope.Platform, SecretKind.ConectaConfirmToken, new Secret(response.ConfirmToken)),
            response.ConfirmBefore, response.StartUrl, response.RedirectUri, response.WebhookUrl, clock.GetUtcNow());
        Audit(rotation ? "ConectaRegistrationRotated" : "ConectaRegistrationRegistered", normalizedHost, adminId, ip, new { host = normalizedHost, environment = response.EnvironmentId });
        await db.SaveChangesAsync(cancellationToken);
        await state.RefreshAsync(cancellationToken);

        await ConfirmPendingAsync(registration, adminId, ip, cancellationToken);
        return Row(registration);
    }

    /// <summary>"Confirmar de novo" (CA 16), quando a confirmação não chegou ao Conecta.</summary>
    public async Task<Result<ConectaRegistrationRow>> ConfirmAsync(Guid adminId, Guid id, string? ip, CancellationToken cancellationToken = default)
    {
        var registration = await db.ConectaRegistrations.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (registration is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Registro não encontrado.");
        }

        if (!registration.AwaitingConfirmation)
        {
            return Error.Conflict(Error.Codes.Conflict, "Não há confirmação pendente neste registro.");
        }

        if (registration.ConfirmBefore <= clock.GetUtcNow())
        {
            return Error.Conflict("confirm_expired", "A confirmação venceu. Gere um código novo no Conecta (\"Rotacionar\") e registre de novo.");
        }

        return await ConfirmPendingAsync(registration, adminId, ip, cancellationToken)
            ? Row(registration)
            : Error.Unavailable("conecta_unreachable", UnreachableText);
    }

    /// <summary>"Revogar" (CA 19): 2FA, hashes apagados, cache recarregado. Não propaga ao Conecta.</summary>
    public async Task<Result<ConectaRegistrationRow>> RevokeAsync(Guid adminId, Guid id, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var registration = await db.ConectaRegistrations.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (registration is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Registro não encontrado.");
        }

        if (registration.Status == ConectaRegistrationStatus.Revoked)
        {
            return Error.Conflict(Error.Codes.Conflict, "Este registro já está revogado.");
        }

        if ((await auth.VerifyStepUpAsync(adminId, totpCode, "conecta.revoke", ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        registration.Revoke(adminId, clock.GetUtcNow());
        Audit("ConectaRegistrationRevoked", registration.Host, adminId, ip, new { host = registration.Host, environment = registration.ConectaEnvironmentId });
        await db.SaveChangesAsync(cancellationToken);
        await state.RefreshAsync(cancellationToken);
        return Row(registration);
    }

    /// <summary>
    /// Prova de domínio (CA 15): devolve o <c>binding</c> uma vez, se a prova existe pelo hash, não venceu, não foi usada e é deste host. Null em
    /// qualquer outro caso (404 sem corpo).
    /// </summary>
    public async Task<string?> ProofAsync(string? proofId, string requestHost, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(proofId) || proofId.Length > 64)
        {
            return null;
        }

        var hash = OpaqueToken.Hash(proofId);
        var host = TenantDomain.Normalize(requestHost);
        var now = clock.GetUtcNow();
        var taken = await db.ConectaRegistrationProofs
            .Where(p => p.ProofHash == hash && p.Host == host && p.UsedAt == null && p.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.UsedAt, now), cancellationToken);
        return taken == 1
            ? await db.ConectaRegistrationProofs.AsNoTracking().Where(p => p.ProofHash == hash).Select(p => p.Binding).FirstAsync(cancellationToken)
            : null;
    }

    private async Task<bool> ConfirmPendingAsync(ConectaRegistration registration, Guid adminId, string? ip, CancellationToken cancellationToken)
    {
        if (registration.ConfirmTokenCipher is null)
        {
            return false;
        }

        var token = secrets.Unprotect(SecretScope.Platform, SecretKind.ConectaConfirmToken, registration.ConfirmTokenCipher).Reveal();
        var call = await conecta.ConfirmAsync(Options.ConfirmUrl, registration.ConectaEnvironmentId, token, cancellationToken);
        if (!call.Ok)
        {
            Audit("ConectaRegistrationConfirmFailed", registration.Host, adminId, ip, new { host = registration.Host, environment = registration.ConectaEnvironmentId, error = call.ErrorCode });
            await db.SaveChangesAsync(cancellationToken);
            return false;
        }

        registration.Confirm(clock.GetUtcNow());
        Audit("ConectaRegistrationConfirmed", registration.Host, adminId, ip, new { host = registration.Host, environment = registration.ConectaEnvironmentId });
        await db.SaveChangesAsync(cancellationToken);
        await state.RefreshAsync(cancellationToken);
        return true;
    }

    private string? Invalid(ConectaRegisterResponse response)
    {
        if (response.EnvironmentId == Guid.Empty || !string.Equals(response.ClientId, apps.Conecta.ClientId, StringComparison.Ordinal))
        {
            return "ambiente ou cliente";
        }

        if (!ConectaRegistrationRules.IsSecretHash(response.ClientSecretSha256))
        {
            return "hash";
        }

        if (string.IsNullOrEmpty(response.ConfirmToken) || response.ConfirmToken.Length > 128)
        {
            return "token";
        }

        return ConectaRegistrationRules.CheckUrl(response.StartUrl, Options.TrustedHostSuffix)
            ?? ConectaRegistrationRules.CheckUrl(response.RedirectUri, Options.TrustedHostSuffix)
            ?? ConectaRegistrationRules.CheckUrl(response.WebhookUrl, Options.TrustedHostSuffix);
    }

    private IQueryable<string> ActiveHosts() =>
        from d in db.TenantDomains
        join t in db.Tenants on d.TenantId equals t.Id
        where t.Status == TenantLifecycle.Active
        select d.Host;

    private static string Label(string name) => name.Length > 120 ? name[..120] : name;

    private void Audit(string action, string host, Guid adminId, string? ip, object details) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "ConectaRegistration",
            EntityId = host,
            Action = action,
            UserId = adminId,
            At = clock.GetUtcNow(),
            Ip = ip,
            Origin = "Plataforma",
            Changes = JsonSerializer.Serialize(details),
        });

    public static ConectaRegistrationRow Row(ConectaRegistration r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var (status, label) = r.Status == ConectaRegistrationStatus.Revoked ? ("Revoked", "Revogado")
            : r.AwaitingConfirmation ? ("Pending", "Confirmação pendente")
            : ("Active", "Ativo");
        return new ConectaRegistrationRow(r.Id, r.ConectaEnvironmentId, r.Host, status, label, r.RegisteredAt, r.ConfirmedAt, r.RotatedAt, r.RevokedAt, r.ConfirmBefore);
    }
}
