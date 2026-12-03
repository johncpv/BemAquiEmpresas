using System.Text.Json.Serialization;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>Início da conexão no ERP (CA 1): o front navega para o Conecta com o host do tenant e a intenção.</summary>
public sealed record ConnectStart(string RedirectUrl);

/// <summary>
/// "Conectar" (INT-04 CA 9): o código de pareamento gerado no Conecta (<c>XXXX-XXXX</c>); opcional só em "Autorizar de novo". <paramref name="ClientId"/>
/// é o aplicativo a conectar; sem ele, o Conecta (INT-06a-1 CA 5).
/// </summary>
public sealed record ConnectStartInput(string? PairingCode, string? ClientId = null);

/// <summary>Pedido do <c>/oauth/authorize</c>, como chegou na URL; o front repassa sem alterar (CA 3).</summary>
public sealed record AuthorizeRequest(
    string? ResponseType,
    string? ClientId,
    string? RedirectUri,
    string? Scope,
    string? State,
    string? CodeChallenge,
    string? CodeChallengeMethod,
    string? Intent,
    string? AccountLabel);

/// <summary>Consentimento: o pedido e o código do aplicativo autenticador (2FA de novo, CA 7).</summary>
public sealed record AuthorizeConsentInput(AuthorizeRequest Request, string? Code);

public sealed record AppScopeView(string Scope, string Text);

/// <summary>
/// Resultado da conferência (CA 3 a 6): <c>consent</c> mostra a tela; <c>error</c> mostra o erro no ERP, sem redirecionar; <c>redirect</c> volta ao
/// aplicativo com o erro OAuth e o <c>state</c>.
/// </summary>
public sealed record AuthorizeInspection(
    string Outcome,
    string? ErrorCode,
    string? Message,
    string? RedirectTo,
    string? AppName,
    string? AccountLabel,
    string? TenantName,
    IReadOnlyList<AppScopeView> Granted,
    IReadOnlyList<AppScopeView> NotHeld,
    string? SettingsPath = null)
{
    public const string Consent = "consent";
    public const string Error = "error";
    public const string Redirect = "redirect";
}

public sealed record AuthorizeRedirect(string RedirectTo);

/// <summary>Resposta do <c>/oauth/token</c> (RFC 6749 §5.1), com a conexão e o segredo dos avisos (INT-02, uma vez só).</summary>
public sealed record OAuthTokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("refresh_token")] string RefreshToken,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("connection_id")] Guid ConnectionId,
    [property: JsonPropertyName("webhook_secret")] string? WebhookSecret);

/// <summary>Erro do OAuth (RFC 6749 §5.2): corpo uniforme.</summary>
public sealed record OAuthError(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("error_description")] string Description,
    [property: JsonPropertyName("code")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null)
{
    public bool IsClientError => Error == InvalidClient;

    /// <summary>
    /// Segredo do ambiente errado (INT-12a CA 23): 401 <c>invalid_client</c> com <c>code</c> <c>sandbox_only</c> ou <c>live_only</c>, decidido só pelo prefixo.
    /// </summary>
    public static OAuthError WrongEnvironment(string code) => new(InvalidClient,
        code == BemAqui.BuildingBlocks.Sandbox.SandboxErrors.SandboxOnlyCode
            ? "Credencial de teste: vale só em empresa de teste."
            : "Credencial de produção: não vale em empresa de teste.",
        code);

    public const string InvalidClient = "invalid_client";
    public const string InvalidGrant = "invalid_grant";
    public const string InvalidRequest = "invalid_request";
    public const string UnsupportedGrantType = "unsupported_grant_type";
}

/// <summary>Situação da conexão na tela (CA 20): chip, motivo em linguagem simples e a ação.</summary>
public sealed record AppConnectionView(
    Guid Id,
    string Status,
    string Reason,
    string StatusText,
    string ReasonText,
    string? AccountLabel,
    Guid GrantorUserId,
    string? GrantorName,
    DateTimeOffset ConnectedAt,
    DateTimeOffset ReconsentDueAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt,
    IReadOnlyList<AppScopeView> Scopes,
    IReadOnlyList<AppScopeView>? CanGain = null);

/// <summary>Página Configurações → Integrações → Conecta: o aplicativo, o que ele pode pedir e a última conexão (ativa, suspensa ou a revogada mais recente).</summary>
public sealed record ConnectedAppPage(string ClientId, string Name, bool Configured, IReadOnlyList<AppScopeView> AllowedScopes, AppConnectionView? Connection);

/// <summary>
/// Cartão da lista Configurações → Integrações → Aplicativos (INT-06b CA 2): o Conecta (<c>first_party</c>) e os parceiros (<c>partner</c>) que a pessoa pode ver,
/// com ou sem conexão. <see cref="AppStatus"/> é <c>Homologated</c> ou <c>Suspended</c>; <see cref="Path"/> é a tela do aplicativo no ERP. Nunca traz
/// endereço de retorno, de início ou de avisos, segredo, contato técnico nem o motivo escrito pela plataforma.
/// </summary>
public sealed record ConnectedAppListItem(
    string ClientId,
    string Name,
    AppConnectionView? Connection,
    string Kind,
    string Description,
    bool HasLogo,
    string AppStatus,
    string Path)
{
    public const string FirstParty = "first_party";
    public const string Partner = "partner";
}

/// <summary>
/// Página de um aplicativo parceiro (INT-06b CA 7 e 9). <see cref="AllowedScopes"/> é o que o aplicativo poderia receber de quem está vendo e
/// <see cref="NotHeld"/> o que ficaria de fora (módulo da empresa ou acesso de quem vê), calculados no servidor. <see cref="ReceivesEvents"/> diz só se o aplicativo
/// tem endereço de avisos (nunca o endereço).
/// </summary>
public sealed record PartnerAppPage(
    string ClientId,
    string Name,
    string Description,
    bool HasLogo,
    string AppStatus,
    bool Configured,
    bool RequiresPairing,
    bool ReceivesEvents,
    IReadOnlyList<AppScopeView> AllowedScopes,
    IReadOnlyList<AppScopeView> NotHeld,
    AppConnectionView? Connection);

/// <summary>A própria conexão vista pelo aplicativo (<c>GET /api/v1/integration/connection</c>).</summary>
public sealed record IntegrationConnectionView(
    [property: JsonPropertyName("connection_id")] Guid ConnectionId,
    [property: JsonPropertyName("app")] string App,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("scopes")] IReadOnlyList<string> Scopes,
    [property: JsonPropertyName("account_label")] string? AccountLabel,
    [property: JsonPropertyName("connected_at")] DateTimeOffset ConnectedAt,
    [property: JsonPropertyName("reconsent_due_at")] DateTimeOffset ReconsentDueAt);
