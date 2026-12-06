using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Authorization;

/// <summary>Seção <c>Marketplaces</c> do tenant: o identificador do ambiente (S-6) e o limite de inícios de conexão (CA 12).</summary>
public sealed class MarketplacesOptions
{
    public const string Section = "Marketplaces";

    /// <summary>Identificador do ambiente em que a aplicação roda (gravado em <c>origin_environment</c>). Vazio: o nome do ambiente do .NET.</summary>
    public string? EnvironmentId { get; set; }

    /// <summary>Inícios de conexão por minuto, por usuário e tenant (CA 12).</summary>
    public int ConnectStartsPerMinute { get; set; } = 5;

    /// <summary>Conclusões por minuto, por usuário e tenant.</summary>
    public int ConnectCompletesPerMinute { get; set; } = 10;

    /// <summary>O identificador do ambiente que vale: o configurado ou, vazio, o nome do ambiente do .NET (S-6).</summary>
    public static string EnvironmentOf(MarketplacesOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        return string.IsNullOrWhiteSpace(options.EnvironmentId) ? environment.EnvironmentName : options.EnvironmentId.Trim();
    }
}

/// <summary>
/// Confere na subida (<c>ValidateOnStart</c>) que <c>Marketplaces:EnvironmentId</c> (variável <c>Marketplaces__EnvironmentId</c>) está preenchido fora de
/// Development (revisão de segurança do PR #364). Sem ele, todo ambiente em produção teria o mesmo nome ("Production") e uma cópia do banco de um ambiente
/// em outro não seria reconhecida pela regra do ambiente de origem (S-6).
/// </summary>
public sealed class MarketplacesOptionsValidator(IHostEnvironment environment) : IValidateOptions<MarketplacesOptions>
{
    public ValidateOptionsResult Validate(string? name, MarketplacesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (environment.IsDevelopment())
        {
            return ValidateOptionsResult.Success;
        }

        if (string.IsNullOrWhiteSpace(options.EnvironmentId))
        {
            return ValidateOptionsResult.Fail("Marketplaces:EnvironmentId (variável Marketplaces__EnvironmentId) é obrigatório fora de Development: cada ambiente precisa de um valor próprio.");
        }

        return options.EnvironmentId.Trim().Length > BemAqui.Marketplaces.Domain.ChannelAccount.OriginEnvironmentMax
            ? ValidateOptionsResult.Fail("Marketplaces:EnvironmentId passa de " + BemAqui.Marketplaces.Domain.ChannelAccount.OriginEnvironmentMax + " caracteres.")
            : ValidateOptionsResult.Success;
    }
}

/// <summary>Um canal no passo 1 de "Conectar conta": liberado para a empresa (senão, cadeado) e com o aplicativo aceitando conexões.</summary>
public sealed record ConnectChannelOption(string Channel, string Name, bool Released, bool Available);

/// <summary>Resposta do início: só a URL de autorização do canal e a validade. O cookie de início vai no cabeçalho, nunca no corpo.</summary>
public sealed record ConnectStartResponse(string AuthorizationUrl, DateTimeOffset ExpiresAt);

/// <summary>O início pronto: a resposta e o valor do cookie de início (que o endpoint põe no navegador).</summary>
public sealed record ConnectStarted(ConnectStartResponse Response, string BrowserBinding)
{
    public override string ToString() => "ConnectStarted { expires = " + Response.ExpiresAt.ToString("O", CultureInfo.InvariantCulture) + " }";
}

/// <summary>A volta: o canal, o <c>code</c> e o <c>state</c> que vieram no endereço da tela de retorno.</summary>
public sealed record ConnectCompleteInput(string? Channel, string? Code, string? State)
{
    public override string ToString() => "ConnectCompleteInput { channel = " + Channel + " }";
}

/// <summary>Conta conectada: o id (para o detalhe e os primeiros passos) e o nome "{Canal} — {apelido}".</summary>
public sealed record ConnectCompleteResponse(Guid AccountId, string Channel, string ChannelName, string Name, bool Reauthorized = false);

