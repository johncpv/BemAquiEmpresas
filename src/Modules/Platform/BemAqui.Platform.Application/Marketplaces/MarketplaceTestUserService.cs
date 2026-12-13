using System.Security.Cryptography;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Secret = BemAqui.SharedKernel.Secret;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>Um usuário de teste da lista "usuários de teste criados" (MKT-000b1): nunca a senha.</summary>
public sealed record MarketplaceTestUserRow(Guid Id, string ExternalUserId, string Nickname, string Kind, DateTimeOffset CreatedAt);

/// <summary>
/// A seção "Usuários de teste" de um canal (MKT-000b1): se o conector cria, o limite do canal, quantos faltam pela contagem local, a situação do aplicativo, se
/// dá para criar agora (e, se não, o motivo pronto para a tela) e a lista.
/// </summary>
public sealed record MarketplaceTestUsersView(
    string Channel,
    string ChannelName,
    bool Supported,
    int Limit,
    int Remaining,
    string? AppStatus,
    bool CanCreate,
    string? BlockedReason,
    IReadOnlyList<MarketplaceTestUserRow> Users);

/// <summary>Início da autorização do dono do aplicativo: só a URL da página do canal e a validade. O cookie de início vai no cabeçalho, nunca no corpo.</summary>
public sealed record MarketplaceTestUserStartResponse(string AuthorizationUrl, DateTimeOffset ExpiresAt);

/// <summary>O início pronto: a resposta e o valor do cookie de início (cifrado, com o verificador do PKCE), que o endpoint põe no navegador.</summary>
public sealed record MarketplaceTestUserStarted(MarketplaceTestUserStartResponse Response, string Binding)
{
    public override string ToString() => "MarketplaceTestUserStarted";
}

/// <summary>"Criar usuário de teste" na volta do canal: o <c>code</c> e o <c>state</c> que vieram no endereço, o tipo escolhido e o código do 2FA.</summary>
public sealed record MarketplaceTestUserInput(string? Code, string? State, string? Kind, string? TotpCode)
{
    /// <summary>Nunca o código do canal, o state nem o 2FA na representação.</summary>
    public override string ToString() => "MarketplaceTestUserInput { kind = " + Kind + " }";
}

/// <summary>
/// O usuário de teste criado (MKT-000b1): id, apelido e <b>senha</b>, que aparecem uma única vez nesta resposta e não são gravados (a senha nunca). Também o
/// tipo e quantos ainda faltam.
/// </summary>
public sealed record MarketplaceTestUserCreatedResponse(Guid Id, string ExternalUserId, string Nickname, string Password, string Kind, int Remaining)
{
    /// <summary>Nunca a senha na representação.</summary>
    public override string ToString() => "MarketplaceTestUserCreatedResponse { user = " + ExternalUserId + " }";
}

/// <summary>
/// O <c>state</c> da autorização do dono do aplicativo (MKT-000b1) e o cookie de início, cifrados e assinados pelo Data Protection com propósitos próprios e
/// validade de 10 minutos. O <c>state</c> leva o operador, o canal e 256 bits aleatórios; o cookie leva o mesmo e o verificador do PKCE, que nunca sai do
/// navegador do operador e do servidor (não vai na URL). O roteador do host de integrações reconhece este <c>state</c> e devolve a pessoa à plataforma.
/// </summary>
public sealed class MarketplaceOwnerStateCodec(IDataProtectionProvider provider)
{
    public const string StatePurpose = "bemaqui.platform.marketplace-owner-state.v1";
    public const string BindingPurpose = "bemaqui.platform.marketplace-owner-binding.v1";
    public const int MaxLength = 1024;

    /// <summary>Validade do início: a pessoa autoriza no canal e volta dentro dela.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public sealed record StatePayload(Guid AdminId, string Channel, string Nonce);

    public sealed record BindingPayload(Guid AdminId, string Channel, string Nonce, Secret? Verifier)
    {
        public override string ToString() => "BindingPayload";
    }

    private ITimeLimitedDataProtector State => provider.CreateProtector(StatePurpose).ToTimeLimitedDataProtector();

    private ITimeLimitedDataProtector Binding => provider.CreateProtector(BindingPurpose).ToTimeLimitedDataProtector();

