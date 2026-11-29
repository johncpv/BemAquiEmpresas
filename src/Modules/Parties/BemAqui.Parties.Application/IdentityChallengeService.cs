using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.WhatsApp;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary>Desafio criado: o id, o canal e o destino mascarado (nunca o completo).</summary>
public sealed record IdentityChallengeStarted(Guid ChallengeId, string Channel, string MaskedDestination);

/// <summary>Resultado da conferência: conferiu, tentativas restantes, ou o desafio venceu (vencido, usado ou morto: 410).</summary>
public sealed record IdentityVerification(bool Verified, int AttemptsLeft, bool Gone);

/// <summary>
/// Código de identidade (INT-04 CA 12 e 13, decisão do PO 1): o aplicativo pede um código de 6 dígitos que vai ao e-mail ou ao telefone que já está no
/// cadastro e <b>não</b> veio de aplicativo; o cliente diz o código ao atendente e o aplicativo confere. Até 3 desafios por cliente e 20 por aplicativo por
/// hora (por aplicativo, não por conexão: reconectar não zera a conta; a contagem e a gravação andam juntas sob trava, então pedidos paralelos não
/// furam o limite); cada desafio vale 10 min e aceita 5 tentativas, comparadas em tempo constante. Desafio e conferência vão para a auditoria do cliente; o código
/// nunca vai para log, auditoria nem resposta (no <c>email_logs</c>, só até o envio).
/// </summary>
public sealed class IdentityChallengeService(
    IPartiesDb db, IEmailSender email, IWhatsAppSender whatsapp, IAuditWriter audit, ConnectedAppContext app, IdentityCodePepper pepper, TimeProvider clock)
{
    public const string Template = "identity-code";
    public const string PhoneUnavailableMessage = "O envio do código pelo WhatsApp não está disponível agora para este telefone. Use o e-mail.";
    public const int PerCustomerPerHour = 3;
    public const int PerAppPerHour = 20;
    public const string NoVerifiedContactCode = "no_verified_contact";
    public const string ChannelUnavailableCode = "channel_unavailable";
    public const string ExpiredCode = "identity_challenge_expired";

    /// <summary>Espera até a vaga mais próxima quando o limite por hora estoura (para o <c>Retry-After</c>).</summary>
    public sealed record Limited(TimeSpan RetryAfter);

    public async Task<(Result<IdentityChallengeStarted> Result, Limited? Limit)> StartAsync(Guid partyId, string? channel, CancellationToken cancellationToken = default)
    {
        var grant = app.Current ?? throw new InvalidOperationException("Código de identidade fora de uma chamada de aplicativo.");
        var kind = channel?.Trim().ToLowerInvariant() switch
        {
            "email" => IdentityChallengeChannel.Email,
            "phone" => IdentityChallengeChannel.Phone,
            _ => (IdentityChallengeChannel?)null,
        };
        if (kind is null)
        {
            const string message = "Informe o canal: email ou phone.";
            return (Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["channel"] = [message] }), null);
        }

        var party = await db.Parties.AsNoTracking().Where(p => p.Id == partyId)
            .Select(p => new { p.LegalName, p.Email, p.Phone, p.EmailSetByApp, p.PhoneSetByApp }).FirstOrDefaultAsync(cancellationToken);
        if (party is null)
        {
            return (Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage), null);
        }

        var destination = kind == IdentityChallengeChannel.Email
            ? party.EmailSetByApp ? null : party.Email
            : party.PhoneSetByApp ? null : party.Phone;
        if (string.IsNullOrWhiteSpace(destination))
        {
            var what = kind == IdentityChallengeChannel.Email ? "e-mail" : "telefone";
            return (Error.Validation(NoVerifiedContactCode, $"O cliente não tem {what} confirmado no ERP para receber o código."), null);
        }

        // ATD-06a CA 10: pelo telefone, o código sai pela mensagem de autenticação do WhatsApp do Conecta (fora do opt-in de avisos, com os tetos do dia).
        string? phone = null;
        if (kind == IdentityChallengeChannel.Phone)
        {
            phone = WhatsAppRules.E164(destination);
            if (phone is null || await whatsapp.UnavailableReasonAsync(cancellationToken) is not null)
            {
                return (Error.Validation(ChannelUnavailableCode, PhoneUnavailableMessage), null);
            }
        }

        // Contagem e gravação na mesma transação, sob trava por cliente e por aplicativo (sempre nessa ordem, sem ciclo): dois pedidos simultâneos no
        // último lugar não passam os dois. A trava vale até o commit, que acontece depois da auditoria.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAsync("parties.identity_challenge.party:" + partyId.ToString("N"), cancellationToken);
        await LockAsync("parties.identity_challenge.app:" + grant.AppId.ToString("N"), cancellationToken);
        var now = clock.GetUtcNow();
        var since = now - TimeSpan.FromHours(1);
        var recentForParty = await db.IdentityChallenges.AsNoTracking().Where(c => c.PartyId == partyId && c.CreatedAt > since).Select(c => c.CreatedAt).ToListAsync(cancellationToken);
        var recentForApp = await db.IdentityChallenges.AsNoTracking().Where(c => c.AppId == grant.AppId && c.CreatedAt > since).Select(c => c.CreatedAt)
            .ToListAsync(cancellationToken);
        if (recentForParty.Count >= PerCustomerPerHour || recentForApp.Count >= PerAppPerHour)
        {
            var oldest = (recentForParty.Count >= PerCustomerPerHour ? recentForParty : recentForApp).Min();
            return (Error.TooManyRequests("rate_limited", "Muitos códigos pedidos. Tente de novo mais tarde."), new Limited(oldest + TimeSpan.FromHours(1) - now));
        }

        var code = IdentityChallenge.NewCode();
        var challenge = IdentityChallenge.Create(partyId, kind.Value, grant.AppId, grant.ConnectionId, code, pepper.Key, now);
        db.IdentityChallenges.Add(challenge);
        var firstName = party.LegalName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (phone is not null)
        {
            var sent = await whatsapp.EnqueueAsync(new WhatsAppRequest(phone, WhatsAppTemplates.IdentityCode,
                new Dictionary<string, string?> { ["first_name"] = firstName, ["code"] = code }, "identity-code:" + challenge.Id.ToString("N"), nameof(Party), partyId,
                NotAfter: now + IdentityChallenge.Lifetime), cancellationToken);
            if (sent.Status != WhatsAppStatus.Pending)
            {
                // Teto do dia, Conecta caiu no meio ou o telefone pediu para sair: nada é gravado (a transação não fecha).
                return (Error.Validation(ChannelUnavailableCode, PhoneUnavailableMessage), null);
            }
        }
        else
        {
            email.Enqueue(Template, destination, new Dictionary<string, object?>
            {
                ["first_name"] = firstName, ["code"] = code, ["minutes"] = (int)IdentityChallenge.Lifetime.TotalMinutes,
            }, nameof(Party), partyId);
        }

        var channelName = phone is null ? "email" : "phone";
        var masked = phone is null ? IntegrationData.MaskEmail(destination) : IntegrationData.MaskPhone(destination);
        await audit.RecordEventAsync(nameof(Party), partyId.ToString(), AuditActions.IdentityChallenge,
            new Dictionary<string, object?> { ["challengeId"] = challenge.Id, ["channel"] = channelName, ["destination"] = masked }, cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return (new IdentityChallengeStarted(challenge.Id, channelName, masked), null);
    }

    /// <summary>
    /// Confere (CA 13): cada chamada gasta uma tentativa antes de comparar (atômico: chamadas paralelas não ganham tentativas extras); na 5ª errada o desafio
    /// morre. Desafio de outro cliente, de outro aplicativo ou inexistente: null (404).
    /// </summary>
    public async Task<IdentityVerification?> VerifyAsync(Guid partyId, Guid challengeId, string? code, CancellationToken cancellationToken = default)
    {
        var grant = app.Current ?? throw new InvalidOperationException("Código de identidade fora de uma chamada de aplicativo.");
        var challenge = await db.IdentityChallenges.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == challengeId && c.PartyId == partyId && c.AppId == grant.AppId, cancellationToken);
        if (challenge is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var consumed = challenge.Status == IdentityChallengeStatus.Pending && !challenge.IsExpired(now)
            ? await db.IdentityChallenges.Where(c => c.Id == challengeId && c.Status == IdentityChallengeStatus.Pending && c.Attempts < IdentityChallenge.MaxAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), cancellationToken)
            : 0;
        IdentityVerification outcome;
        if (consumed == 0)
        {
            outcome = new IdentityVerification(false, 0, true);
        }
        else if (challenge.Matches(code, pepper.Key))
        {
            var verified = await db.IdentityChallenges.Where(c => c.Id == challengeId && c.Status == IdentityChallengeStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, IdentityChallengeStatus.Verified).SetProperty(c => c.VerifiedAt, now), cancellationToken);
            outcome = verified == 1 ? new IdentityVerification(true, 0, false) : new IdentityVerification(false, 0, true);
        }
        else
        {
            var attempts = await db.IdentityChallenges.AsNoTracking().Where(c => c.Id == challengeId).Select(c => c.Attempts).FirstAsync(cancellationToken);
            var left = Math.Max(0, IdentityChallenge.MaxAttempts - attempts);
            if (left == 0)
            {
                await db.IdentityChallenges.Where(c => c.Id == challengeId && c.Status == IdentityChallengeStatus.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, IdentityChallengeStatus.Dead), cancellationToken);
            }

            outcome = new IdentityVerification(false, left, false);
        }

        await audit.RecordEventAsync(nameof(Party), partyId.ToString(), AuditActions.IdentityVerification, new Dictionary<string, object?>
        {
            ["challengeId"] = challengeId, ["verified"] = outcome.Verified, ["attemptsLeft"] = outcome.AttemptsLeft, ["expired"] = outcome.Gone,
        }, cancellationToken);
        return outcome;
    }

    /// <summary>Retenção (revisão de segurança do INT-04): desafio vencido ou encerrado (conferido ou morto) há mais de 24 h é apagado; a trilha fica na auditoria.</summary>
    public static readonly TimeSpan PurgeAfter = TimeSpan.FromHours(24);

    /// <summary>Conferido ou morto encerra antes de vencer; o encerrado sai 24 h depois de conferido ou, sem essa data (morto), 24 h depois de vencer.</summary>
    public static Task<int> PurgeAsync(IPartiesDb db, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var limit = now - PurgeAfter;
        return db.IdentityChallenges.Where(c => c.ExpiresAt < limit || c.VerifiedAt < limit).ExecuteDeleteAsync(cancellationToken);
    }

    private Task<List<int>> LockAsync(string key, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))) AS l").ToListAsync(cancellationToken);
}
