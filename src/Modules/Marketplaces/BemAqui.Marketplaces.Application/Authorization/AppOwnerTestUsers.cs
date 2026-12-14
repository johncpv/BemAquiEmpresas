using BemAqui.BuildingBlocks.Integration;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.SharedKernel;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Authorization;

/// <summary>
/// "Criar usuário de teste" da plataforma (MKT-000b1), do lado do módulo Canais de venda. O canal pede o token da <b>conta dona do aplicativo</b> (a
/// documentação pública do primeiro canal só diz "você deve ter um token"; se o acesso por <c>client_credentials</c> da MKT-01b2 serve, fica para a MKT-000b).
/// Por isso o operador autoriza a conta dona na página do canal, com <c>state</c> da plataforma e PKCE, e o código volta pelo roteador do host de integrações.
/// Aqui o código é trocado pelo acesso do dono, <b>só em memória</b> (nunca gravado, nunca em log), o canal cria o usuário e o acesso é descartado na saída.
/// Não grava nada: quem guarda o id e o apelido e audita é a plataforma. A senha passa só pelo resultado.
/// </summary>
public sealed partial class AppOwnerTestUsers(
    ConnectorRegistry registry, IMarketplaceDirectory directory, ChannelAppOwnerAccess access, TimeProvider clock, ILogger<AppOwnerTestUsers> logger)
    : IMarketplaceTestUsers
{
    public const string NotSupportedCode = "test_users_not_supported";
    public const string NotOwnerCode = "not_account_owner";

    /// <summary>Chamadas ao canal numa criação (a troca do código e a criação), descontadas da cota do aplicativo antes.</summary>
    public const int CallsPerCreation = 2;

    /// <summary>Teto da senha devolvida pelo canal (entrada não confiável).</summary>
    public const int PasswordMax = 128;

    public int TestUserLimit(string channel) =>
        registry.Find(channel) is { } connector && connector.Capabilities.HasFlag(ConnectorCapabilities.TestUsers) ? Math.Max(0, connector.Limits.TestUserLimit) : 0;

    public async Task<Result<MarketplaceOwnerAuthorization>> AuthorizeOwnerAsync(string channel, string state, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(state);
        if (Supporting(channel) is not { } connector)
        {
            return NotSupported(channel);
        }

        if (await directory.AppAsync(channel, cancellationToken) is not { ClientId.Length: > 0 } app)
        {
            return Error.Conflict("marketplace_app_missing", "Cadastre o aplicativo do " + connector.DisplayName + " antes de criar usuário de teste.");
        }

        string? challenge = null;
        Secret? verifier = null;
        if (connector.Capabilities.HasFlag(ConnectorCapabilities.Pkce))
        {
            var value = Pkce.NewVerifier();
            verifier = new Secret(value);
            challenge = Pkce.Challenge(value);
        }

        var url = connector.BuildAuthorizationUrl(ChannelTokenStore.PublicApp(app), state, challenge);
        if (!ChannelAuthorizationService.IsAllowedAuthorizationUrl(url, connector))
        {
            LogBadAuthorizationUrl(logger, channel);
            return Error.Unavailable("connector_url_invalid", "O " + connector.DisplayName + " não respondeu como esperado. Tente em alguns minutos.");
        }

        return new MarketplaceOwnerAuthorization(url, verifier);
    }

    public async Task<Result<MarketplaceTestUserCreated>> CreateTestUserAsync(string channel, Secret code, Secret? pkceVerifier, string? ownerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (Supporting(channel) is not { } connector)
        {
            return NotSupported(channel);
        }

        var name = connector.DisplayName;
        if (await directory.AppAsync(channel, cancellationToken) is not { ClientId.Length: > 0 } app || app.Status is not ("Active" or "Testing") || app.Paused)
        {
            return Error.Conflict("marketplace_app_unavailable", "O aplicativo do " + name + " precisa estar Em teste ou Ativo, sem pausa.");
        }

        var pkce = connector.Capabilities.HasFlag(ConnectorCapabilities.Pkce);
        if (pkce && pkceVerifier is null)
        {
            return Expired(name);
        }

        if (await access.AppAsync(app, cancellationToken) is not { } channelApp)
        {
            return Error.Conflict(ChannelAppOwnerAccess.SecretMissingCode, "O segredo do aplicativo do " + name + " não está configurado. Use \"Editar\" para informar.");
        }

        var limits = connector.Limits;
        if (limits.CallsPerMinutePerApp is { } appLimit)
        {
            var now = clock.GetUtcNow();
            var window = SyncPolicy.WindowOf(now);
            var reserved = await directory.ReserveQuotaAsync(channel, appLimit, CallsPerCreation, window, now, cancellationToken);
            if (reserved < CallsPerCreation)
            {
                if (reserved > 0)
                {
                    await directory.ReleaseQuotaAsync(channel, reserved, window, now, CancellationToken.None);
                }

                return Error.TooManyRequests("channel_rate_limited", "O " + name + " está no limite de chamadas agora. Tente em alguns minutos.");
            }
        }

        var maxAccess = app.MaxAccessLifetimeSeconds is { } a ? TimeSpan.FromSeconds(a) : limits.MaxAccessLifetime;
        var maxRefresh = app.MaxRefreshLifetimeSeconds is { } r ? TimeSpan.FromSeconds(r) : limits.MaxRefreshLifetime;
        ConnectorResult<ChannelTokens> exchanged;
        try
        {
            exchanged = ConnectorGuard.CheckTokens(await connector.ExchangeCodeAsync(channelApp, code, pkce ? pkceVerifier : null, cancellationToken), maxAccess, maxRefresh,
                requireRefresh: false);
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            LogChannelCallFailed(logger, channel, ex.GetType().Name);
            return Unavailable(name);
        }

        if (!exchanged.IsSuccess)
        {
            return ExchangeError(name, exchanged.Error!);
        }

        // Só a conta dona do aplicativo cria usuário de teste: um operador logado na conta de um cliente criaria na conta do cliente. A conta vem do próprio
        // token (o id que o canal devolve na troca); sem ela, ou diferente da dona registrada, recusa antes da criação.
        var authorizedBy = exchanged.Value.SellerId;
        if (!ChannelValues.IsExternalId(authorizedBy))
        {
            return Error.Unavailable(ConnectorGuard.InvalidValueCode, "O " + name + " não disse qual conta autorizou. Tente de novo em alguns minutos.");
        }

        if (ownerId is not null && !string.Equals(authorizedBy, ownerId, StringComparison.Ordinal))
        {
            LogNotOwner(logger, channel, authorizedBy!);
            return Error.Conflict("not_app_owner", "A conta " + authorizedBy + " autorizou, mas a dona do aplicativo é a conta " + ownerId + ". Entre no " + name
                + " com a conta dona e comece de novo. Nada foi criado.");
        }

        // O acesso do dono só existe nesta chamada: o autenticador o aplica na criação e ele some com o método. Nunca é gravado nem revogado (revogar derrubaria
        // a autorização do dono para o aplicativo inteiro em canal cujo consentimento é por usuário e aplicativo).
        var call = new ChannelCall(new ChannelAccountRef(Guid.Empty, authorizedBy!), ChannelTokenStore.ForFreshTokens(exchanged.Value), limits);
        ConnectorResult<ChannelTestUser> created;
        try
        {
            created = await connector.CreateTestUserAsync(call, cancellationToken);
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            LogChannelCallFailed(logger, channel, ex.GetType().Name);
            return Unavailable(name);
        }

        if (!created.IsSuccess)
        {
            return CreateError(name, ConnectorGuard.CheckError(created.Error));
        }

        var user = created.Value;
        var password = user?.Password?.Reveal();
        if (user is null || !ChannelValues.IsExternalId(user.UserId) || !ChannelValues.IsNickname(user.Nickname)
            || password is not { Length: > 0 and <= PasswordMax } || password.Any(char.IsControl))
        {
            return Error.Unavailable(ConnectorGuard.InvalidValueCode, "O " + name + " devolveu uma resposta fora do esperado. Confira no canal se o usuário foi criado antes de tentar de novo.");
        }

        LogCreated(logger, channel, user.UserId);
        return new MarketplaceTestUserCreated(user.UserId, user.Nickname, user.Password!, authorizedBy!);
    }

    private IMarketplaceConnector? Supporting(string channel) =>
        ChannelValues.IsChannelCode(channel) && registry.Find(channel) is { } connector && connector.Capabilities.HasFlag(ConnectorCapabilities.TestUsers)
            && connector.Limits.TestUserLimit > 0
            ? connector
            : null;

    private Error NotSupported(string channel) =>
        Error.Conflict(NotSupportedCode, "O " + (ChannelValues.IsChannelCode(channel) ? registry.Find(channel)?.DisplayName ?? channel : "canal")
            + " não cria usuário de teste pelo BemAqui. Crie no próprio canal, se ele oferecer.");

    private static Error Expired(string name) =>
        Error.Conflict("owner_authorization_expired", "A autorização no " + name + " venceu ou já foi usada. Clique em \"Criar usuário de teste\" e autorize de novo.");

    private static Error Unavailable(string name) => Error.Unavailable("channel_unavailable", "O " + name + " não respondeu. Tente em alguns minutos.");

    /// <summary>Recusa da troca do código: a credencial do aplicativo, quem autorizou (operador ou colaborador), código vencido ou já usado, limite ou canal fora.</summary>
    private static Error ExchangeError(string name, ConnectorError error) => error switch
    {
        ConnectorError.AppUnauthorizedError => Error.Unavailable("app_refused", "O " + name + " recusou a credencial do aplicativo. Confira o client_id e o segredo em \"Editar\"."),
        ConnectorError.RejectedError { Code: NotOwnerCode } => Error.Conflict("not_app_owner",
            "Quem autorizou não é o titular da conta. Entre no " + name + " com a conta dona do aplicativo e comece de novo."),
        ConnectorError.UnauthorizedError => Expired(name),
        ConnectorError.RateLimitedError => Error.TooManyRequests("channel_rate_limited", "O " + name + " pediu para esperar. Tente em alguns minutos."),
        ConnectorError.RejectedError { Code: ConnectorGuard.InvalidValueCode } => Error.Unavailable(ConnectorGuard.InvalidValueCode, "O " + name + " devolveu uma resposta fora do esperado."),
        ConnectorError.RejectedError rejected => Error.Conflict("owner_authorization_refused", "O " + name + " recusou a autorização: " + rejected.SafeMessage),
        _ => Unavailable(name),
    };

    /// <summary>Recusa da criação: o acesso do dono recusado, o limite do canal ou outra regra dele (com a mensagem segura do conector).</summary>
    private static Error CreateError(string name, ConnectorError error) => error switch
    {
        ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError => Error.Conflict("owner_access_refused",
            "O " + name + " não aceitou criar usuário de teste com a conta que autorizou. Entre com a conta dona do aplicativo e comece de novo."),
        ConnectorError.RateLimitedError => Error.TooManyRequests("channel_rate_limited", "O " + name + " pediu para esperar. Tente em alguns minutos."),
        ConnectorError.RejectedError { Code: NotSupportedCode } r => Error.Conflict(NotSupportedCode, r.SafeMessage),
        ConnectorError.RejectedError { Code: ConnectorGuard.InvalidValueCode } => Error.Unavailable(ConnectorGuard.InvalidValueCode,
            "O " + name + " devolveu uma resposta fora do esperado. Confira no canal se o usuário foi criado antes de tentar de novo."),
        ConnectorError.RejectedError rejected => Error.Conflict("test_user_refused", "O " + name + " não criou o usuário de teste: " + rejected.SafeMessage),
        _ => Unavailable(name),
    };

    private static bool IsTransportFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Usuário de teste: URL de autorização fora dos hosts do conector ({Canal})")]
    private static partial void LogBadAuthorizationUrl(ILogger logger, string canal);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Usuário de teste: falha de rede com o canal {Canal} ({Tipo})")]
    private static partial void LogChannelCallFailed(ILogger logger, string canal, string tipo);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Usuário de teste: a conta {Conta} autorizou no canal {Canal}, mas não é a dona do aplicativo")]
    private static partial void LogNotOwner(ILogger logger, string canal, string conta);

    [LoggerMessage(Level = LogLevel.Information, Message = "Usuário de teste criado no canal {Canal}: {Usuario}")]
    private static partial void LogCreated(ILogger logger, string canal, string usuario);
}