    public static string NewNonce() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public string CreateState(Guid adminId, string channel, string nonce, DateTimeOffset expiresAt) =>
        State.Protect(string.Join('|', adminId.ToString("N"), channel, nonce), expiresAt);

    public string CreateBinding(Guid adminId, string channel, string nonce, Secret? verifier, DateTimeOffset expiresAt) =>
        Binding.Protect(string.Join('|', adminId.ToString("N"), channel, nonce, verifier?.Reveal() ?? string.Empty), expiresAt);

    /// <summary>O conteúdo do <c>state</c>, ou nulo se foi adulterado, venceu, é de outro propósito (o da conta da empresa, por exemplo) ou está fora da forma.</summary>
    public StatePayload? ReadState(string? state)
    {
        var parts = Unprotect(State, state, 3);
        return parts is not null && Guid.TryParseExact(parts[0], "N", out var admin) && MarketplaceAppRules.IsChannel(parts[1]) && parts[2].Length == 43
            ? new StatePayload(admin, parts[1], parts[2])
            : null;
    }

    public BindingPayload? ReadBinding(string? binding)
    {
        var parts = Unprotect(Binding, binding, 4);
        return parts is not null && Guid.TryParseExact(parts[0], "N", out var admin) && MarketplaceAppRules.IsChannel(parts[1]) && parts[2].Length == 43
            ? new BindingPayload(admin, parts[1], parts[2], parts[3].Length == 0 ? null : new Secret(parts[3]))
            : null;
    }

