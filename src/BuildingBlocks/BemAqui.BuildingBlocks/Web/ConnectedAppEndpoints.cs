using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace BemAqui.BuildingBlocks.Web;

/// <summary>
/// Marca a rota de aplicativo conectado (INT-01 CA 15, ADR 0053 §4): aceita só o principal do esquema <c>App</c>, nunca uma pessoa. Só em
/// <c>/api/v1/integration/*</c>: o <c>EndpointAuthorizationTests</c> reprova o esquema em qualquer outra rota. <see cref="Self"/> marca as rotas
/// da própria conexão, que não pedem escopo de negócio (só token válido e o módulo do aplicativo). <see cref="Contract"/> é o contrato da rota (ADR 0058 §22):
/// o aplicativo só a chama se tiver esse contrato na definição.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class ConnectedAppEndpointAttribute(string contract, bool self = false) : Attribute
{
    public string Contract { get; } = contract;

    public bool Self { get; } = self;
}

/// <summary>
/// Camada 1 de uma rota que depende do aplicativo e não de um módulo fixo (INT-06a-1): o módulo exigido é o <c>RequiredModule</c> da definição do
/// aplicativo do token (<see cref="ConnectedAppGrant"/>) ou, nas rotas de pessoa de <c>/oauth/*</c>, o do aplicativo do pedido, conferido no serviço.
/// </summary>
public sealed record RequiresAppModuleMetadata;

/// <summary>Rota que só o aplicativo primeira parte chama (ADR 0058 §22): opt-out de WhatsApp, código de identidade e busca de cliente por documento ou telefone.</summary>
public sealed record FirstPartyOnlyMetadata;

public static class ConnectedAppEndpoints
{
    public const string PathPrefix = "/api/v1/integration";
    public const string InvalidTokenCode = "invalid_token";
    public const string InvalidTokenMessage = "Token inválido, vencido ou revogado. Renove o token ou conecte de novo.";
    public const string GrantorInactiveCode = "app_grantor_inactive";
    public const string GrantorInactiveMessage = "Quem autorizou o aplicativo perdeu o acesso. Um Proprietário precisa autorizar de novo.";
    public const string InsufficientScopeCode = "insufficient_scope";
    public const string InsufficientScopeMessage = "O aplicativo não tem permissão para esta ação.";

    /// <summary>Política de rate limit das rotas de aplicativo, por conexão (ADR 0053 §8; compartilhada com a INT-03).</summary>
    public const string RateLimitPolicy = "app-api";

    /// <summary><c>/oauth/token</c> e <c>/oauth/revoke</c>: 30 por minuto por IP e cliente (INT-01 CA 19).</summary>
    public const string TokenRateLimitPolicy = "oauth-token";

    /// <summary>Conferir, autorizar e cancelar o consentimento: 10 por minuto por usuário (INT-01 CA 19).</summary>
    public const string ConsentRateLimitPolicy = "oauth-consent";

    /// <summary>Rotas de pessoa da página do aplicativo parceiro (<c>/connected-apps/partners/*</c>): 120 por minuto por usuário no tenant (INT-11 CA 27).</summary>
    public const string PartnerPagesRateLimitPolicy = "partner-app-pages";

    /// <summary>"Enviar teste" da inscrição do aplicativo parceiro: 5 por minuto por inscrição (INT-15, revisão de segurança B1).</summary>
    public const string PartnerWebhookTestRateLimitPolicy = "partner-webhook-test";

    /// <summary>Mensagem do 429 do "Enviar teste".</summary>
    public const string PartnerWebhookTestLimitMessage = "Já foram enviados testes demais para esta inscrição. Aguarde um minuto e tente de novo.";

    public const string OAuthPathPrefix = "/api/v1/oauth";

    /// <summary>
    /// Exige o principal de aplicativo (policy <c>connected-app</c>) e o <paramref name="contract"/> da rota (<see cref="AppContracts"/>). Use no grupo
    /// <c>/api/v1/integration</c>, com <c>RequirePermission</c> por rota.
    /// </summary>
    public static TBuilder RequireConnectedApp<TBuilder>(this TBuilder builder, string contract)
        where TBuilder : IEndpointConventionBuilder => Mark(builder, contract, self: false);

    /// <summary>Rota da própria conexão: token válido e o módulo do aplicativo, sem escopo de negócio; também declara o <paramref name="contract"/>.</summary>
    public static TBuilder RequireConnectedAppSelf<TBuilder>(this TBuilder builder, string contract)
        where TBuilder : IEndpointConventionBuilder => Mark(builder, contract, self: true);

    /// <summary>Rota só do aplicativo primeira parte (ADR 0058 §22): soma-se ao <see cref="RequireConnectedApp{TBuilder}"/> ou ao <see cref="RequireConnectedAppSelf{TBuilder}"/>.</summary>
    public static TBuilder RequireFirstPartyApp<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.WithMetadata(new FirstPartyOnlyMetadata());
        return builder;
    }

    private static TBuilder Mark<TBuilder>(TBuilder builder, string contract, bool self)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!AppContracts.All.Contains(contract))
        {
            throw new ArgumentException("Contrato de rota desconhecido: " + contract, nameof(contract));
        }

        builder.WithMetadata(new ConnectedAppEndpointAttribute(contract, self));
        builder.WithMetadata(new RequiresAppModuleMetadata());
        builder.RequireAuthorization(AppClaims.Policy);
        return builder;
    }

    public static IResult InvalidToken() => Problem(StatusCodes.Status401Unauthorized, InvalidTokenCode, InvalidTokenMessage, "Token inválido");

    public static IResult GrantorInactive() => Problem(StatusCodes.Status401Unauthorized, GrantorInactiveCode, GrantorInactiveMessage, "Autorização suspensa");

    public static IResult InsufficientScope(string scope) =>
        Results.Problem(detail: InsufficientScopeMessage, statusCode: StatusCodes.Status403Forbidden, title: "Acesso negado",
            extensions: new Dictionary<string, object?> { ["code"] = InsufficientScopeCode, ["scope"] = scope });

    private static IResult Problem(int status, string code, string message, string title) =>
        Results.Problem(detail: message, statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
}
