using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Identity.Application.ConnectedApps;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Identity.Endpoints;

/// <summary>
/// Aplicativos conectados (INT-01, ADR 0053): o ERP como servidor de autorização por tenant. A camada 1 é o módulo do aplicativo (403
/// <c>module_not_released</c> sem ele): o do aplicativo do pedido em <c>/oauth/connect</c> e no consentimento, o do aplicativo autenticado em <c>/oauth/token</c>
/// e <c>/oauth/revoke</c> (INT-06a-1 CA 5). Conectar, conferir, autorizar e cancelar: <c>settings.edit</c> (Proprietário). <c>/oauth/token</c> e
/// <c>/oauth/revoke</c> são anônimas de pessoa, autenticadas pelo cliente (<c>client_secret_basic</c>), com rate limit próprio e corpo fora do log
/// (ADR 0009 adendo de 26/11/2026). <c>/integration/connection</c> é do próprio aplicativo (esquema <c>App</c>).
/// </summary>
internal static class ConnectedAppEndpointsMap
{
    public static IEndpointRouteBuilder MapConnectedAppEndpoints(this IEndpointRouteBuilder api)
    {
        var oauth = api.MapGroup("/oauth").WithTags("Aplicativos conectados").WithMetadata(new RequiresAppModuleMetadata());
        oauth.MapPost("/connect", async (ConnectStartInput? input, HttpContext http, ICurrentUser user, IAppDefinitions apps, OAuthAuthorizeService service, CancellationToken ct) =>
                ClientGate(http, apps, input?.ClientId)
                ?? (await service.StartAsync(user.UserId!.Value, Host(http), input?.PairingCode, input?.ClientId, ct)).ToHttpResult())
            .RequirePermission("settings.edit").WithName("StartConectaConnection").Produces<ConnectStart>();
        oauth.MapPost("/authorize/inspect", async (AuthorizeRequest request, HttpContext http, ICurrentUser user, IAppDefinitions apps, OAuthAuthorizeService service, CancellationToken ct) =>
            {
                if (ClientGate(http, apps, request.ClientId) is { } gate)
                {
                    return gate;
                }

                // INT-06b CA 8: aplicativo parceiro exige também partner_apps.edit (a conferência é do serviço).
                return await service.CheckPartnerEditAsync(apps.Find(request.ClientId), user.UserId!.Value, ct) is { } denied
                    ? denied.ToProblem()
                    : Results.Ok(await service.InspectAsync(request, user.UserId!.Value, Host(http), ct));
            })
            .RequirePermission("settings.edit").RequireRateLimiting(ConnectedAppEndpoints.ConsentRateLimitPolicy).WithName("InspectOAuthAuthorize").Produces<AuthorizeInspection>();
        oauth.MapPost("/authorize/consent", async (AuthorizeConsentInput input, HttpContext http, ICurrentUser user, IAppDefinitions apps, OAuthAuthorizeService service, CancellationToken ct) =>
                ClientGate(http, apps, input.Request.ClientId)
                ?? (await service.ConsentAsync(input, user.UserId!.Value, Host(http), AuthEndpoints.Ip(http), ct)).ToHttpResult())
            .RequirePermission("settings.edit").RequireRateLimiting(ConnectedAppEndpoints.ConsentRateLimitPolicy).WithName("ConsentOAuthAuthorize").Produces<AuthorizeRedirect>();
        oauth.MapPost("/authorize/deny", async (AuthorizeRequest request, HttpContext http, ICurrentUser user, IAppDefinitions apps, OAuthAuthorizeService service, CancellationToken ct) =>
                ClientGate(http, apps, request.ClientId)
                ?? (await service.DenyAsync(request, user.UserId!.Value, Host(http), AuthEndpoints.Ip(http), ct)).ToHttpResult())
            .RequirePermission("settings.edit").RequireRateLimiting(ConnectedAppEndpoints.ConsentRateLimitPolicy).WithName("DenyOAuthAuthorize").Produces<AuthorizeRedirect>();

        oauth.MapPost("/token", TokenAsync).AllowAnonymous().RequireRateLimiting(ConnectedAppEndpoints.TokenRateLimitPolicy)
            .WithName("OAuthToken").Produces<OAuthTokenResponse>().Produces<OAuthError>(StatusCodes.Status400BadRequest);
        oauth.MapPost("/revoke", RevokeAsync).AllowAnonymous().RequireRateLimiting(ConnectedAppEndpoints.TokenRateLimitPolicy).WithName("OAuthRevoke");

        var apps = api.MapGroup("/connected-apps").WithTags("Aplicativos conectados").WithMetadata(new RequiresAppModuleMetadata());
        // INT-06b CA 2: a lista é filtrada no servidor, por aplicativo, pelas permissões de quem pede (o Conecta com conecta.view ou settings.view; os parceiros com partner_apps.view).
        apps.MapGet(string.Empty, async (ICurrentUser user, AppConnectService service, CancellationToken ct) => Results.Ok(await service.ListAsync(user.UserId!.Value, ct)))
            .RequireAnyPermissionOf("settings.view", "conecta.view", "partner_apps.view").WithName("ListConnectedApps").Produces<IReadOnlyList<ConnectedAppListItem>>();
        apps.MapGet("/conecta", async (AppConnectService service, CancellationToken ct) => Results.Ok(await service.PageAsync(ct)))
            .RequireModule(ModuleCatalog.ConectaCode).RequireAnyPermissionOf("settings.view", "conecta.view").WithName("GetConectaConnection").Produces<ConnectedAppPage>();
        apps.MapPost("/{id:guid}/revoke", async (Guid id, ICurrentUser user, AppConnectService service, CancellationToken ct) =>
                (await service.RevokeAsync(id, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("settings.edit").WithName("RevokeConnectedApp");

        // INT-06b: página, logo e desconectar do aplicativo parceiro. Toda rota passa pela guarda do clientId (PartnerAppAccess, CA 7): 404 sempre igual.
        var partners = api.MapGroup("/connected-apps/partners").WithTags("Aplicativos conectados").RequireModule(ModuleCatalog.PartnerAppsCode)
            .RequireRateLimiting(ConnectedAppEndpoints.PartnerPagesRateLimitPolicy); // INT-11 CA 27: por usuário, antes da guarda do clientId
        partners.MapGet("/{clientId}", async (string clientId, ICurrentUser user, AppConnectService service, CancellationToken ct) =>
                (await service.PartnerPageAsync(clientId, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("partner_apps.view").WithName("GetPartnerApp").Produces<PartnerAppPage>();
        partners.MapGet("/{clientId}/logo", PartnerLogoAsync)
            .RequirePermission("partner_apps.view").WithName("GetPartnerAppLogo").Produces(StatusCodes.Status200OK, contentType: "image/png");
        partners.MapPost("/{clientId}/disconnect", async (string clientId, ICurrentUser user, AppConnectService service, CancellationToken ct) =>
                (await service.DisconnectPartnerAsync(clientId, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("settings.edit").RequirePermission("partner_apps.edit").WithName("DisconnectPartnerApp");

        var integration = api.MapGroup("/integration").WithTags("Integração (aplicativos)").RequireRateLimiting(ConnectedAppEndpoints.RateLimitPolicy);
        integration.MapGet("/connection", async (HttpContext http, AppConnectService service, CancellationToken ct) =>
                AppClaims.ConnectionOf(http.User) is { } id && await service.SelfAsync(id, ct) is { } view ? Results.Ok(view) : ConnectedAppEndpoints.InvalidToken())
            .RequireConnectedAppSelf(AppContracts.IntegrationV1).WithName("GetIntegrationConnection").Produces<IntegrationConnectionView>();
        return api;
    }

    /// <summary>
    /// Logo do aplicativo parceiro (INT-06b CA 5): mesma guarda da página; só PNG ou JPEG (outro tipo, SVG inclusive, e aplicativo sem logo respondem o mesmo 404);
    /// <c>nosniff</c>, CSP fechada, cache privado de 5 min e ETag (<c>If-None-Match</c> responde 304).
    /// </summary>
    private static async Task<IResult> PartnerLogoAsync(string clientId, HttpContext http, IPartnerAppAccess access, IPartnerAppLogos logos, CancellationToken ct)
    {
        var app = await access.FindVisibleAsync(clientId, ct);
        if (app is null || !app.HasLogo || await logos.GetAsync(app.ClientId, ct) is not { } logo
            || logo.ContentType is not ("image/png" or "image/jpeg"))
        {
            return PartnerAppAccess.NotFound.ToProblem();
        }

        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        http.Response.Headers.CacheControl = "private, max-age=300";
        var etag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue("\"" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(logo.Content))[..32] + "\"");
        return Results.File(logo.Content, logo.ContentType, entityTag: etag);
    }

    /// <summary>
    /// Gate de pessoa do <c>/oauth/connect</c> e do consentimento (INT-11 CA 28): decide o módulo pelo <b>tipo do id</b>, não pela existência da definição.
    /// Ausente (nulo, vazio ou só espaços) ou igual ao do Conecta (ordinal) → módulo do Conecta; definição de configuração que não é de catálogo (sem
    /// liberação por empresa) → o módulo dela; qualquer outro valor (parceiro conhecido, desconhecido, em Rascunho ou fora do formato) → <c>partner_apps</c>.
    /// Sem o módulo, a resposta é a mesma para todos e não serve para descobrir quais <c>client_id</c> existem no catálogo.
    /// </summary>
    private static IResult? ClientGate(HttpContext http, IAppDefinitions apps, string? clientId)
    {
        var module = string.IsNullOrWhiteSpace(clientId) || string.Equals(clientId, apps.Conecta.ClientId, StringComparison.Ordinal)
            ? apps.Conecta.RequiredModule
            : apps.Find(clientId) is { RequiresTenantRelease: false } configured ? configured.RequiredModule : ModuleCatalog.PartnerAppsCode;
        return ModuleEndpoints.IsReleased(http, module) ? null : ModuleEndpoints.NotReleased(module);
    }

    /// <summary>403 <c>module_not_released</c> quando o módulo do aplicativo autenticado não está liberado no tenant do host.</summary>
    private static IResult? AppModuleGate(HttpContext http, AppDefinition? app) =>
        app is not null && !ModuleEndpoints.IsReleased(http, app.RequiredModule) ? ModuleEndpoints.NotReleased(app.RequiredModule) : null;

    /// <summary>
    /// INT-06a-2 CA 28: tenant em que nenhum aplicativo definido tem o módulo liberado responde 403 <c>module_not_released</c> (módulo do Conecta) <b>antes</b>
    /// de autenticar o cliente: não conta falha de autenticação nem cria linha, como antes da INT-06a-1.
    /// </summary>
    private static IResult? AnyAppModuleGate(HttpContext http, IAppDefinitions apps) =>
        apps.All.Any(a => ModuleEndpoints.IsReleased(http, a.RequiredModule)) ? null : ModuleEndpoints.NotReleased(apps.Conecta.RequiredModule);

    private static string Host(HttpContext http) => http.Request.Host.Host.ToLowerInvariant();

    private static void NoStore(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
    }

    private static IResult OAuthFailure(HttpContext http, OAuthError error)
    {
        if (error.IsClientError)
        {
            http.Response.Headers.WWWAuthenticate = "Basic realm=\"bemaqui\"";
            return Results.Json(error, statusCode: StatusCodes.Status401Unauthorized);
        }

        return Results.Json(error, statusCode: StatusCodes.Status400BadRequest);
    }

    private static readonly OAuthError InvalidClient = new(OAuthError.InvalidClient, "Autenticação do cliente recusada.");

    /// <summary>RFC 6749 §4.1.3 e §6 (CA 11 e 13): corpo em formulário, resposta sem cache, erros com corpo uniforme.</summary>
    private static async Task<IResult> TokenAsync(HttpContext http, OAuthTokenService service, IAppDefinitions apps, CancellationToken ct)
    {
        NoStore(http);
        // INT-12a CA 23: o ambiente errado responde só pelo prefixo do segredo, antes de tudo (módulo, corpo, client_id e hash).
        if (await service.EnvironmentMismatchAsync(http.Request.Headers.Authorization.ToString(), ct) is { } wrongEnvironment)
        {
            return OAuthFailure(http, wrongEnvironment);
        }

        if (AnyAppModuleGate(http, apps) is { } closed)
        {
            return closed;
        }

        if (!http.Request.HasFormContentType)
        {
            return OAuthFailure(http, new OAuthError(OAuthError.InvalidRequest, "Envie o pedido como application/x-www-form-urlencoded."));
        }

        var form = await http.Request.ReadFormAsync(ct);

        var app = await service.AuthenticateClientAsync(http.Request.Headers.Authorization.ToString(), Field(form, "client_id"), ct);
        if (app is null)
        {
            return OAuthFailure(http, InvalidClient);
        }

        if (AppModuleGate(http, app.Definition) is { } notReleased)
        {
            return notReleased;
        }

        var outcome = Field(form, "grant_type") switch
        {
            "authorization_code" => await service.ExchangeCodeAsync(app, Field(form, "code"), Field(form, "redirect_uri"), Field(form, "code_verifier"), AuthEndpoints.Ip(http), ct),
            "refresh_token" => await service.RefreshAsync(app, Field(form, "refresh_token"), ct),
            _ => (OAuthOutcome)new OAuthError(OAuthError.UnsupportedGrantType, "Use authorization_code ou refresh_token."),
        };
        return outcome.Response is { } response ? Results.Json(response) : OAuthFailure(http, outcome.Error!);
    }

    /// <summary>RFC 7009 (CA 22): token desconhecido também responde 200.</summary>
    private static async Task<IResult> RevokeAsync(HttpContext http, OAuthTokenService service, IAppDefinitions apps, CancellationToken ct)
    {
        NoStore(http);
        // INT-12a CA 23: o ambiente errado responde só pelo prefixo do segredo, antes de tudo (módulo, corpo, client_id e hash).
        if (await service.EnvironmentMismatchAsync(http.Request.Headers.Authorization.ToString(), ct) is { } wrongEnvironment)
        {
            return OAuthFailure(http, wrongEnvironment);
        }

        if (AnyAppModuleGate(http, apps) is { } closed)
        {
            return closed;
        }

        if (!http.Request.HasFormContentType)
        {
            return OAuthFailure(http, new OAuthError(OAuthError.InvalidRequest, "Envie o pedido como application/x-www-form-urlencoded."));
        }

        var form = await http.Request.ReadFormAsync(ct);

        var app = await service.AuthenticateClientAsync(http.Request.Headers.Authorization.ToString(), Field(form, "client_id"), ct);
        if (app is null)
        {
            return OAuthFailure(http, InvalidClient);
        }

        if (AppModuleGate(http, app.Definition) is { } notReleased)
        {
            return notReleased;
        }

        await service.RevokeAsync(app, Field(form, "token"), ct);
        return Results.Ok();
    }

    private static string? Field(IFormCollection form, string name) => form.TryGetValue(name, out var value) && value.Count == 1 ? value.ToString() : null;
}
