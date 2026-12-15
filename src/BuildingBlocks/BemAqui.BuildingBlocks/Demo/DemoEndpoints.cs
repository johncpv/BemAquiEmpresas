using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.BuildingBlocks.Demo;

/// <summary>Metadado do endpoint travado na vitrine (DEMO-02 CA 16): a varredura dos testes acha a lista pela marca.</summary>
public sealed record ShowcaseLockedMetadata;

/// <summary>
/// Vitrine com usuários compartilhados (ADR 0063 §2; DEMO-02 CA 16): convidar, aceitar convite, desativar, mudar grupos, ativar 2FA e recuperar a senha respondem 409 <c>demo_showcase_locked</c>
/// ("Na vitrine, os usuários são fixos."), senão um visitante tranca os outros até a madrugada. No laboratório e nas demais empresas nada muda. Quem decide é o
/// catálogo (o tenant resolvido), nunca o host.
/// </summary>
public static class DemoEndpoints
{
    public static TBuilder LockedOnDemoShowcase<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.WithMetadata(new ShowcaseLockedMetadata());
        builder.AddEndpointFilter(async (context, next) =>
            IsShowcase(context.HttpContext) ? DemoErrors.ShowcaseLocked.ToProblem() : await next(context));
        return builder;
    }

    public static bool IsShowcase(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.RequestServices.GetService<TenantContextHolder>()?.Resolved is { IsDemoShowcase: true };
    }
}
