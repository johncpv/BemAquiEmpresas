using System.Security.Claims;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Application.Tenants;
using BemAqui.Platform.Infrastructure.Provisioning;
using BemAqui.SharedKernel;
using Hangfire;
using Hangfire.States;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Platform.Endpoints;

/// <summary>
/// Pedido da tela "Provisionar tenant"; <c>Profiles</c> é o passo "Perfil de negócio" e "Segmento" (PERF-02). <c>Sandbox</c> e <c>TotpCode</c> (INT-12a CA 4 e
/// 5): empresa de teste, com 2FA de novo; com ela, <c>Host</c> é proibido (o servidor monta).
/// </summary>
public sealed record ProvisionTenantRequest(string Key, string LegalName, string? TradeName, string? Document, string? Host, string OwnerEmail, string? Plan,
    IReadOnlyList<ProfileChoice>? Profiles = null, bool Sandbox = false, string? TotpCode = null);

public sealed record SuspendTenantRequest(string Reason);

/// <summary>Confirmação das ações de demonstração: a chave da empresa digitada (DEMO-03).</summary>
public sealed record DemoActionRequest(string Confirmation);

public sealed record ProvisionAccepted(string Key);

/// <summary>
/// Tenants no painel da plataforma (FND-03b), só no host da plataforma e com a sessão do super admin. Provisionar e
/// retomar rodam em job (fila maintenance); a tela acompanha pelo log de etapas.
/// </summary>
internal static class PlatformTenantEndpoints
{
    public static IEndpointRouteBuilder MapPlatformTenantEndpoints(this IEndpointRouteBuilder api)
    {
        var platform = api.MapGroup("/platform").WithTags("Plataforma").RequireAuthorization(PlatformSessionAuthenticationHandler.Policy).AddEndpointFilter(PlatformAuthEndpoints.RequireSameOriginOnPost);

        platform.MapGet("/plans", async (TenantAdminService service, CancellationToken ct) => Results.Ok(await service.PlansAsync(ct)))
            .WithName("ListPlans").Produces<IReadOnlyList<string>>();

        var tenants = platform.MapGroup("/tenants");
        tenants.MapGet(string.Empty, async (int? page, int? pageSize, string? sort, string? q, string? kind, TenantAdminService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize, sort).Normalize(), q, kind, ct)))
            .WithName("ListTenants").Produces<PagedList<TenantRow>>();

        tenants.MapGet("/{key}", async (string key, TenantAdminService service, CancellationToken ct) => (await service.GetAsync(key, ct)).ToHttpResult())
            .WithName("GetTenant").Produces<TenantDetail>();

        tenants.MapPost(string.Empty, async (ProvisionTenantRequest body, ClaimsPrincipal user, HttpContext http, TenantAdminService service, IBackgroundJobClient jobs, CancellationToken ct) =>
            {
                var request = new ProvisionRequest(body.Key?.Trim() ?? string.Empty, body.LegalName, body.Document, body.Host ?? string.Empty, body.OwnerEmail?.Trim() ?? string.Empty,
                    body.Sandbox ? null : body.Plan, TradeName: body.Sandbox ? null : body.TradeName,
                    Profiles: body.Sandbox ? null : body.Profiles?.Select(p => p with { Code = p.Code?.Trim() ?? string.Empty, Segment = string.IsNullOrWhiteSpace(p.Segment) ? null : p.Segment.Trim() }).ToList(),
                    RequestedBy: AdminId(user), Sandbox: body.Sandbox);
                if (body.Sandbox && await service.SandboxPreflightAsync(ct) is { } closed)
                {
                    return closed.ToProblem();
                }

                if (await service.ValidateNewAsync(request, ct) is { } invalid)
                {
                    return invalid.ToProblem();
                }

                // INT-12a P14: a empresa de teste cria um Proprietário externo dentro do SaaS; 2FA de novo, fora de transação.
                if (body.Sandbox)
                {
                    if (AdminId(user) is not { } adminId)
                    {
                        return Results.Unauthorized();
                    }

                    if (await service.StepUpAsync(adminId, body.TotpCode, TenantAdminService.ActionSandboxProvision, Ip(http), ct) is { } denied)
                    {
                        return denied.ToProblem();
                    }

                    request = request with { Host = string.Empty, LegalName = ProvisioningService.SandboxLegalName(request.LegalName) };
                }

                await service.AuditAsync(request.Key, "TenantProvisionRequested", AdminId(user), Ip(http), request.Sandbox
                    ? new { request.Key, request.LegalName, sandbox = true, ownerEmail = request.OwnerEmail }
                    : new { request.Key, request.LegalName, request.Host, request.Plan, request.Profiles }, ct);
                jobs.Create<ProvisionTenantJob>(j => j.ExecuteAsync(request, CancellationToken.None), new EnqueuedState(JobQueues.Maintenance));
                return Results.Accepted("/api/v1/platform/tenants/" + request.Key, new ProvisionAccepted(request.Key));
            })
            .WithName("ProvisionTenant").Produces<ProvisionAccepted>(StatusCodes.Status202Accepted);

        tenants.MapPost("/{key}/resume", async (string key, ClaimsPrincipal user, HttpContext http, TenantAdminService service, IBackgroundJobClient jobs, CancellationToken ct) =>
            {
                var request = new ProvisionRequest(key, string.Empty, null, string.Empty, string.Empty, null, Resume: true);
                await service.AuditAsync(key, "TenantProvisionResumed", AdminId(user), Ip(http), new { key }, ct);
                jobs.Create<ProvisionTenantJob>(j => j.ExecuteAsync(request, CancellationToken.None), new EnqueuedState(JobQueues.Maintenance));
                return Results.Accepted("/api/v1/platform/tenants/" + key, new ProvisionAccepted(key));
            })
            .WithName("ResumeTenantProvisioning").Produces<ProvisionAccepted>(StatusCodes.Status202Accepted);

        // INT-12a CA 7 e 14: aba "Ambiente de teste" e endereços de convite aprovados (404 fora de empresa de teste, antes do 2FA).
        tenants.MapGet("/{key}/sandbox", async (string key, TenantAdminService service, CancellationToken ct) => (await service.GetSandboxAsync(key, ct)).ToHttpResult())
            .WithName("GetTenantSandbox").Produces<SandboxView>();

        tenants.MapPost("/{key}/sandbox/invite-addresses", async (string key, ApproveSandboxInviteAddressRequest body, ClaimsPrincipal user, HttpContext http, TenantAdminService service,
                CancellationToken ct) => AdminId(user) is { } adminId
                    ? (await service.ApproveInviteAddressAsync(key, body.Email, body.TotpCode, adminId, Ip(http), ct)).ToHttpResult()
                    : Results.Unauthorized())
            .WithName("ApproveTenantSandboxInviteAddress").Produces<SandboxView>();

        tenants.MapPost("/{key}/suspend", async (string key, SuspendTenantRequest body, ClaimsPrincipal user, HttpContext http, TenantAdminService service, CancellationToken ct) =>
                (await service.SuspendAsync(key, body.Reason, AdminId(user), Ip(http), ct)).ToHttpResult())
            .WithName("SuspendTenant");

        tenants.MapPost("/{key}/reactivate", async (string key, ClaimsPrincipal user, HttpContext http, TenantAdminService service, CancellationToken ct) =>
                (await service.ReactivateAsync(key, AdminId(user), Ip(http), ct)).ToHttpResult())
            .WithName("ReactivateTenant");

        // DEMO-03 CA 14 (pedido do PO de 15/12/2026): "Restaurar a vitrine agora" e "Recarregar do modelo" no laboratório, só super admin (a sessão da
        // Plataforma), com a chave digitada e auditoria; o motor roda no job.
        tenants.MapPost("/{key}/demo/restore", async (string key, DemoActionRequest body, ClaimsPrincipal user, HttpContext http, TenantAdminService service, IServiceProvider services,
                CancellationToken ct) => await DemoActionAsync(key, body, user, http, service, services, "DemoShowcaseRestoreRequested", (a, by) => a.RestoreShowcaseAsync(key, body.Confirmation, by, ct), ct))
            .WithName("RestoreDemoShowcase").Produces(StatusCodes.Status202Accepted);

        tenants.MapPost("/{key}/demo/reload", async (string key, DemoActionRequest body, ClaimsPrincipal user, HttpContext http, TenantAdminService service, IServiceProvider services,
                CancellationToken ct) => await DemoActionAsync(key, body, user, http, service, services, "DemoLabReloadRequested", (a, by) => a.ReloadLabAsync(key, body.Confirmation, by, ct), ct))
            .WithName("ReloadDemoLab").Produces(StatusCodes.Status202Accepted);

        return api;
    }

    private static async Task<IResult> DemoActionAsync(string key, DemoActionRequest body, ClaimsPrincipal user, HttpContext http, TenantAdminService service, IServiceProvider services,
        string auditAction, Func<BemAqui.Platform.Application.Demo.IDemoActions, string, Task<Result>> action, CancellationToken ct)
    {
        if (AdminId(user) is not { } adminId || services.GetService<BemAqui.Platform.Application.Demo.IDemoActions>() is not { } actions)
        {
            return Results.NotFound();
        }

        // B6 da revisão do #484: o pedido fica na auditoria antes de enfileirar, e a recusa (chave errada, ramo ocupado, papel errado) também.
        var entity = key.Length > 64 ? key[..64] : key;
        var confirmation = body.Confirmation is { Length: > 64 } typed ? typed[..64] : body.Confirmation;
        await service.AuditAsync(entity, auditAction, adminId, Ip(http), new { key = entity, confirmation }, ct);
        var result = await action(actions, "admin:" + adminId.ToString("D"));
        if (result.IsFailure)
        {
            await service.AuditAsync(entity, auditAction.Replace("Requested", "Refused", StringComparison.Ordinal), adminId, Ip(http),
                new { key = entity, code = result.Error!.Code }, CancellationToken.None);
            return result.ToHttpResult();
        }

        return Results.Accepted("/api/v1/platform/tenants/" + key);
    }

    private static Guid? AdminId(ClaimsPrincipal user) => Guid.TryParse(user.FindFirstValue("sub"), out var id) ? id : null;

    private static string? Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString();
}
