using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Web;
using BemAqui.SharedKernel;
using Microsoft.Extensions.Options;

namespace BemAqui.Host.Tenancy;

/// <summary>
/// Teto diário de escritas na API de integração por empresa de teste (revisão de segurança da INT-12a, I3; <c>Platform:Sandbox:IntegrationWritesPerDay</c>,
/// padrão 5.000): depois da autenticação do aplicativo e do limite por minuto, toda escrita em <c>/api/v1/integration/*</c> de um aplicativo autenticado numa
/// empresa de teste consome uma vaga do dia; acabou, 429 <c>sandbox_quota_exceeded</c>. Pedido sem aplicativo autenticado não consome (a rota responde 401
/// depois), para que ninguém esgote a cota de um parceiro sem a credencial. Empresa real não passa por aqui.
/// </summary>
public sealed class SandboxIntegrationQuotaMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, TenantContextHolder tenant, SandboxQuota quota, IOptions<SandboxOptions> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentNullException.ThrowIfNull(quota);
        ArgumentNullException.ThrowIfNull(options);
        var method = context.Request.Method;
        if (tenant.Resolved is { IsSandbox: true } sandbox
            && !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
            && context.Request.Path.StartsWithSegments(ConnectedAppEndpoints.PathPrefix, StringComparison.OrdinalIgnoreCase)
            && AppClaims.ConnectionOf(context.User) is not null
            && !quota.TryTakeIntegrationWrite(sandbox.Tenant.Id))
        {
            await Error.TooManyRequests(SandboxErrors.QuotaExceededCode, SandboxErrors.IntegrationWritesMessage(options.Value.IntegrationWritesPerDay))
                .ToProblem().ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
