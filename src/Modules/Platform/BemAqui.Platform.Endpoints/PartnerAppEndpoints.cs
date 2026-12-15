using System.Security.Claims;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Platform.Endpoints;

public sealed record UpdatePartnerAppRequest(PartnerAppInput App, uint Version, string? TotpCode);

public sealed record PartnerAppTransitionRequest(string To, string? Reason, string? TotpCode, uint Version);

public sealed record PartnerAppTotpRequest(string? TotpCode);

public sealed record PartnerAppReasonRequest(string? Reason, string? TotpCode);

public sealed record PartnerAppReleaseRequest(string TenantKey, string? TotpCode);

/// <summary>
/// Plataforma → Aplicativos parceiros (INT-11): só no host da plataforma (o middleware responde 404 em host de tenant antes de autenticar), com a sessão do
/// super admin e o filtro de origem em toda escrita. O <c>clientId</c> da rota fora do formato responde 404 antes de qualquer leitura. As ações marcadas com 2FA
/// levam o <c>totpCode</c> no corpo (CA 14).
/// </summary>
internal static class PartnerAppEndpoints
{
    public static IEndpointRouteBuilder MapPartnerAppEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/platform/partner-apps").WithTags("Plataforma").RequireAuthorization(PlatformSessionAuthenticationHandler.Policy)
            .AddEndpointFilter(PlatformAuthEndpoints.RequireSameOriginOnPost).AddEndpointFilter(ClientIdFormat);

