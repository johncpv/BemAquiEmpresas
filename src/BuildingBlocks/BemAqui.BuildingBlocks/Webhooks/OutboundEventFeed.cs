using System.Globalization;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Web;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.Webhooks;

/// <summary>
/// Página de avisos relidos (<c>GET /integration/events</c>, INT-10 CA 7 a 9). <paramref name="Items"/> são os envelopes como foram (ou seriam) entregues: o mesmo
/// corpo assinado do aviso, sem a assinatura. <paramref name="NextCursor"/> é o ponto depois do último aviso da página (ou o <c>since</c> pedido, se a página veio
/// vazia): o aplicativo guarda e volta a pedir com ele. <paramref name="HasMore"/> diz se já há mais avisos depois desta página.
/// </summary>
public sealed record IntegrationEventsPage(IReadOnlyList<JsonElement> Items, string? NextCursor, bool HasMore);

/// <summary>
/// Releitura de avisos pelo aplicativo (INT-10, ADR 0058 §14, plano D6/R13): "aviso perdido não pode deixar cliente bloqueado". Devolve, em ordem de gravação, os avisos
/// que tiveram entrega para alguma inscrição do <b>aplicativo do token</b> neste tenant (inclusive de conexão anterior dele, inclusive a entrega parada ou pulada), dos
/// últimos 90 dias e com o conteúdo ainda guardado. Só os tipos que o aplicativo pode receber agora, pelas mesmas regras da entrega (módulo liberado, tipo e escopo do
/// cadastro do aplicativo, escopo na concessão ∩ permissões atuais de quem autorizou). Aviso de outro aplicativo nunca aparece: o filtro é pelo <c>client_id</c> do
/// token, nunca por parâmetro.
/// </summary>
public sealed class OutboundEventFeed(
    BemAquiDbContext db,
    ConnectedAppContext connected,
    IAppDefinitions apps,
    IConnectedAppAccess access,
    TenantContextHolder tenant,
    IOptions<OutboundWebhookOptions> options,
    TimeProvider clock)
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    /// <summary>Índice parcial da releitura: <c>(created_at, id) WHERE data IS NOT NULL</c>, o mesmo filtro e a mesma ordem da consulta.</summary>
    public const string FeedIndex = "ix_outbound_webhook_events_feed";
    public const string InvalidCursorMessage = "Cursor inválido. Use o nextCursor de uma resposta anterior ou leia sem since.";

    public async Task<Result<IntegrationEventsPage>> ReadAsync(string? since, int? limit, CancellationToken cancellationToken = default)
    {
        var grant = connected.Current ?? throw new InvalidOperationException("Rota de aplicativo sem a conexão do pedido.");
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
        {
            return Error.Validation(Error.Codes.Validation, $"Informe limit entre 1 e {MaxLimit}.",
                new Dictionary<string, string[]> { ["limit"] = [$"Informe um número entre 1 e {MaxLimit}."] });
        }

        EventCursor? after = null;
        if (!string.IsNullOrEmpty(since))
        {
            if (EventCursor.TryParse(since, out var parsed))
            {
                after = parsed;
            }
            else
            {
                return Error.Validation(Error.Codes.Validation, InvalidCursorMessage, new Dictionary<string, string[]> { ["since"] = [InvalidCursorMessage] });
            }
        }

        var empty = new IntegrationEventsPage([], string.IsNullOrEmpty(since) ? null : since, false);
        var app = apps.Find(grant.ClientId);
        if (app is null)
        {
            return empty;
        }

        var types = await AllowedTypesAsync(app, grant, cancellationToken);
        var subscriptions = await db.OutboundSubscriptions.AsNoTracking().Where(s => s.ClientId == grant.ClientId)
            .Select(s => new { s.Id, s.ConnectionId }).ToListAsync(cancellationToken);
        if (types.Count == 0 || subscriptions.Count == 0)
        {
            return empty;
        }

        var ids = subscriptions.Select(s => s.Id).ToList();
        var now = clock.GetUtcNow();
        var oldest = now - OutboundWebhookPurgeJob.Retention;
        // Avisos gravados há menos que o atraso de leitura ficam para a próxima página: a transação que gravou antes pode ainda não ter terminado (o cursor não pula).
        var newest = now - options.Value.EventsReadLag;
        var query = db.OutboundEvents.AsNoTracking()
            .Where(e => e.Data != null && e.CreatedAt >= oldest && e.CreatedAt <= newest && types.Contains(e.Type)
                && db.OutboundDeliveries.Any(d => d.EventId == e.Id && ids.Contains(d.SubscriptionId)));
        if (after is { } cursor)
        {
            // Comparação de linha (created_at, id) > (cursor): casa com o índice ix_outbound_webhook_events_feed (revisão de segurança, M).
            query = query.Where(e => EF.Functions.GreaterThan(ValueTuple.Create(e.CreatedAt, e.Id), ValueTuple.Create(cursor.At, cursor.Id)));
        }

        var rows = await query.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).Take(take + 1)
            .Select(e => new { e.Id, e.Type, e.OccurredAt, e.CreatedAt, e.Data, e.Resource }).ToListAsync(cancellationToken);
        var page = rows.Take(take).ToList();
        if (page.Count == 0)
        {
            return empty;
        }

        // connection_id do corpo: a da entrega desta conexão, se houve; senão, a da conexão anterior do aplicativo que recebeu (o corpo é o que foi entregue).
        var eventIds = page.Select(e => e.Id).ToList();
        var deliveries = await db.OutboundDeliveries.AsNoTracking().Where(d => eventIds.Contains(d.EventId) && ids.Contains(d.SubscriptionId))
            .Select(d => new { d.EventId, d.SubscriptionId, d.CreatedAt }).ToListAsync(cancellationToken);
        var connectionOf = subscriptions.ToDictionary(s => s.Id, s => s.ConnectionId);
        var tenantKey = tenant.Tenant?.Key ?? throw new InvalidOperationException("Releitura de avisos fora do escopo de um tenant.");
        var sandbox = tenant.Resolved?.IsSandbox == true;
        var items = new List<JsonElement>(page.Count);
        foreach (var row in page)
        {
            var connection = deliveries.Where(d => d.EventId == row.Id).Select(d => connectionOf[d.SubscriptionId])
                .OrderByDescending(c => c == grant.ConnectionId).FirstOrDefault();
            var body = OutboundWebhookBody.Build(row.Id, row.Type, row.OccurredAt, tenantKey, connection, row.Data!, row.Resource, sandbox);
            using var document = JsonDocument.Parse(body);
            items.Add(document.RootElement.Clone());
        }

        var last = page[^1];
        return new IntegrationEventsPage(items, new EventCursor(last.CreatedAt, last.Id).Encode(), rows.Count > take);
    }

    /// <summary>
    /// Tipos que o aplicativo receberia agora (CA 8), pelas regras do envio: do catálogo e permitido ao aplicativo (sem o <c>ping</c>), no cadastro dele, com o escopo
    /// do cadastro e o da conexão valendo (concessão ∩ permissões de quem autorizou) e o módulo do tipo liberado na empresa.
    /// </summary>
    private async Task<List<string>> AllowedTypesAsync(AppDefinition app, ConnectedAppGrant grant, CancellationToken cancellationToken)
    {
        var resolved = tenant.Resolved;
        var scopes = new Dictionary<string, bool>(StringComparer.Ordinal);
        var types = new List<string>();
        foreach (var type in OutboundWebhookCatalog.All)
        {
            if (!PartnerAppRules.IsEventAllowed(app, type)
                || (type.Type != OutboundWebhookCatalog.AppDisconnected && app.DefaultEventTypes.Count > 0 && !app.DefaultEventTypes.Contains(type.Type, StringComparer.Ordinal))
                || (type.Module is { } module && resolved?.IsReleased(module) != true))
            {
                continue;
            }

            if (type.Scope is { } scope)
            {
                if ((app.RequiresTenantRelease && !app.AllowedScopes.Contains(scope, StringComparer.Ordinal)) || !grant.Scopes.Contains(scope))
                {
                    continue;
                }

                if (!scopes.TryGetValue(scope, out var allowed))
                {
                    allowed = await access.DenyReasonAsync(grant.ConnectionId, scope, cancellationToken) is null;
                    scopes[scope] = allowed;
                }

                if (!allowed)
                {
                    continue;
                }
            }

            types.Add(type.Type);
        }

        return types;
    }

    /// <summary>Posição opaca na fila de avisos: quando foi gravado e o id (desempate). Base64url de <c>v1:{ticks}:{id}</c>.</summary>
    public readonly record struct EventCursor(DateTimeOffset At, Guid Id)
    {
        private const string Version = "v1";

        public string Encode() => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(
            Version + ":" + At.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + Id.ToString("N")));

        public static bool TryParse(string? text, out EventCursor cursor)
        {
            cursor = default;
            if (string.IsNullOrEmpty(text) || text.Length > 100)
            {
                return false;
            }

            string decoded;
            try
            {
                decoded = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(text));
            }
            catch (FormatException)
            {
                return false;
            }

            var parts = decoded.Split(':');
            if (parts.Length != 3 || parts[0] != Version || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks || !Guid.TryParseExact(parts[2], "N", out var id))
            {
                return false;
            }

            cursor = new EventCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
            return true;
        }
    }
}

public static class OutboundEventFeedEndpoints
{
    /// <summary>
    /// <c>GET /api/v1/integration/events?since=&amp;limit=</c> (INT-10 CA 7 a 9, contrato <c>partner-finance-v1</c>): rota da própria conexão; o escopo vale por tipo de
    /// aviso, não pela rota (ADR 0058 §7: "o do tipo de cada aviso").
    /// </summary>
    public static IEndpointRouteBuilder MapOutboundEventFeedEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/integration").WithTags(IntegrationApi.Tag).RequireRateLimiting(ConnectedAppEndpoints.RateLimitPolicy);
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapGet("/events", async (string? since, int? limit, OutboundEventFeed feed, CancellationToken ct) => (await feed.ReadAsync(since, limit, ct)).ToHttpResult())
            .RequireConnectedAppSelf(AppContracts.PartnerFinanceV1).WithName("IntegrationListEvents").Produces<IntegrationEventsPage>();
        return api;
    }
}
