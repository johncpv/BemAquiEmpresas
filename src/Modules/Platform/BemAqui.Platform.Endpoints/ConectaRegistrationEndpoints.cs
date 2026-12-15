using System.Security.Claims;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Platform.Application.Conecta;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Platform.Endpoints;

public sealed record RegisterConectaRequest(string? Host, string? Code, string? TotpCode);

public sealed record RevokeConectaRequest(string? TotpCode);

public sealed record ConectaProofResponse(string Binding);

/// <summary>
/// Plataforma → Conecta (INT-05): só no host da plataforma, com a sessão do super admin e o filtro de origem dos POST. A prova de domínio é a
/// única rota anônima, no host de tenant (ADR 0009, adendo de 30/11/2026).
/// </summary>
internal static class ConectaRegistrationEndpoints
{
    public static IEndpointRouteBuilder MapConectaRegistrationEndpoints(this IEndpointRouteBuilder api)
    {
        var conecta = api.MapGroup("/platform/conecta").WithTags("Plataforma").RequireAuthorization(PlatformSessionAuthenticationHandler.Policy)
            .AddEndpointFilter(PlatformAuthEndpoints.RequireSameOriginOnPost);

        conecta.MapGet(string.Empty, async (ConectaRegistrationService service, CancellationToken ct) => Results.Ok(await service.PageAsync(ct)))
            .WithName("GetConectaRegistration").Produces<ConectaRegistrationPage>();

        conecta.MapPost("/registrations", async (RegisterConectaRequest body, ClaimsPrincipal user, HttpContext http, ConectaRegistrationService service, CancellationToken ct) =>
                (await service.RegisterAsync(AdminId(user), body.Host, body.Code, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("RegisterConecta").Produces<ConectaRegistrationRow>();

        conecta.MapPost("/registrations/{id:guid}/confirm", async (Guid id, ClaimsPrincipal user, HttpContext http, ConectaRegistrationService service, CancellationToken ct) =>
                (await service.ConfirmAsync(AdminId(user), id, Ip(http), ct)).ToHttpResult())
            .WithName("ConfirmConectaRegistration").Produces<ConectaRegistrationRow>();

        conecta.MapPost("/registrations/{id:guid}/revoke", async (Guid id, RevokeConectaRequest body, ClaimsPrincipal user, HttpContext http, ConectaRegistrationService service, CancellationToken ct) =>
                (await service.RevokeAsync(AdminId(user), id, body.TotpCode, Ip(http), ct)).ToHttpResult())
            .WithName("RevokeConectaRegistration").Produces<ConectaRegistrationRow>();

        // CA 15: o Conecta busca o binding no host da empresa, uma vez; qualquer outro caso, 404 padrão (sem o binding).
        api.MapGet("/public/conecta-registration/{proofId}", async (string proofId, HttpContext http, ConectaRegistrationService service, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var binding = await service.ProofAsync(proofId, http.Request.Host.Host, ct);
                return binding is null ? Results.NotFound() : Results.Ok(new ConectaProofResponse(binding));
            })
            .AllowAnonymous()
            .RequireRateLimiting(ConectaRegistrationService.ProofRateLimitPolicy)
            .WithName("GetConectaRegistrationProof").Produces<ConectaProofResponse>()
            .WithTags("Plataforma");

        return api;
    }

    private static Guid AdminId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue("sub")!);

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