/// <summary>
/// "Conectar conta" (MKT-00b1 CA 8 a 18): o ERP como cliente OAuth do canal. Início com 2FA no ato (na rota), <c>state</c> assinado de uso único, PKCE
/// <c>S256</c> e cookie de início; conclusão pela tela de retorno com a sessão do mesmo usuário e o mesmo navegador; troca do código, leitura do vendedor,
/// reserva no índice do catálogo e gravação da conta e dos tokens cifrados na mesma transação, com o evento, a auditoria e o e-mail aos Proprietários. Nada do
/// que vem do canal é confiável (<see cref="ConnectorGuard"/>); token, <c>code</c>, <c>state</c>, verificador e segredo nunca vão para log, resposta ou evento.
/// </summary>
public sealed partial class ChannelAuthorizationService(
    IMarketplacesDb db,
    ConnectorResolver connectors,
    ConnectorRegistry registry,
    IMarketplaceDirectory directory,
    ChannelTokenStore tokens,
    OAuthStateCodec codec,
    IEventPublisher events,
    IAlertSink alerts,
    IEmailSender email,
    IUserDirectory users,
    ICurrentUser currentUser,
    IPermissionService permissions,
    TenantContextHolder tenant,
    IOptions<MarketplacesOptions> options,
    IHostEnvironment environment,
    ILogger<ChannelAuthorizationService> logger,
    TimeProvider clock)
{
    public const string StartRateLimitPolicy = "marketplaces-connect-start";
    public const string CompleteRateLimitPolicy = "marketplaces-connect-complete";

    /// <summary>Cookie de início (CA 11): <c>HttpOnly</c>, <c>Secure</c>, <c>SameSite=Lax</c>, só no caminho da conclusão, 10 minutos.</summary>
    public const string BrowserCookie = "bq_mkt_connect";

    public const string CompletePath = "/api/v1/marketplaces/oauth/complete";

    public const string ConnectedTemplate = "marketplace-account-connected";
    public const string ReleasedTemplate = "marketplace-seller-released";
    public const string ReauthorizedTemplate = "marketplace-account-reauthorized";
    public const string OtherSellerCode = "other_seller_account";

    public const string InvalidStateCode = "invalid_state";
    public const string NotAccountOwnerCode = "not_account_owner";

    /// <summary>Conta de vendedor que o conector não atende (MKT-01a CA 11: outro país). Nada é gravado; o token obtido é descartado.</summary>
    public const string SellerNotSupportedCode = "seller_not_supported";
    public const string PlatformHostMissingCode = "platform_host_missing";
    public const int CodeMaxLength = 2048;

    public static Error InvalidState { get; } = Error.Validation(InvalidStateCode, "O link expirou. Por segurança ele vale por poucos minutos. Comece de novo.");

    public static Error OtherBrowser { get; } =
        Error.Validation(InvalidStateCode, "Conclua a conexão no mesmo navegador em que começou.") with { Data = new Dictionary<string, object?> { ["browser"] = true } };

    private Guid TenantId => tenant.Resolved?.Tenant.Id ?? throw new InvalidOperationException("Autorização de canal fora de um tenant.");

    /// <summary>Os canais registrados, cada um com o cadeado (módulo do canal) e a disponibilidade do aplicativo (passo 1 do painel).</summary>
    public async Task<IReadOnlyList<ConnectChannelOption>> ChannelsAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<ConnectChannelOption>();
        foreach (var connector in registry.Connectors.OrderBy(c => c.DisplayName, StringComparer.CurrentCulture))
        {
            var released = connectors.IsChannelReleased(connector.Channel);
            var app = released ? await directory.AppAsync(connector.Channel, cancellationToken) : null;
            list.Add(new ConnectChannelOption(connector.Channel, connector.DisplayName, released, app is not null && Usable(app, connector)));
        }

        return list;
    }

    /// <summary>
    /// Início (CA 4, 8 a 11): o 2FA no ato e o limite de taxa ficam na rota. Gera o <c>state</c> (256 bits, assinado, 10 minutos), o par do PKCE (o
    /// verificador cifrado em <c>oauth_states</c>) e o cookie de início (só o SHA-256 gravado); a URL de retorno vem do cadastro do aplicativo e a de
    /// autorização só pode apontar para um host que o conector declara.
    /// </summary>
    public Task<Result<ConnectStarted>> StartAsync(string? channel, string requestHost, CancellationToken cancellationToken = default) =>
        StartCoreAsync(channel, requestHost, null, cancellationToken);

    /// <summary>
    /// "Reautorizar" (MKT-00b2 CA 16 e 17): o mesmo início da conexão (2FA no ato e limite na rota, PKCE, cookie de início), com a conta gravada no início. A
    /// conta é procurada no banco desta empresa: de outra empresa ou inexistente, 404. Só conta com o acesso vencido, conectada ou copiada de outro ambiente.
    /// </summary>
    public async Task<Result<ConnectStarted>> StartReauthorizeAsync(Guid accountId, string requestHost, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        if (!account.CanReauthorize)
        {
            return Error.Conflict("invalid_status_transition", "Esta conta não pode ser reautorizada na situação atual. Retome a conta pausada ou conecte uma conta nova.");
        }

        return await StartCoreAsync(account.Channel, requestHost, account.Id, cancellationToken);
    }

    private async Task<Result<ConnectStarted>> StartCoreAsync(string? channel, string requestHost, Guid? accountId, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para conectar uma conta.");
        }

        var resolved = connectors.Resolve(channel ?? string.Empty);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var connector = resolved.Value;

        // Segunda camada do módulo do canal (revisão de segurança B3): conectar ou reautorizar também exige a ação `edit` do módulo do canal (`marketplace_{canal}.edit`),
        // além de `marketplaces.create` na rota. Quem não tem o canal no grupo não inicia a conexão.
        if (!(await permissions.GetAsync(me, cancellationToken)).Has(connector.RequiredModule + ".edit"))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você não tem permissão para conectar contas do " + connector.DisplayName + ".");
        }

        var app = await directory.AppAsync(connector.Channel, cancellationToken);
        if (app is null || !Usable(app, connector))
        {
            return AppUnavailable(connector);
        }

        // Premissa da S-5: a conexão começa e termina no host do tenant sob o domínio da plataforma (o cookie de início e a sessão são do host).
        // Empresa sem host sob o domínio da plataforma: recusa o início (achado M-4), em vez de aceitar um host que a conclusão não confere.
        if (await directory.PlatformHostAsync(TenantId, cancellationToken) is not { } platformHost)
        {
            return Error.Conflict(PlatformHostMissingCode, "A conexão de contas é feita pelo endereço da sua empresa no domínio do BemAqui, e esta empresa ainda não tem um. Fale com o suporte do BemAqui.");
        }

        if (!string.Equals(platformHost, NormalizeHost(requestHost), StringComparison.OrdinalIgnoreCase))
        {
            return Error.Conflict("use_platform_host", "Para conectar uma conta, entre pelo endereço " + platformHost + " e comece de novo.")
                with { Data = new Dictionary<string, object?> { ["host"] = platformHost } };
        }

        var now = clock.GetUtcNow();
        await db.OAuthStates.Where(s => s.CreatedAt < now - OAuthState.Retention).ExecuteDeleteAsync(cancellationToken);

        var id = Guid.CreateVersion7();
        var expiresAt = now + OAuthState.Lifetime;
        var state = codec.Create(TenantId, me, connector.Channel, expiresAt);
        var binding = OpaqueToken.New();
        var row = OAuthState.Start(id, OAuthStateCodec.Hash(state), connector.Channel, me, OAuthStateCodec.Hash(binding), now);
        if (accountId is { } reauthorizing)
        {
            row.ForAccount(reauthorizing);
        }

        var pkce = connector.Capabilities.HasFlag(ConnectorCapabilities.Pkce);
        string? challenge = null;
        if (pkce)
        {
            var verifier = Pkce.NewVerifier();
            challenge = Pkce.Challenge(verifier);
            row.SetVerifierCipher(tokens.ProtectVerifier(id, new Secret(verifier)));
        }

        var url = connector.BuildAuthorizationUrl(ChannelTokenStore.PublicApp(app), state, challenge);
        if (!IsAllowedAuthorizationUrl(url, connector))
        {
            LogBadAuthorizationUrl(logger, connector.Channel);
            return Error.Unavailable("connector_url_invalid", "O " + connector.DisplayName + " não respondeu como esperado. Tente em alguns minutos.");
        }

        db.OAuthStates.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return new ConnectStarted(new ConnectStartResponse(url.AbsoluteUri, expiresAt), binding);
    }

    /// <summary>
    /// Conclusão (CA 13 a 18), chamada pela tela de retorno com a sessão. <c>state</c> usado, vencido, adulterado, de outro usuário, de outro tenant ou de outro
    /// canal: a mesma resposta (400 <c>invalid_state</c>), nada gravado e nenhuma chamada ao canal. Sem o cookie de início, ou com o de outro início, também.
    /// </summary>
    public async Task<Result<ConnectCompleteResponse>> CompleteAsync(ConnectCompleteInput input, string? browserBinding, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para concluir a conexão.");
        }

        if (!ChannelValues.IsChannelCode(input.Channel) || input.Code is not { Length: > 0 and <= CodeMaxLength } code || codec.Read(input.State) is not { } payload)
        {
            return InvalidState;
        }

        var channel = input.Channel!;
        if (payload.TenantId != TenantId || payload.UserId != me || payload.Channel != channel)
        {
            return InvalidState;
        }

        var now = clock.GetUtcNow();
        var hash = OAuthStateCodec.Hash(input.State!);
        var row = await db.OAuthStates.AsNoTracking().FirstOrDefaultAsync(s => s.StateHash == hash, cancellationToken);
        if (row is null || row.UserId != me || row.Channel != channel || row.UsedAt is not null || row.ExpiresAt <= now)
        {
            return InvalidState;
        }

        if (string.IsNullOrEmpty(browserBinding) || browserBinding.Length > 128 || !OAuthStateCodec.SameHash(OAuthStateCodec.Hash(browserBinding), row.BrowserBindingHash))
        {
            return OtherBrowser;
        }

        var resolved = connectors.Resolve(channel);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var connector = resolved.Value;
        var app = await directory.AppAsync(channel, cancellationToken);
        if (app is null || !Usable(app, connector))
        {
            return AppUnavailable(connector);
        }

        // Uso único: uma linha afetada. Duas conclusões simultâneas do mesmo state: só uma passa daqui.
        var consumed = await db.OAuthStates.Where(s => s.Id == row.Id && s.UsedAt == null && s.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.UsedAt, now), cancellationToken);
        if (consumed != 1)
        {
            return InvalidState;
        }

        var pkce = connector.Capabilities.HasFlag(ConnectorCapabilities.Pkce);
        var verifier = tokens.RevealVerifier(row);
        if (pkce && verifier is null)
        {
            return Failed(connector);
        }

        if (await tokens.AppAsync(app, cancellationToken) is not { } channelApp)
        {
            LogAppSecretMissing(logger, channel);
            return await AppRefusedAsync(connector, "segredo do aplicativo ausente ou que não decifra");
        }

        var limits = connector.Limits;
        var maxAccess = app.MaxAccessLifetimeSeconds is { } a ? TimeSpan.FromSeconds(a) : limits.MaxAccessLifetime;
        var maxRefresh = app.MaxRefreshLifetimeSeconds is { } r ? TimeSpan.FromSeconds(r) : limits.MaxRefreshLifetime;
        ConnectorResult<ChannelTokens> rawTokens;
        try
        {
            rawTokens = await connector.ExchangeCodeAsync(channelApp, new Secret(code), pkce ? verifier : null, cancellationToken);
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            LogChannelCallFailed(logger, channel, ex.GetType().Name);
            return ChannelUnavailable(connector);
        }

        var exchanged = ConnectorGuard.CheckTokens(rawTokens, maxAccess, maxRefresh);
        if (!exchanged.IsSuccess)
        {
            return await ExchangeErrorAsync(connector, exchanged.Error!);
        }

        var fresh = exchanged.Value;
        var accountId = Guid.CreateVersion7();
        var call = new ChannelCall(new ChannelAccountRef(accountId, fresh.SellerId ?? string.Empty), ChannelTokenStore.ForFreshTokens(fresh), limits);
        ConnectorResult<SellerInfo> rawSeller;
        try
        {
            rawSeller = await connector.GetSellerAsync(call, cancellationToken);
        }
        catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
        {
            // O token obtido é descartado (só estava em memória); revoga só se o conector revoga por token.
            LogChannelCallFailed(logger, channel, ex.GetType().Name);
            await DiscardTokenAsync(connector, channelApp, call);
            return ChannelUnavailable(connector);
        }

        var sellerResult = ConnectorGuard.Check(rawSeller);
        if (!sellerResult.IsSuccess || (fresh.SellerId is not null && fresh.SellerId != sellerResult.Value.SellerId))
        {
            await DiscardTokenAsync(connector, channelApp, call);
            return sellerResult.IsSuccess ? Failed(connector) : await ExchangeErrorAsync(connector, sellerResult.Error!);
        }

        var seller = sellerResult.Value;
        if (row.AccountId is { } reauthorizing)
        {
            // Reautorizar (MKT-00b2 CA 16 e 17): a conta vem do início gravado, nunca da volta; o state da conta A não conclui a B.
            return await CompleteReauthorizeAsync(reauthorizing, connector, channelApp, fresh, seller, me, now, cancellationToken);
        }

        call = call with { Account = new ChannelAccountRef(accountId, seller.SellerId) };

        // Nesta empresa: "Esta conta já está conectada." e o caminho do detalhe. O token novo não é revogado: em alguns canais revogar derruba a autorização
        // do aplicativo inteira, inclusive a da conta já conectada; ele só é descartado.
        var existing = await db.ChannelAccounts.AsNoTracking()
            .Where(x => x.Channel == channel && x.SellerId == seller.SellerId && x.Status != ChannelAccountStatus.Disconnected).Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is { } existingId)
        {
            return Error.Conflict("account_already_connected", "Esta conta já está conectada.") with { Data = new Dictionary<string, object?> { ["accountId"] = existingId } };
        }

        var claim = await directory.ClaimSellerAsync(channel, seller.SellerId, TenantId, accountId, cancellationToken);
        if (claim == SellerClaimOutcome.Contended)
        {
            // Outra conclusão do mesmo vendedor mexeu na entrada ao mesmo tempo: nada foi reservado nem gravado, e a conexão da empresa segue como está.
            return Error.Unavailable("connection_failed", "Não foi possível concluir a conexão. Nada foi conectado. Tente de novo.");
        }

        if (claim == SellerClaimOutcome.OtherTenant)
        {
            // O token não é revogado (achado I-2): onde o consentimento é por usuário e aplicativo, revogar derrubaria a conexão legítima da outra empresa.
            await DiscardTokenAsync(connector, channelApp, call);
            return Error.Conflict("seller_in_other_company", "Esta conta do " + connector.DisplayName
                + " já está conectada a outra empresa no BemAqui. Uma conta só pode ficar em uma empresa. Se a conta é sua, fale com o suporte.");
        }

        // Depois da reserva, nada cancela até a gravação e a compensação (achado M-1): cancelar entre as duas deixaria a reserva sem conta.
        var ct = CancellationToken.None;
        try
        {
            var created = ChannelAccount.Connect(channel, seller.SellerId, seller.Nickname, me, now, EnvironmentId, accountId);
            if (created.IsFailure)
            {
                throw new InvalidOperationException("Conta do canal fora da forma depois da conferência.");
            }

            var account = created.Value;
            db.ChannelAccounts.Add(account);
            tokens.Store(account.Id, fresh, now);
            events.Publish(new ChannelAccountConnected(account.Id, channel));
            await NotifyOwnersAsync(ConnectedTemplate, connector.DisplayName, account.DisplayName, me, now, ct);
            await db.SaveChangesAsync(ct);
            return new ConnectCompleteResponse(account.Id, channel, connector.DisplayName, account.DisplayName);
        }
        catch (Exception ex)
        {
            // Duas conclusões do mesmo vendedor nesta empresa: a outra gravou primeiro. A reserva NÃO é solta (soltá-la tiraria a conta conectada do índice): o
            // índice passa a apontar para a conta que ficou e a resposta é a de conta já conectada (achado I-1).
            if (ex is DbUpdateException update && DbErrors.IsUniqueViolation(update, ChannelAccount.SellerIndex))
            {
                return await AlreadyConnectedAfterRaceAsync(channel, seller.SellerId);
            }

            // Compensação (CA 16): a reserva do índice sem conta correspondente é solta. Se até isso falhar, o "Liberar vendedor" da plataforma resolve.
            LogConnectFailed(logger, channel, ex.GetType().Name);
            try
            {
                await directory.ReleaseSellerAsync(channel, seller.SellerId, TenantId, accountId, CancellationToken.None);
            }
            catch (Exception release) when (release is not OperationCanceledException)
            {
                LogCompensationFailed(logger, channel, release.GetType().Name);
            }

            return Error.Unavailable("connection_failed", "Não foi possível concluir a conexão. Nada foi conectado. Tente de novo.");
        }
    }

    /// <summary>
    /// A gravação perdeu a corrida pelo índice de vendedor do tenant: busca a conta que ficou, aponta o índice do catálogo para ela e responde "já conectada".
    /// Nada é solto. Se a busca falhar, a reserva também fica (o "Liberar vendedor" da plataforma resolve).
    /// </summary>
    private async Task<Error> AlreadyConnectedAfterRaceAsync(string channel, string sellerId)
    {
        try
        {
            var winner = await db.ChannelAccounts.AsNoTracking()
                .Where(x => x.Channel == channel && x.SellerId == sellerId && x.Status != ChannelAccountStatus.Disconnected).Select(x => (Guid?)x.Id)
                .FirstOrDefaultAsync(CancellationToken.None);
            if (winner is { } id)
            {
                await directory.RepointSellerAsync(channel, sellerId, TenantId, id, CancellationToken.None);
                return Error.Conflict("account_already_connected", "Esta conta já está conectada.") with { Data = new Dictionary<string, object?> { ["accountId"] = id } };
            }
        }
        catch (Exception ex)
        {
            LogCompensationFailed(logger, channel, ex.GetType().Name);
        }

        return Error.Unavailable("connection_failed", "Não foi possível concluir a conexão. Nada foi conectado. Tente de novo.");
    }

    /// <summary>O aplicativo aceita conexão: situação <c>Testing</c> ou <c>Active</c> e PKCE no conector, ou a exceção registrada (CA 10).</summary>
    private static bool Usable(MarketplaceAppInfo app, IMarketplaceConnector connector) =>
        app.AcceptsConnections && (connector.Capabilities.HasFlag(ConnectorCapabilities.Pkce) || app.PkceExempt);

    /// <summary>A URL de autorização só em <c>https</c>, porta padrão, sem usuário, num host que o conector declara.</summary>
    public static bool IsAllowedAuthorizationUrl(Uri? url, IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && string.IsNullOrEmpty(url.UserInfo)
            && connector.AuthorizationHosts.Any(h => string.Equals(h, url.IdnHost, StringComparison.OrdinalIgnoreCase));
    }

    private string EnvironmentId => MarketplacesOptions.EnvironmentOf(options.Value, environment);

    /// <summary>
    /// Conclusão de "Reautorizar" (CA 16): o vendedor devolvido precisa ser o da conta. Outro vendedor: o token novo é descartado (revogado só com
    /// <c>RevokesByToken</c>, ADR 0060 §3.6) e a tela diz com qual conta reautorizar. O mesmo: reserva de novo no índice (a saída da empresa pode tê-lo
    /// liberado), troca os tokens (a geração avança), o ambiente de origem passa a ser o atual, a conta volta a <c>Connected</c>, com o evento, a auditoria e o
    /// e-mail aos Proprietários.
    /// </summary>
    private async Task<Result<ConnectCompleteResponse>> CompleteReauthorizeAsync(Guid accountId, IMarketplaceConnector connector, ChannelApp channelApp, ChannelTokens fresh,
        SellerInfo seller, Guid me, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var call = new ChannelCall(new ChannelAccountRef(accountId, seller.SellerId), ChannelTokenStore.ForFreshTokens(fresh), connector.Limits);
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId && a.Channel == connector.Channel, cancellationToken);
        if (account is null || !account.CanReauthorize)
        {
            await DiscardTokenAsync(connector, channelApp, call);
            return Failed(connector);
        }

        if (!string.Equals(account.SellerId, seller.SellerId, StringComparison.Ordinal))
        {
            await DiscardTokenAsync(connector, channelApp, call);
            return Error.Conflict(OtherSellerCode, "Esta é outra conta do canal. Reautorize com a conta " + account.DisplayName + ".");
        }

        var claim = await directory.ClaimSellerAsync(connector.Channel, seller.SellerId, TenantId, account.Id, cancellationToken);
        if (claim == SellerClaimOutcome.OtherTenant)
        {
            await DiscardTokenAsync(connector, channelApp, call);
            return Error.Conflict("seller_in_other_company", "Esta conta do " + connector.DisplayName
                + " já está conectada a outra empresa no BemAqui. Uma conta só pode ficar em uma empresa. Se a conta é sua, fale com o suporte.");
        }

        if (claim == SellerClaimOutcome.Contended)
        {
            return Error.Unavailable("connection_failed", "Não foi possível concluir a reautorização. Nada mudou. Tente de novo.");
        }

        // Depois da reserva, nada cancela até a gravação (o par novo só existe em memória).
        var ct = CancellationToken.None;
        if (account.Reauthorize(EnvironmentId).IsFailure)
        {
            return Failed(connector);
        }

        await tokens.ReplaceAsync(account.Id, fresh, now, ct);
        events.Publish(new ChannelAccountStatusChanged(account.Id, account.Channel, account.Status.ToString()));
        await NotifyOwnersAsync(ReauthorizedTemplate, connector.DisplayName, account.DisplayName, me, now, ct);
        if (!await tokens.SaveAsync(ct))
        {
            return Error.Conflict(ChannelTokenStore.TryAgainCode, ChannelTokenStore.TryAgainMessage);
        }

        return new ConnectCompleteResponse(account.Id, account.Channel, connector.DisplayName, account.DisplayName, Reauthorized: true);
    }

    private static string NormalizeHost(string host)
    {
        var value = (host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        var colon = value.LastIndexOf(':');
        return colon > 0 && !value.EndsWith(']') ? value[..colon] : value;
    }

    private static Error AppUnavailable(IMarketplaceConnector connector) => Error.Conflict("channel_app_unavailable",
        "O " + connector.DisplayName + " ainda não liberou o BemAqui para esta conta. Isso depende da aprovação do aplicativo e não é um erro seu.");

    private static Error AppRefused(IMarketplaceConnector connector, bool notified) => Error.Conflict("channel_app_refused",
        "O " + connector.DisplayName + " não está aceitando o BemAqui agora. Isso é do nosso lado e não é um erro seu." + (notified ? " Já fomos avisados." : string.Empty));

    private static Error ChannelUnavailable(IMarketplaceConnector connector) =>
        Error.Unavailable("channel_unavailable", "O " + connector.DisplayName + " não respondeu. Tente em alguns minutos.");

    /// <summary>Falha de transporte do conector (rede ou tempo esgotado), e não cancelamento de quem chamou.</summary>
    private static bool IsTransportFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    /// <summary>
    /// A credencial do aplicativo do ERP foi recusada (ou o segredo não decifra): alerta aos super admins, um por canal (deduplicado pelo sink), só com ids.
    /// "Já fomos avisados." só aparece se o alerta foi mesmo levantado (achado I-3).
    /// </summary>
    private async Task<Error> AppRefusedAsync(IMarketplaceConnector connector, string reason)
    {
        var notified = true;
        try
        {
            await alerts.RaiseAsync(new Alert(AlertKinds.MarketplaceApp, "canal:" + connector.Channel, "O canal " + connector.Channel + " recusou o aplicativo do ERP",
                "Motivo: " + reason + ". Canal: " + connector.Channel + ". Empresa (id): " + TenantId.ToString("D") + "."), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            notified = false;
            LogAlertFailed(logger, connector.Channel, ex.GetType().Name);
        }

        return AppRefused(connector, notified);
    }

    private static Error Failed(IMarketplaceConnector connector) =>
        Error.Conflict("authorization_failed", "A autorização no " + connector.DisplayName + " não foi concluída. Nada foi conectado.");

    /// <summary>Erro do canal na troca ou na leitura do vendedor, traduzido sem resposta bruta (S-1: erro do aplicativo não é erro da conta).</summary>
    private async Task<Error> ExchangeErrorAsync(IMarketplaceConnector connector, ConnectorError error)
    {
        switch (error)
        {
            case ConnectorError.AppUnauthorizedError:
                LogAppRefused(logger, connector.Channel);
                return await AppRefusedAsync(connector, "credencial do aplicativo recusada pelo canal");
            case ConnectorError.RateLimitedError { Scope: ConnectorScope.App }:
                LogAppRefused(logger, connector.Channel);
                return await AppRefusedAsync(connector, "limite do aplicativo esgotado no canal");
            case ConnectorError.TransientError or ConnectorError.RateLimitedError:
                return ChannelUnavailable(connector);
            case ConnectorError.RejectedError { Code: NotAccountOwnerCode }:
                return Error.Conflict(NotAccountOwnerCode, "Entre no " + connector.DisplayName + " com o usuário principal da conta de vendedor e tente de novo.");
            case ConnectorError.RejectedError { Code: SellerNotSupportedCode } unsupported:
                // MKT-01a CA 11: conta que o conector não atende (outro país). A mensagem é a segura do conector, já conferida pelo ConnectorGuard.
                return Error.Conflict(SellerNotSupportedCode, unsupported.SafeMessage);
            default:
                return Failed(connector);
        }
    }

    /// <summary>
    /// Descarta o token recém-obtido (só estava em memória). Só revoga no canal se o conector declara <see cref="ConnectorCapabilities.RevokesByToken"/>: onde o
    /// consentimento é por usuário e aplicativo, revogar derruba a conexão legítima já existente (achado I-2).
    /// </summary>
    private async Task DiscardTokenAsync(IMarketplaceConnector connector, ChannelApp app, ChannelCall call)
    {
        if (!connector.Capabilities.HasFlag(ConnectorCapabilities.RevokesByToken))
        {
            return;
        }

        try
        {
            await connector.RevokeAsync(app, call, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRevokeFailed(logger, connector.Channel, ex.GetType().Name);
        }
    }

    /// <summary>
    /// E-mail aos Proprietários (CA 18), pela fila, na mesma transação: quem conectou, quando, o canal e o apelido, com o caminho para desconectar. Sem token,
    /// <c>code</c>, id interno nem link que execute ação. Falha no envio fica no registro do e-mail e não desfaz a conexão.
    /// </summary>
    private async Task NotifyOwnersAsync(string template, string channelName, string accountName, Guid by, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var who = await users.DisplayNameAsync(by, cancellationToken) ?? "Um usuário da empresa";
        var model = new Dictionary<string, object?>
        {
            ["channel_name"] = channelName,
            ["account_name"] = accountName,
            ["connected_by"] = who,
            ["connected_at"] = BusinessTime.ToBusiness(at).ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.GetCultureInfo("pt-BR")),
            ["tenant_name"] = tenant.Resolved?.TradeName ?? tenant.Resolved?.LegalName,
        };
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            if (await users.EmailOfAsync(owner, cancellationToken) is { Length: > 0 } to)
            {
                email.Enqueue(template, to, model, "ChannelAccount");
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conector do canal {Channel} montou URL de autorização fora dos hosts declarados.")]
    private static partial void LogBadAuthorizationUrl(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Aplicativo do canal {Channel} sem segredo configurado na conclusão da conexão.")]
    private static partial void LogAppSecretMissing(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "O canal {Channel} recusou a credencial do aplicativo do ERP (erro do aplicativo, não da conta).")]
    private static partial void LogAppRefused(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Chamada ao canal {Channel} falhou no transporte ({Error}).")]
    private static partial void LogChannelCallFailed(ILogger logger, string channel, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível levantar o alerta do aplicativo do canal {Channel} ({Error}).")]
    private static partial void LogAlertFailed(ILogger logger, string channel, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revogação do acesso recém-obtido no canal {Channel} falhou ({Error}).")]
    private static partial void LogRevokeFailed(ILogger logger, string channel, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Gravação da conta do canal {Channel} falhou ({Error}); a reserva do vendedor foi solta.")]
    private static partial void LogConnectFailed(ILogger logger, string channel, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Compensação do índice de vendedores do canal {Channel} falhou ({Error}); use \"Liberar vendedor\" na plataforma.")]
    private static partial void LogCompensationFailed(ILogger logger, string channel, string error);
}
