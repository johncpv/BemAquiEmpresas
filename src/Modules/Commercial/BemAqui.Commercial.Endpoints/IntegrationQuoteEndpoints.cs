using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

/// <summary>
/// Pedido de orçamento do aplicativo (ATD-03b CA 1): cliente, id externo (obrigatório) e o texto do que o cliente pediu (até 2.000 caracteres, texto
/// puro). Origem, aplicativo, autor e atendente vêm do token e do <c>BemAqui-On-Behalf-Of</c>, nunca do corpo: campo desconhecido é recusado.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IntegrationQuoteRequestInput(Guid CustomerId, string? ExternalId, string? Request);

/// <summary>Resposta do pedido de orçamento: id, número <c>ORC-…</c>, situação (<c>Draft</c>) e data. Sem preço, custo nem dado do cliente.</summary>
public sealed record IntegrationQuoteRequest(Guid Id, string Number, QuoteStatus Status, DateTimeOffset CreatedAt);

/// <summary>
/// <c>POST /api/v1/integration/quote-requests</c> com <c>quotes.create</c> (ATD-03b): orçamento em rascunho no Comercial, fino sobre o
/// <see cref="QuoteRequestService"/>. Idempotente por aplicativo: a <c>Idempotency-Key</c> e o id externo valem por aplicativo (reconectar não perde; o banco do tenant separa as empresas).
/// </summary>
public static class IntegrationQuoteEndpoints
{
    public static void MapIntegrationQuoteRequests(this IEndpointRouteBuilder api)
    {
        api.MapIntegrationGroup().MapPost("/quote-requests", CreateAsync).RequirePermission("quotes.create").RequireIdempotencyKey()
            .WithName("IntegrationCreateQuoteRequest").Produces<IntegrationQuoteRequest>(StatusCodes.Status201Created).Produces<IntegrationQuoteRequest>();
    }

    private static async Task<IResult> CreateAsync(IntegrationQuoteRequestInput input, ConnectedAppContext app, QuoteRequestService service, CancellationToken ct)
    {
        var outcome = await service.RequestAsync(new QuoteRequestInput(input.CustomerId, input.ExternalId, input.Request), Actor(app), ct);
        if (outcome.RetryAfter is { } wait)
        {
            return IntegrationApi.RateLimited(wait, outcome.LimitMessage ?? "Muitos pedidos de orçamento. Tente mais tarde.");
        }

        if (outcome.Error is { } error)
        {
            return error.Type == ErrorType.NotFound ? IntegrationApi.NotFound() : error.ToProblem();
        }

        var created = outcome.Created!;
        var view = new IntegrationQuoteRequest(created.Id, created.Number, created.Status, created.CreatedAt);
        return created.Replayed ? Results.Ok(view) : Results.Created($"/api/v1/integration/quote-requests/{view.Id}", view);
    }

    /// <summary>O Conecta tem origem própria; outro aplicativo, <c>Api</c>. O dono é o aplicativo (<c>source_app_id</c>), não a conexão (INT-04 CA 6).</summary>
    internal static QuoteRequestActor Actor(ConnectedAppContext app)
    {
        var grant = app.Current ?? throw new InvalidOperationException("Rota de aplicativo sem a concessão no request.");
        var origin = string.Equals(grant.ClientId, ConnectedAppEndpoints.ModuleCode, StringComparison.Ordinal) ? QuoteOrigin.Conecta : QuoteOrigin.Api;
        return new QuoteRequestActor(origin, grant.AppId, grant.AppName);
    }
}
