using System.Reflection;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.Commercial.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Commercial.Endpoints;

public sealed class CommercialModule : IModule
{
    public string Code => "commercial";

    public Assembly? PersistenceAssembly => typeof(CommercialInfrastructure).Assembly;

    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddCommercialInfrastructure();

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapCommercialEndpoints();
        endpoints.MapPartnerContracts(); // INT-07b: /api/v1/integration/contracts (contrato partner-finance-v1)
        endpoints.MapPartnerSubscriptions(); // REC-01g: /api/v1/integration/subscriptions (uso da assinatura, contrato partner-finance-v1)
        endpoints.MapIntegrationProjects(); // INT-03: /api/v1/integration/customers/{id}/projects
        endpoints.MapIntegrationQuoteRequests(); // ATD-03b: /api/v1/integration/quote-requests
    }
}
