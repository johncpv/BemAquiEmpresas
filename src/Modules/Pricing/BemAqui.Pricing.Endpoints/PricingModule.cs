using System.Reflection;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.Pricing.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Pricing.Endpoints;

/// <summary>Precificação (PRC-01, ADR 0055): dono do schema <c>pricing</c> e das rotas <c>/api/v1/pricing/…</c>.</summary>
public sealed class PricingModule : IModule
{
    public string Code => "pricing";

    public Assembly? PersistenceAssembly => typeof(PricingInfrastructure).Assembly;

    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddPricingInfrastructure();

    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapPricingEndpoints();
}