    private static string[]? Unprotect(ITimeLimitedDataProtector protector, string? value, int count)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength)
        {
            return null;
        }

        try
        {
            var parts = protector.Unprotect(value, out _).Split('|');
            return parts.Length == count ? parts : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// Plataforma → Canais de venda → "Criar usuário de teste" (MKT-000b1). O canal não tem tela para isso: a criação é uma chamada de API com o token da conta dona
/// do aplicativo, e a resposta traz a senha uma única vez. Só o operador da plataforma usa. O fluxo: "Autorizar no canal" (sem efeito; confere o aplicativo, o
/// conector e o limite), a pessoa entra no canal com a conta dona do aplicativo, volta pelo roteador do host de integrações e confirma o tipo com o 2FA; o
/// acesso do dono vive só nessa chamada. Grava só o id, o apelido, o tipo e quem criou, para a lista e o limite; audita no catálogo (quem, quando, canal e id,
/// nunca a senha). Aplicativo em Rascunho, pausado ou sem segredo e conector sem a capacidade recusam com 409.
/// </summary>
public sealed class MarketplaceTestUserService(
    IMarketplaceCatalogDb db,
    PlatformAuthService auth,
    IMarketplaceChannelInfo channels,
    IMarketplaceTestUsers testUsers,
    MarketplaceOwnerStateCodec codec,
    TimeProvider clock)
{
    public const string CreateAction = "marketplace_test_user.create";
    public const string RemoveAction = "marketplace_test_user.remove";

    /// <summary>Teto do <c>code</c> do canal aceito na volta (o mesmo da conexão de conta).</summary>
    public const int CodeMaxLength = 2048;

    public static Error InvalidState { get; } = Error.Validation("invalid_state",
        "Esta autorização não vale mais (venceu, já foi usada ou foi aberta em outro navegador). Clique em \"Criar usuário de teste\" e autorize de novo.");

    public static Error NotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Canal não encontrado.");

    public async Task<Result<MarketplaceTestUsersView>> ViewAsync(string channel, CancellationToken cancellationToken = default)
    {
        if (!MarketplaceAppRules.IsChannel(channel) || !channels.IsRegistered(channel))
        {
            return NotFound;
        }

        var app = await db.MarketplaceApps.AsNoTracking().FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken);
        var users = await db.MarketplaceTestUsers.AsNoTracking().Where(u => u.Channel == channel && u.RemovedAt == null).OrderByDescending(u => u.CreatedAt)
            .Select(u => new MarketplaceTestUserRow(u.Id, u.ExternalUserId, u.Nickname, u.Kind, u.CreatedAt)).ToListAsync(cancellationToken);
        var limit = testUsers.TestUserLimit(channel);
        var refusal = Refusal(channel, app, limit, users.Count);
        return new MarketplaceTestUsersView(channel, channels.NameOf(channel), limit > 0, limit, Math.Max(0, limit - users.Count), app?.Status.ToString(), refusal is null,
            refusal?.Message, users);
    }

    /// <summary>
    /// "Autorizar no canal": confere o canal, o aplicativo e o limite e devolve a URL da página de autorização do canal, com o <c>state</c> da plataforma, e o
    /// cookie de início (com o verificador do PKCE). Não grava nada e não chama o canal.
    /// </summary>
    public async Task<Result<MarketplaceTestUserStarted>> StartAsync(Guid adminId, string channel, CancellationToken cancellationToken = default)
    {
        if (await CheckAsync(channel, cancellationToken) is { } refused)
        {
            return refused;
        }

        var expiresAt = clock.GetUtcNow() + MarketplaceOwnerStateCodec.Lifetime;
        var nonce = MarketplaceOwnerStateCodec.NewNonce();
        var state = codec.CreateState(adminId, channel, nonce, expiresAt);
        var authorized = await testUsers.AuthorizeOwnerAsync(channel, state, cancellationToken);
        if (authorized.IsFailure)
        {
            return authorized.Error!;
        }

        var binding = codec.CreateBinding(adminId, channel, nonce, authorized.Value.PkceVerifier, expiresAt);
        return new MarketplaceTestUserStarted(new MarketplaceTestUserStartResponse(authorized.Value.AuthorizationUrl.AbsoluteUri, expiresAt), binding);
    }

    /// <summary>
    /// "Criar usuário de teste" na volta: o <c>state</c> e o cookie de início precisam ser do mesmo operador, canal e início; o 2FA no ato; o canal cria; a lista
    /// guarda o id, o apelido e o tipo; a auditoria leva quem, quando, o canal e o id. A senha só volta nesta resposta.
    /// </summary>
    public async Task<Result<MarketplaceTestUserCreatedResponse>> CreateAsync(Guid adminId, string channel, MarketplaceTestUserInput input, string? binding, string? ip,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!MarketplaceTestUser.IsKind(input.Kind))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha se o usuário de teste é vendedor ou comprador.",
                new Dictionary<string, string[]> { ["kind"] = ["Escolha vendedor ou comprador."] });
        }

        if (input.Code is not { Length: > 0 and <= CodeMaxLength } code || code.Any(char.IsControl)
            || codec.ReadState(input.State) is not { } state || codec.ReadBinding(binding) is not { } bound
            || state.AdminId != adminId || bound.AdminId != adminId || state.Channel != channel || bound.Channel != channel
            || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(state.Nonce), System.Text.Encoding.ASCII.GetBytes(bound.Nonce)))
        {
            return InvalidState;
        }

        // Uso único do início: um início cria no máximo um usuário de teste (o código do canal também vale uma vez só).
        var startHash = BemAqui.BuildingBlocks.Security.OpaqueToken.Hash(state.Nonce);
        if (await db.MarketplaceTestUsers.AnyAsync(u => u.StartHash == startHash, cancellationToken))
        {
            return InvalidState;
        }

        if (await CheckAsync(channel, cancellationToken) is { } refused)
        {
            return refused;
        }

        if ((await auth.VerifyStepUpAsync(adminId, input.TotpCode, CreateAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        var created = await testUsers.CreateTestUserAsync(channel, new Secret(code), bound.Verifier, cancellationToken);
        if (created.IsFailure)
        {
            return created.Error!;
        }

        var user = created.Value;
        var now = clock.GetUtcNow();
        var row = new MarketplaceTestUser
        {
            Channel = channel,
            ExternalUserId = user.UserId,
            Nickname = user.Nickname,
            Kind = input.Kind!,
            StartHash = startHash,
            CreatedAt = now,
            CreatedByAdminId = adminId,
        };
        db.MarketplaceTestUsers.Add(row);
        Audit(channel, user.UserId, "MarketplaceTestUserCreated", adminId, ip, new { channel, testUserId = user.UserId, kind = input.Kind });
        try
        {
            // O usuário já existe no canal: nada cancela daqui em diante, senão a senha se perderia sem a linha da lista.
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, MarketplaceTestUser.ChannelUserIndex) || DbErrors.IsUniqueViolation(ex, MarketplaceTestUser.StartIndex))
        {
            return Error.Conflict("test_user_already_listed", "Este usuário de teste já está na lista.");
        }

        var used = await db.MarketplaceTestUsers.CountAsync(u => u.Channel == channel && u.RemovedAt == null, CancellationToken.None);
        return new MarketplaceTestUserCreatedResponse(row.Id, user.UserId, user.Nickname, user.Password.Reveal(), row.Kind,
            Math.Max(0, testUsers.TestUserLimit(channel) - used));
    }

    /// <summary>"Tirar da lista": o canal removeu o usuário de teste (60 dias sem uso) e ele deixa de contar no limite. 2FA no ato; auditado; nunca apagado.</summary>
    public async Task<Result<MarketplaceTestUsersView>> RemoveAsync(Guid adminId, string channel, Guid id, string? totpCode, string? ip, CancellationToken cancellationToken = default)
    {
        var row = MarketplaceAppRules.IsChannel(channel)
            ? await db.MarketplaceTestUsers.FirstOrDefaultAsync(u => u.Id == id && u.Channel == channel && u.RemovedAt == null, cancellationToken)
            : null;
        if (row is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Usuário de teste não encontrado na lista.");
        }

        if ((await auth.VerifyStepUpAsync(adminId, totpCode, RemoveAction, ip, cancellationToken)) is { IsFailure: true } stepUp)
        {
            return stepUp.Error!;
        }

        row.RemovedAt = clock.GetUtcNow();
        row.RemovedByAdminId = adminId;
        Audit(channel, row.ExternalUserId, "MarketplaceTestUserRemoved", adminId, ip, new { channel, testUserId = row.ExternalUserId });
        await db.SaveChangesAsync(cancellationToken);
        return await ViewAsync(channel, cancellationToken);
    }

    /// <summary>A recusa de criar agora, igual na tela, no início e na volta; nula quando dá.</summary>
    private async Task<Error?> CheckAsync(string channel, CancellationToken cancellationToken)
    {
        if (!MarketplaceAppRules.IsChannel(channel) || !channels.IsRegistered(channel))
        {
            return NotFound;
        }

        var app = await db.MarketplaceApps.AsNoTracking().FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken);
        var used = await db.MarketplaceTestUsers.CountAsync(u => u.Channel == channel && u.RemovedAt == null, cancellationToken);
        return Refusal(channel, app, testUsers.TestUserLimit(channel), used);
    }

    private Error? Refusal(string channel, MarketplaceApp? app, int limit, int used)
    {
        var name = channels.NameOf(channel);
        if (limit <= 0)
        {
            return Error.Conflict("test_users_not_supported", "O " + name + " não cria usuário de teste pelo BemAqui. Crie no próprio canal, se ele oferecer.");
        }

        if (app is null || app.ClientId.Length == 0)
        {
            return Error.Conflict("marketplace_app_missing", "Cadastre o aplicativo do " + name + " antes de criar usuário de teste.");
        }

        if (app.Status == MarketplaceAppStatus.Draft)
        {
            return Error.Conflict("marketplace_app_draft", "O aplicativo do " + name + " está em Rascunho. Mude para Em teste ou Ativo em \"Editar\" para criar usuário de teste.");
        }

        if (app.Status is not (MarketplaceAppStatus.Testing or MarketplaceAppStatus.Active) || app.PausedAt is not null)
        {
            return Error.Conflict("marketplace_app_unavailable", "O aplicativo do " + name + " precisa estar Em teste ou Ativo, sem pausa, para criar usuário de teste.");
        }

        if (app.CredentialsCipher is null)
        {
            return Error.Conflict("app_secret_missing", "O segredo do aplicativo do " + name + " não está configurado. Use \"Editar\" para informar.");
        }

        return used >= limit
            ? Error.Conflict("test_user_limit", "O " + name + " deixa ter até " + limit + " usuários de teste e a lista já tem " + used
                + ". Tire da lista os que o canal já removeu (60 dias sem uso).")
            : null;
    }

    private static string Truncate(string value) => value.Length > 64 ? value[..64] : value;

    private void Audit(string channel, string testUserId, string action, Guid adminId, string? ip, object details) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "MarketplaceTestUser",
            EntityId = Truncate(channel + ":" + testUserId),
            Action = action,
            UserId = adminId,
            At = clock.GetUtcNow(),
            Ip = ip,
            Origin = "Plataforma",
            Changes = JsonSerializer.Serialize(details),
        });
}