        group.MapGet(string.Empty, async (int? page, int? pageSize, string? q, string? status, PartnerAppAdminService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), q, status, ct)))
            .WithName("ListPartnerApps").Produces<PagedList<PartnerAppListItem>>();

        group.MapGet("/options", () => Results.Ok(PartnerAppAdminService.Options())).WithName("GetPartnerAppOptions").Produces<PartnerAppOptions>();

        group.MapPost(string.Empty, async (PartnerAppInput body, ClaimsPrincipal user, HttpContext http, PartnerAppAdminService service, CancellationToken ct) =>
                (await service.CreateAsync(AdminId(user), body, Ip(http), ct)).ToHttpResult())
            .WithName("CreatePartnerApp").Produces<PartnerAppDetail>();

        group.MapGet("/{clientId}", async (string clientId, PartnerAppAdminService service, CancellationToken ct) => (await service.GetAsync(clientId, ct)).ToHttpResult())
            .WithName("GetPlatformPartnerApp").Produces<PartnerAppDetail>();

        group.MapPut("/{clientId}", async (string clientId, UpdatePartnerAppRequest body, ClaimsPrincipal user, HttpContext http, PartnerAppAdminService service, CancellationToken ct) =>
                (await service.UpdateAsync(AdminId(user), clientId, body.App, body.Version, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("UpdatePartnerApp").Produces<PartnerAppDetail>();

        group.MapDelete("/{clientId}", async (string clientId, ClaimsPrincipal user, HttpContext http, PartnerAppAdminService service, CancellationToken ct) =>
                (await service.DiscardAsync(AdminId(user), clientId, Ip(http), ct)).ToHttpResult())
            .WithName("DiscardPartnerApp");

        // CA 8: o servidor nem lê corpo maior que 1,1 MiB; o tipo sai da assinatura do arquivo, nunca do Content-Type.
        group.MapPut("/{clientId}/logo", async (string clientId, IFormFile file, [FromForm] string? totpCode, ClaimsPrincipal user, HttpContext http,
                PartnerAppAdminService service, CancellationToken ct) =>
            {
                if (file.Length is <= 0 or > PartnerAppLogoRules.MaxBytes)
                {
                    return Error.Validation(Error.Codes.Validation, PartnerAppLogoRules.Refused).ToProblem();
                }

                using var buffer = new MemoryStream((int)file.Length);
                await using (var content = file.OpenReadStream())
                {
                    await content.CopyToAsync(buffer, ct);
                }

                return (await service.SetLogoAsync(AdminId(user), clientId, buffer.ToArray(), totpCode, Ip(http), ct)).ToHttpResult();
            })
            .DisableAntiforgery() // a proteção da plataforma é por origem igual e cabeçalho de CSRF (filtro do grupo)
            .WithMetadata(new RequestSizeLimitAttribute(PartnerAppLogoRules.RequestLimit))
            .WithName("UploadPartnerAppLogo");

        group.MapPost("/{clientId}/logo/remove", async (string clientId, PartnerAppTotpRequest body, ClaimsPrincipal user, HttpContext http, PartnerAppAdminService service,
                CancellationToken ct) => (await service.RemoveLogoAsync(AdminId(user), clientId, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("RemovePartnerAppLogo");

        group.MapGet("/{clientId}/logo", async (string clientId, HttpContext http, PartnerAppAdminService service, CancellationToken ct) =>
            {
                if (await service.LogoAsync(clientId, ct) is not { } logo)
                {
                    return PartnerAppSupport.NotFound.ToProblem();
                }

                http.Response.Headers.XContentTypeOptions = "nosniff";
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
                http.Response.Headers.CacheControl = "private, no-store";
                return Results.File(logo.Content, logo.ContentType);
            })
            .WithName("GetPlatformPartnerAppLogo").Produces(StatusCodes.Status200OK, contentType: "image/png");

        group.MapPost("/{clientId}/transitions", async (string clientId, PartnerAppTransitionRequest body, ClaimsPrincipal user, HttpContext http, PartnerAppAdminService service,
                CancellationToken ct) => (await service.MoveAsync(AdminId(user), clientId, body.To, body.Reason, body.Version, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("MovePartnerApp").Produces<PartnerAppTransitionResult>();

        group.MapGet("/{clientId}/history", async (string clientId, int? page, int? pageSize, PartnerAppAdminService service, CancellationToken ct) =>
                (await service.HistoryAsync(clientId, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)).ToHttpResult())
            .WithName("GetPartnerAppHistory").Produces<PagedList<PartnerAppHistoryRow>>();

        // INT-17: checklist de homologação (aba Homologação). Ler monta a evidência nas empresas de teste; marcar e desmarcar item manual são auditados.
        group.MapGet("/{clientId}/checklist", async (string clientId, PartnerAppChecklistService service, CancellationToken ct) =>
                (await service.GetAsync(clientId, ct)).ToHttpResult())
            .WithName("GetPartnerAppChecklist").Produces<PartnerAppChecklistView>();

        group.MapPost("/{clientId}/checklist/{item}/mark", async (string clientId, string item, PartnerChecklistMarkRequest body, ClaimsPrincipal user, HttpContext http,
                PartnerAppChecklistService service, CancellationToken ct) => (await service.MarkAsync(AdminId(user), clientId, item, body.Note, Ip(http), ct)).ToHttpResult())
            .WithName("MarkPartnerAppChecklistItem").Produces<PartnerAppChecklistView>();

        group.MapPost("/{clientId}/checklist/{item}/unmark", async (string clientId, string item, ClaimsPrincipal user, HttpContext http, PartnerAppChecklistService service,
                CancellationToken ct) => (await service.UnmarkAsync(AdminId(user), clientId, item, Ip(http), ct)).ToHttpResult())
            .WithName("UnmarkPartnerAppChecklistItem").Produces<PartnerAppChecklistView>();

        group.MapGet("/{clientId}/credentials", async (string clientId, PartnerAppCredentialService service, CancellationToken ct) =>
                (await service.ListAsync(clientId, ct)).ToHttpResult())
            .WithName("ListPartnerAppCredentials").Produces<IReadOnlyList<PartnerAppSecretRow>>();

        group.MapPost("/{clientId}/credentials/{environment}/generate", async (string clientId, string environment, PartnerAppTotpRequest body, ClaimsPrincipal user,
                HttpContext http, PartnerAppCredentialService service, CancellationToken ct) =>
            {
                NoStore(http);
                return (await service.GenerateAsync(AdminId(user), clientId, environment, body.TotpCode, Ip(http), ct)).ToHttpResult();
            })
            .WithName("GeneratePartnerAppCredential").Produces<PartnerAppSecretIssued>();

        group.MapPost("/{clientId}/credentials/{environment}/rotate", async (string clientId, string environment, PartnerAppTotpRequest body, ClaimsPrincipal user,
                HttpContext http, PartnerAppCredentialService service, CancellationToken ct) =>
            {
                NoStore(http);
                return (await service.RotateAsync(AdminId(user), clientId, environment, body.TotpCode, Ip(http), ct)).ToHttpResult();
            })
            .WithName("RotatePartnerAppCredential").Produces<PartnerAppSecretIssued>();

        group.MapPost("/{clientId}/credentials/{secretId:guid}/revoke", async (string clientId, Guid secretId, PartnerAppReasonRequest body, ClaimsPrincipal user,
                HttpContext http, PartnerAppCredentialService service, CancellationToken ct) =>
                (await service.RevokeAsync(AdminId(user), clientId, secretId, body.Reason, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("RevokePartnerAppCredential").Produces<PartnerAppRevokeResult>();

        group.MapGet("/{clientId}/releases", async (string clientId, PartnerAppReleaseService service, CancellationToken ct) =>
                (await service.ListAsync(clientId, ct)).ToHttpResult())
            .WithName("ListPartnerAppReleases").Produces<PartnerAppReleasesView>();

        group.MapPost("/{clientId}/releases", async (string clientId, PartnerAppReleaseRequest body, ClaimsPrincipal user, HttpContext http, PartnerAppReleaseService service,
                CancellationToken ct) => (await service.ReleaseAsync(AdminId(user), clientId, body.TenantKey, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("ReleasePartnerApp").Produces<PartnerAppReleaseRow>();

        group.MapPost("/{clientId}/releases/{tenantKey}/withdraw", async (string clientId, string tenantKey, PartnerAppReasonRequest body, ClaimsPrincipal user,
                HttpContext http, PartnerAppReleaseService service, CancellationToken ct) =>
                (await service.WithdrawAsync(AdminId(user), clientId, tenantKey, body.Reason, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("WithdrawPartnerAppRelease").Produces<PartnerAppWithdrawResult>();

        group.MapPost("/{clientId}/releases/{tenantKey}/withdraw/retry", async (string clientId, string tenantKey, PartnerAppReleaseService service, CancellationToken ct) =>
                (await service.RetryWithdrawalAsync(clientId, tenantKey, ct)).ToHttpResult())
            .WithName("RetryPartnerAppWithdrawal");

        return api;
    }

    /// <summary>Restrição do <c>clientId</c> da rota (o formato da carga): fora dele, 404, sem ler o catálogo.</summary>
    private static async ValueTask<object?> ClientIdFormat(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.HttpContext.Request.RouteValues.TryGetValue("clientId", out var value) && !PartnerAppRules.IsClientIdFormat(value as string)
            ? PartnerAppSupport.NotFound.ToProblem()
            : await next(context);

    private static void NoStore(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
    }

    private static Guid AdminId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sub")!);

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
