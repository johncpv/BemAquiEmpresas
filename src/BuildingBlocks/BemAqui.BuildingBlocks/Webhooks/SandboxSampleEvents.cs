using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Web;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Webhooks;

/// <summary>Pedido de aviso de exemplo (INT-12a CA 29).</summary>
public sealed record SandboxEventRequest(string? Type);

/// <summary>Aviso de exemplo enfileirado: o id do aviso (o mesmo do corpo) e o da entrega.</summary>
public sealed record SandboxEventResult(Guid EventId, Guid DeliveryId);

/// <summary>
/// "Mandar um aviso de exemplo" (INT-12a CA 29): só em empresa de teste. Enfileira um aviso do tipo pedido só para a inscrição da própria conexão, pelo caminho
/// de produção (assinatura, novas tentativas, guardas de envio). Os ids são fictícios e o envelope leva <c>"sample": true</c>. Tipo fora dos tipos do aplicativo
/// ou sem o escopo concedido: 403 <c>insufficient_scope</c>.
/// </summary>
public sealed class SandboxSampleEventService(
    BemAquiDbContext db,
    OutboundSubscriptionService subscriptions,
    OutboundDeliveryScheduler scheduler,
    ITenantContext tenant,
    ConnectedAppContext connected,
    IAppDefinitions apps,
    ICurrentUser user,
    TimeProvider clock)
{
    public const string AuditAction = "SandboxEventSent";

    public async Task<Result<SandboxEventResult>> SendAsync(string? type, CancellationToken cancellationToken = default)
    {
        SandboxGuard.Require(tenant); // primeira linha: nunca roda fora de uma empresa de teste, mesmo que a rota escape do middleware
        var grant = connected.Current ?? throw new InvalidOperationException("Rota de aplicativo sem a conexão do pedido.");
        var app = apps.Find(grant.ClientId);
        var definition = type is null ? null : OutboundWebhookCatalog.Find(type);
        if (app is null || definition is null || definition.Type == OutboundWebhookCatalog.Ping || !PartnerAppRules.IsEventAllowed(app, definition)
            || !OutboundWebhookCatalog.Allowed(definition, grant.Scopes))
        {
            return Error.Forbidden(ConnectedAppEndpoints.InsufficientScopeCode, "Tipo de aviso fora dos tipos do aplicativo ou sem o escopo concedido.");
        }

        var subscription = await db.OutboundSubscriptions.AsNoTracking()
            .Where(s => s.ConnectionId == grant.ConnectionId && s.ClientId == grant.ClientId && s.Status != OutboundSubscriptionStatus.Ended)
            .Select(s => new { s.Id, s.Status }).FirstOrDefaultAsync(cancellationToken);
        if (subscription is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "A conexão não tem inscrição de avisos.");
        }

        var now = clock.GetUtcNow();
        var data = SampleData(definition, grant.ConnectionId, now);
        var eventId = subscriptions.AddEvent(definition.Type, Guid.CreateVersion7(), now, data, sample: true);
        var held = subscription.Status == OutboundSubscriptionStatus.Held;
        var delivery = subscriptions.AddDelivery(eventId, subscription.Id, held ? OutboundDeliveryStatus.Held : OutboundDeliveryStatus.Pending, now);
        if (!held)
        {
            await scheduler.EnqueueAfterCommitAsync([delivery.Id], cancellationToken);
        }

        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "OutboundEvent", EntityId = eventId.ToString(), Action = AuditAction, UserId = user.UserId, At = now, Ip = user.IpAddress,
            Origin = "Integração " + grant.AppName, Changes = JsonSerializer.Serialize(new { type = definition.Type, sample = true }),
        });
        await db.SaveChangesAsync(cancellationToken);
        return new SandboxEventResult(eventId, delivery.Id);
    }

    /// <summary>Dados fictícios por campo do catálogo: ids novos, valor e datas de exemplo; nada de dado pessoal (os campos do catálogo já não têm).</summary>
    public static IReadOnlyDictionary<string, object?> SampleData(OutboundEventType definition, Guid connectionId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var today = DateOnly.FromDateTime(now.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in definition.Fields)
        {
            data[field] = field switch
            {
                "connection_id" => connectionId,
                _ when field == "id" || field.EndsWith("_id", StringComparison.Ordinal) => Guid.CreateVersion7(),
                "number" => "EXEMPLO-0001",
                "status" => "sample",
                "total" or "amount" or "paid_amount" or "result" => 100.00m,
                "competence" => DateOnly.FromDateTime(now.UtcDateTime).AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture),
                "due_date" or "credit_date" or "issued_on" or "cancelled_on" or "paid_on" => today,
                "expired" or "automatic" => false,
                "type" => "nfe",
                "not_after" => OutboundWebhookBody.Utc(now.AddDays(1)),
                "action" => "stop",
                _ => "exemplo",
            };
        }

        return data;
    }
}

public static class SandboxSampleEventEndpoints
{
    /// <summary><c>POST /api/v1/integration/sandbox/events</c> (INT-12a CA 29): o middleware de tenant responde 404 fora de empresa de teste.</summary>
    public static IEndpointRouteBuilder MapSandboxSampleEventEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/integration/sandbox").WithTags("Sandbox").RequireRateLimiting(ConnectedAppEndpoints.RateLimitPolicy);
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapPost("/events", async (SandboxEventRequest request, SandboxSampleEventService service, CancellationToken ct) =>
                (await service.SendAsync(request?.Type, ct)).ToHttpResult(r => Results.Accepted(value: r)))
            .RequireConnectedAppSelf(AppContracts.PartnerFinanceV1).RequireIdempotencyKey().WithName("IntegrationSendSandboxEvent")
            .Produces<SandboxEventResult>(StatusCodes.Status202Accepted);
        return api;
    }
}
