using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

internal static partial class CommercialEndpoints
{
    /// <summary>
    /// Assinaturas (REC-01a): módulo <c>subscriptions</c>. As condições do plano no orçamento e as assinaturas do contrato; toda rota confere o orçamento ou o
    /// contrato da rota (outro = 404). Salvar as condições também exige <c>quotes.edit</c> (no serviço).
    /// </summary>
    private static void MapSubscriptions(IEndpointRouteBuilder api)
    {
        var quotes = api.MapGroup("/quotes/{id:guid}/items/{itemId:guid}/subscription").WithTags("Assinaturas").RequireModule("subscriptions");
        quotes.MapGet(string.Empty, async (Guid id, Guid itemId, QuoteService service, CancellationToken ct) => (await service.SubscriptionAsync(id, itemId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("GetQuoteSubscription").Produces<QuoteSubscriptionView>();
        quotes.MapPut(string.Empty, async (Guid id, Guid itemId, QuoteSubscriptionInput input, QuoteService service, CancellationToken ct) =>
                (await service.SaveSubscriptionAsync(id, itemId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").WithName("SaveQuoteSubscription").Produces<QuoteSubscriptionView>();

        var contracts = api.MapGroup("/contracts/{id:guid}/subscriptions").WithTags("Assinaturas").RequireModule("subscriptions");
        contracts.MapGet(string.Empty, async (Guid id, ContractSubscriptionService service, CancellationToken ct) => (await service.ListAsync(id, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("ListContractSubscriptions").Produces<IReadOnlyList<ContractSubscriptionView>>();
        contracts.MapGet("/{subscriptionId:guid}", async (Guid id, Guid subscriptionId, ContractSubscriptionService service, CancellationToken ct) =>
                (await service.GetAsync(id, subscriptionId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("GetContractSubscription").Produces<ContractSubscriptionView>();
    }
}
