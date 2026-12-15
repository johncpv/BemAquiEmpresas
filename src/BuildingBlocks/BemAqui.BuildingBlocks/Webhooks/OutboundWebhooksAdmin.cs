using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Web;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Webhooks;

public sealed record OutboundEventOption(string Type, string Label, bool Subscribed);

/// <summary>Resumo de saúde da página do Conecta (CA 19) e o cabeçalho do "Avançado".</summary>
public sealed record OutboundWebhookSummary(
    bool Connected,
    Guid? SubscriptionId,
    string? Url,
    string? Status,
    bool Healthy,
    DateTimeOffset? FailingSince,
    int DeadLettered,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? SecretRotatedAt,
    DateTimeOffset? PreviousValidUntil,
    IReadOnlyList<OutboundEventOption> Events,
    bool CanEdit);

public sealed record OutboundDeliveryRow(
    Guid Id,
    Guid EventId,
    string Type,
    string TypeLabel,
    DateTimeOffset CreatedAt,
    string Status,
    int Attempts,
    int? LastStatusCode,
    string? LastError,
    DateTimeOffset? NextAttemptAt,
    bool CanResend,
    bool ContentPurged);

public sealed record OutboundDeliveryList(PagedList<OutboundDeliveryRow> Page, IReadOnlyList<OutboundEventOption> Types, int DeadLettered);

public sealed record OutboundAttemptView(int Number, DateTimeOffset At, int? StatusCode, int DurationMs, string? Error);

/// <summary>Painel do aviso (CA 15): o corpo e cada tentativa (sem o corpo da resposta).</summary>
public sealed record OutboundDeliveryDetail(OutboundDeliveryRow Delivery, string? Body, string Resource, IReadOnlyList<OutboundAttemptView> Attempts);

public sealed record OutboundDeliveryFilter(string? Type, string? Status, DateOnly? From, DateOnly? To);

public sealed record RotateOutboundSecretRequest(bool Immediate);

/// <summary>Leitura da inscrição pelo próprio aplicativo (CA 4): URL, tipos e situação. Nunca o segredo.</summary>
public sealed record IntegrationWebhookSubscriptionView(
    [property: JsonPropertyName("subscription_id")] Guid SubscriptionId,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("events")] IReadOnlyList<string> Events,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("contract")] int Contract);

/// <summary>
/// De qual aplicativo são os avisos (INT-06b CA 17): o <c>clientId</c> que filtra, a ação que habilita o "Reenviar" e o nome para as mensagens. O padrão é o
/// do Conecta (<c>conecta.edit</c>); o do aplicativo parceiro nasce da definição que a guarda devolveu, nunca do texto da URL.
/// </summary>
public sealed record OutboundAdminApp(string ClientId, string EditPermission, string AppName)
{
    public static OutboundAdminApp Of(string clientId) => new(clientId, OutboundWebhooksAdmin.EditPermission, "Conecta");

    /// <summary>O aplicativo parceiro da definição: "Reenviar" exige <c>partner_apps.edit</c>.</summary>
    public static OutboundAdminApp Partner(string clientId, string name) => new(clientId, "partner_apps.edit", name);
}

/// <summary>
/// Configurações → Integrações → Eventos → "Enviados" e o resumo do Conecta (CA 11, 15, 18 e 19): <c>conecta.view</c> vê; "Reenviar" exige
/// <c>conecta.edit</c> e só vale para entrega <c>Delivered</c> ou <c>DeadLettered</c> com o conteúdo ainda guardado. Id de outro tenant não está
/// neste banco: 404.
/// </summary>
public sealed class OutboundWebhooksAdmin(
    BemAquiDbContext db,
    ITenantContext tenant,
    ICurrentUser currentUser,
    IPermissionService permissions,
    OutboundDeliveryScheduler scheduler,
    TimeProvider clock)
{
    public const string EditPermission = "conecta.edit";


    private async Task<bool> CanEditAsync(string permission, CancellationToken cancellationToken) =>
        currentUser.UserId is { } id && (await permissions.GetAsync(id, cancellationToken)).Has(permission);

    private Task<OutboundSubscription?> CurrentAsync(string clientId, CancellationToken cancellationToken) =>
        db.OutboundSubscriptions.AsNoTracking().Where(s => s.ClientId == clientId).OrderBy(s => s.Status == OutboundSubscriptionStatus.Ended).ThenByDescending(s => s.CreatedAt).FirstOrDefaultAsync(cancellationToken);

    /// <summary>Resumo da inscrição mais recente do aplicativo <paramref name="clientId"/> (a página do Conecta passa o do Conecta).</summary>
    public Task<OutboundWebhookSummary> SummaryAsync(string clientId, CancellationToken cancellationToken = default) =>
        SummaryAsync(OutboundAdminApp.Of(clientId), cancellationToken);

    public async Task<OutboundWebhookSummary> SummaryAsync(OutboundAdminApp app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var clientId = app.ClientId;
        var canEdit = await CanEditAsync(app.EditPermission, cancellationToken);
        var subscription = await CurrentAsync(clientId, cancellationToken);
        if (subscription is null || subscription.Status == OutboundSubscriptionStatus.Ended)
        {
            return new OutboundWebhookSummary(false, null, null, subscription?.Status.ToString(), true, null, 0, subscription?.LastSuccessAt, null, null, Options(null), canEdit);
        }

        var failing = await db.OutboundDeliveries.AsNoTracking()
            .Where(d => d.SubscriptionId == subscription.Id && (d.Status == OutboundDeliveryStatus.Retrying || d.Status == OutboundDeliveryStatus.DeadLettered))
            .GroupBy(_ => 1)
            .Select(g => new { Since = g.Min(d => d.CreatedAt), Dead = g.Count(d => d.Status == OutboundDeliveryStatus.DeadLettered) })
            .FirstOrDefaultAsync(cancellationToken);
        return new OutboundWebhookSummary(true, subscription.Id, subscription.Url, subscription.Status.ToString(), failing is null, failing?.Since, failing?.Dead ?? 0,
            subscription.LastSuccessAt, subscription.SecretRotatedAt, subscription.PreviousIfValid(clock.GetUtcNow()) is null ? null : subscription.PreviousValidUntil,
            Options(subscription), canEdit);
    }

    private static List<OutboundEventOption> Options(OutboundSubscription? subscription) =>
        OutboundWebhookCatalog.All.Where(t => t.Type != OutboundWebhookCatalog.Ping)
            .Select(t => new OutboundEventOption(t.Type, t.Label, subscription?.Subscribes(t.Type) == true)).ToList();

    /// <summary>Entregas das inscrições do aplicativo <paramref name="clientId"/>; o contador de parados também é só dele.</summary>
    public Task<OutboundDeliveryList> ListAsync(string clientId, OutboundDeliveryFilter filter, PageRequest page, CancellationToken cancellationToken = default) =>
        ListAsync(OutboundAdminApp.Of(clientId), filter, page, cancellationToken);

    public async Task<OutboundDeliveryList> ListAsync(OutboundAdminApp app, OutboundDeliveryFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(filter);
        var clientId = app.ClientId;
        var canEdit = await CanEditAsync(app.EditPermission, cancellationToken);
        var query = from d in db.OutboundDeliveries.AsNoTracking()
                    join e in db.OutboundEvents.AsNoTracking() on d.EventId equals e.Id
                    join s in db.OutboundSubscriptions.AsNoTracking() on d.SubscriptionId equals s.Id
                    where s.ClientId == clientId
                    select new { d, e.Type, Purged = e.Data == null };
        var deadLettered = await query.CountAsync(x => x.d.Status == OutboundDeliveryStatus.DeadLettered, cancellationToken);
        if (!string.IsNullOrEmpty(filter.Type))
        {
            query = query.Where(x => x.Type == filter.Type);
        }

        if (Enum.TryParse<OutboundDeliveryStatus>(filter.Status, ignoreCase: false, out var status))
        {
            query = query.Where(x => x.d.Status == status);
        }

        if (filter.From is { } from)
        {
            var start = Time.BusinessTime.StartOfDayUtc(from);
            query = query.Where(x => x.d.CreatedAt >= start);
        }

        if (filter.To is { } to)
        {
            var end = Time.BusinessTime.StartOfDayUtc(to.AddDays(1));
            query = query.Where(x => x.d.CreatedAt < end);
        }

        var raw = await query.OrderByDescending(x => x.d.CreatedAt).ThenByDescending(x => x.d.Id).ToPagedListAsync(page, cancellationToken);
        var rows = raw.Items.Select(x => Row(x.d, x.Type, x.Purged, canEdit)).ToList();
        var types = OutboundWebhookCatalog.All.Select(t => new OutboundEventOption(t.Type, t.Label, false)).ToList();
        return new OutboundDeliveryList(new PagedList<OutboundDeliveryRow>(rows, raw.Page, raw.PageSize, raw.Total), types, deadLettered);
    }

    private static OutboundDeliveryRow Row(OutboundDelivery d, string type, bool purged, bool canEdit) =>
        new(d.Id, d.EventId, type, OutboundWebhookCatalog.Find(type)?.Label ?? type, d.CreatedAt, d.Status.ToString(), d.Attempts, d.LastStatusCode, d.LastError,
            d.Status is OutboundDeliveryStatus.Pending or OutboundDeliveryStatus.Retrying ? d.NextAttemptAt : null,
            canEdit && !purged && d.Status is OutboundDeliveryStatus.Delivered or OutboundDeliveryStatus.DeadLettered, purged);

    /// <summary>
    /// Entrega por id. Com <paramref name="clientId"/> (a página de um aplicativo), só a entrega de inscrição daquele aplicativo; a de outro responde 404
    /// (INT-06a-2 CA 27).
    /// </summary>
    public Task<Result<OutboundDeliveryDetail>> DetailAsync(Guid id, CancellationToken cancellationToken = default) => DetailAsync(id, (string?)null, cancellationToken);

    public Task<Result<OutboundDeliveryDetail>> DetailAsync(Guid id, string? clientId, CancellationToken cancellationToken = default) =>
        DetailAsync(id, clientId is null ? null : OutboundAdminApp.Of(clientId), cancellationToken);

    public async Task<Result<OutboundDeliveryDetail>> DetailAsync(Guid id, OutboundAdminApp? app, CancellationToken cancellationToken = default)
    {
        var clientId = app?.ClientId;
        var editPermission = app?.EditPermission ?? EditPermission;
        var delivery = await db.OutboundDeliveries.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == id && (clientId == null || db.OutboundSubscriptions.Any(s => s.Id == d.SubscriptionId && s.ClientId == clientId)), cancellationToken);
        if (delivery is null)
        {
            return NotFound();
        }

        var evt = await db.OutboundEvents.AsNoTracking().FirstAsync(e => e.Id == delivery.EventId, cancellationToken);
        var connectionId = await db.OutboundSubscriptions.AsNoTracking().Where(s => s.Id == delivery.SubscriptionId).Select(s => s.ConnectionId).FirstAsync(cancellationToken);
        var attempts = await db.OutboundAttempts.AsNoTracking().Where(a => a.DeliveryId == id).OrderBy(a => a.At).ThenBy(a => a.Number)
            .Select(a => new OutboundAttemptView(a.Number, a.At, a.StatusCode, a.DurationMs, a.Error)).ToListAsync(cancellationToken);
        var body = evt.Data is null
            ? null
            : System.Text.Encoding.UTF8.GetString(OutboundWebhookBody.Build(evt.Id, evt.Type, evt.OccurredAt, tenant.Tenant?.Key ?? string.Empty, connectionId, evt.Data, evt.Resource,
                Sandbox.SandboxEffects.Of(tenant)?.IsSandbox == true));
        return new OutboundDeliveryDetail(Row(delivery, evt.Type, evt.Data is null, await CanEditAsync(editPermission, cancellationToken)), body, evt.Resource, attempts);
    }

    /// <summary>"Reenviar" (CA 11): nova série com o mesmo id e corpo, auditada.</summary>
    public Task<Result> ResendAsync(Guid id, CancellationToken cancellationToken = default) => ResendAsync(id, (string?)null, cancellationToken);

    /// <summary>Como acima, só na entrega de inscrição do aplicativo <paramref name="clientId"/> (INT-06a-2 CA 27).</summary>
    public Task<Result> ResendAsync(Guid id, string? clientId, CancellationToken cancellationToken = default) =>
        ResendAsync(id, clientId is null ? null : OutboundAdminApp.Of(clientId), cancellationToken);

    public async Task<Result> ResendAsync(Guid id, OutboundAdminApp? app, CancellationToken cancellationToken = default)
    {
        var clientId = app?.ClientId;
        var appName = app?.AppName ?? "Conecta";
        var delivery = await db.OutboundDeliveries
            .FirstOrDefaultAsync(d => d.Id == id && (clientId == null || db.OutboundSubscriptions.Any(s => s.Id == d.SubscriptionId && s.ClientId == clientId)), cancellationToken);
        if (delivery is null)
        {
            return NotFound();
        }

        if (delivery.Status is not (OutboundDeliveryStatus.Delivered or OutboundDeliveryStatus.DeadLettered))
        {
            return Error.Conflict("outbound_delivery_not_final", "Só o aviso entregue ou parado pode ser reenviado.");
        }

        if (await db.OutboundEvents.AsNoTracking().AnyAsync(e => e.Id == delivery.EventId && e.Data == null, cancellationToken))
        {
            return Error.Conflict("outbound_delivery_purged", "O conteúdo foi apagado depois de 90 dias");
        }

        if (await db.OutboundSubscriptions.AsNoTracking().AnyAsync(s => s.Id == delivery.SubscriptionId && s.Status != OutboundSubscriptionStatus.Active, cancellationToken))
        {
            return Error.Conflict("outbound_subscription_inactive", "A conexão com o " + appName + " não está ativa.");
        }

        var now = clock.GetUtcNow();
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "OutboundDelivery", EntityId = delivery.Id.ToString(), Action = AuditActions.Updated, UserId = currentUser.UserId, At = now,
            Changes = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["status"] = new { old = delivery.Status.ToString(), @new = nameof(OutboundDeliveryStatus.Pending) },
                ["attempts"] = new { old = delivery.Attempts, @new = 0 },
            }),
        });
        delivery.Status = OutboundDeliveryStatus.Pending;
        delivery.Attempts = 0;
        delivery.LastError = null;
        delivery.LastStatusCode = null;
        delivery.DeliveredAt = null;
        delivery.NextAttemptAt = now;
        delivery.LastQueuedAt = now;
        await scheduler.EnqueueAfterCommitAsync([delivery.Id], cancellationToken);
        await db.SaveChangesAsync(cancellationToken); // xmin: dois "Reenviar" ao mesmo tempo, o segundo dá 409
        return Result.Success();
    }

    /// <summary>A inscrição da própria conexão do aplicativo (CA 4).</summary>
    public async Task<IntegrationWebhookSubscriptionView?> ForConnectionAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        var s = await db.OutboundSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.ConnectionId == connectionId, cancellationToken);
        return s is null ? null : new IntegrationWebhookSubscriptionView(s.Id, s.Url, s.Events, s.Status.ToString(), OutboundWebhookCatalog.Contract);
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Aviso não encontrado.");
}

/// <summary>Rotas dos avisos de saída (INT-02): as de pessoa no módulo <c>conecta</c> e a da própria conexão em <c>/api/v1/integration</c>.</summary>
public static class OutboundWebhookEndpoints
{
    /// <summary>No resumo do aplicativo parceiro o endereço dos avisos sai reduzido ao host (INT-06b CA 17): o caminho pode ter identificador do integrador.</summary>
    internal static OutboundWebhookSummary HostOnly(OutboundWebhookSummary summary) =>
        summary.Url is { } url ? summary with { Url = Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed.Host : null } : summary;

    public static IEndpointRouteBuilder MapOutboundWebhookEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var group = api.MapGroup("/outbound-webhooks").RequireModule(Modules.ModuleCatalog.ConectaCode).WithTags("Avisos de saída");
        group.MapGet("/summary", async (OutboundWebhooksAdmin admin, IAppDefinitions apps, CancellationToken ct) => Results.Ok(await admin.SummaryAsync(apps.Conecta.ClientId, ct)))
            .RequirePermission("conecta.view").WithName("GetOutboundWebhookSummary").Produces<OutboundWebhookSummary>();
        group.MapGet("/deliveries", async (string? type, string? status, DateOnly? from, DateOnly? to, int? page, int? pageSize, OutboundWebhooksAdmin admin, IAppDefinitions apps, CancellationToken ct) =>
                Results.Ok(await admin.ListAsync(apps.Conecta.ClientId, new OutboundDeliveryFilter(type, status, from, to), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)))
            .RequirePermission("conecta.view").WithName("ListOutboundDeliveries").Produces<OutboundDeliveryList>();
        group.MapGet("/deliveries/{id:guid}", async (Guid id, OutboundWebhooksAdmin admin, IAppDefinitions apps, CancellationToken ct) =>
                (await admin.DetailAsync(id, apps.Conecta.ClientId, ct)).ToHttpResult())
            .RequirePermission("conecta.view").WithName("GetOutboundDelivery").Produces<OutboundDeliveryDetail>();
        group.MapPost("/deliveries/{id:guid}/resend", async (Guid id, OutboundWebhooksAdmin admin, IAppDefinitions apps, CancellationToken ct) =>
                (await admin.ResendAsync(id, apps.Conecta.ClientId, ct)).ToHttpResult())
            .RequirePermission("conecta.edit").WithName("ResendOutboundDelivery");
        group.MapPut("/subscriptions/{id:guid}", async (Guid id, OutboundSubscriptionInput input, OutboundSubscriptionService service, IAppDefinitions apps, CancellationToken ct) =>
                (await service.UpdateAsync(id, input, apps.Conecta.ClientId, ct)).ToHttpResult())
            .RequirePermission("conecta.edit").WithName("UpdateOutboundSubscription");
        group.MapPost("/subscriptions/{id:guid}/test", async (Guid id, OutboundSubscriptionService service, IAppDefinitions apps, CancellationToken ct) =>
                (await service.TestAsync(id, apps.Conecta.ClientId, ct)).ToHttpResult(deliveryId => Results.Ok(new OutboundTestResult(deliveryId))))
            .RequirePermission("conecta.edit").WithName("TestOutboundSubscription").Produces<OutboundTestResult>();
        group.MapPost("/subscriptions/{id:guid}/secret/rotate", async (Guid id, RotateOutboundSecretRequest request, OutboundSubscriptionService service, IAppDefinitions apps, CancellationToken ct) =>
                (await service.RotateAsync(id, request?.Immediate == true, apps.Conecta.ClientId, ct)).ToHttpResult())
            .RequirePermission("conecta.edit").WithName("RotateOutboundSecret").Produces<OutboundSecretRotation>();

        // INT-06b CA 17: avisos enviados de um aplicativo parceiro. Toda rota passa pela guarda do clientId (404 sempre igual) e chama o admin com o clientId da
        // definição, nunca com o da URL. "Enviar teste" e "Trocar segredo" entraram com a INT-15 (D7 da INT-06b).
        var partners = api.MapGroup("/connected-apps/partners/{clientId}/webhooks").RequireModule(Modules.ModuleCatalog.PartnerAppsCode).WithTags("Avisos de saída");
        partners.MapGet("/summary", async (string clientId, IPartnerAppAccess access, OutboundWebhooksAdmin admin, CancellationToken ct) =>
                await access.FindVisibleAsync(clientId, ct) is not { } app
                    ? PartnerAppErrors.NotFound.ToProblem()
                    : Results.Ok(HostOnly(await admin.SummaryAsync(OutboundAdminApp.Partner(app.ClientId, app.Name), ct))))
            .RequirePermission("partner_apps.view").WithName("GetPartnerOutboundWebhookSummary").Produces<OutboundWebhookSummary>();
        partners.MapGet("/deliveries", async (string clientId, string? type, string? status, DateOnly? from, DateOnly? to, int? page, int? pageSize, IPartnerAppAccess access,
                OutboundWebhooksAdmin admin, CancellationToken ct) =>
                await access.FindVisibleAsync(clientId, ct) is not { } app
                    ? PartnerAppErrors.NotFound.ToProblem()
                    : Results.Ok(await admin.ListAsync(OutboundAdminApp.Partner(app.ClientId, app.Name), new OutboundDeliveryFilter(type, status, from, to), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)))
            .RequirePermission("partner_apps.view").WithName("ListPartnerOutboundDeliveries").Produces<OutboundDeliveryList>();
        partners.MapGet("/deliveries/{id:guid}", async (string clientId, Guid id, IPartnerAppAccess access, OutboundWebhooksAdmin admin, CancellationToken ct) =>
                await access.FindVisibleAsync(clientId, ct) is not { } app
                    ? PartnerAppErrors.NotFound.ToProblem()
                    : (await admin.DetailAsync(id, OutboundAdminApp.Partner(app.ClientId, app.Name), ct)).ToHttpResult())
            .RequirePermission("partner_apps.view").WithName("GetPartnerOutboundDelivery").Produces<OutboundDeliveryDetail>();
        partners.MapPost("/deliveries/{id:guid}/resend", async (string clientId, Guid id, IPartnerAppAccess access, OutboundWebhooksAdmin admin, CancellationToken ct) =>
                await access.FindVisibleAsync(clientId, ct) is not { } app
                    ? PartnerAppErrors.NotFound.ToProblem()
                    : (await admin.ResendAsync(id, OutboundAdminApp.Partner(app.ClientId, app.Name), ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").WithName("ResendPartnerOutboundDelivery");
        // INT-15 (D7 da INT-06b): "Enviar teste" (um ping pela mesma fila) com partner_apps.edit.
        partners.MapPost("/subscriptions/{id:guid}/test", async (string clientId, Guid id, IPartnerAppAccess access, OutboundSubscriptionService service, CancellationToken ct) =>
                await access.FindVisibleAsync(clientId, ct) is not { } app
                    ? PartnerAppErrors.NotFound.ToProblem()
                    : (await service.TestAsync(id, app.ClientId, ct)).ToHttpResult(deliveryId => Results.Ok(new OutboundTestResult(deliveryId))))
            .RequirePermission("partner_apps.edit").RequireRateLimiting(ConnectedAppEndpoints.PartnerWebhookTestRateLimitPolicy)
            .WithName("TestPartnerOutboundSubscription").Produces<OutboundTestResult>();
        // INT-15: "Trocar segredo" exige o Proprietário (settings.edit) e partner_apps.edit, com o 2FA de novo, como a credencial da INT-11. O segredo novo nunca
        // aparece na tela nem volta na resposta: o aplicativo recebe pelo /oauth/token (INT-04 CA 5); o anterior vale 24 h ou sai na hora. Auditado pela inscrição
        // (IAuditable, segredo cifrado e marcado [ProtectedSecret]).
        partners.MapPost("/subscriptions/{id:guid}/secret/rotate", async (string clientId, Guid id, RotateOutboundSecretRequest request, IPartnerAppAccess access,
                OutboundSubscriptionService service, CancellationToken ct) =>
                await access.FindVisibleAsync(clientId, ct) is not { } app
                    ? PartnerAppErrors.NotFound.ToProblem()
                    : (await service.RotateAsync(id, request?.Immediate == true, app.ClientId, ct)).ToHttpResult())
            .RequirePermission("settings.edit").RequirePermission("partner_apps.edit").RequireRecentTwoFactor()
            .RequireRateLimiting(ConnectedAppEndpoints.PartnerPagesRateLimitPolicy).WithName("RotatePartnerOutboundSecret").Produces<OutboundSecretRotation>();

        var integration = api.MapGroup("/integration/webhooks").WithTags("Integração (aplicativos)").RequireRateLimiting(ConnectedAppEndpoints.RateLimitPolicy);
        integration.MapGet("/subscription", async (HttpContext http, OutboundWebhooksAdmin admin, CancellationToken ct) =>
                AppClaims.ConnectionOf(http.User) is { } connection && await admin.ForConnectionAsync(connection, ct) is { } view
                    ? Results.Ok(view)
                    : Results.Problem(detail: "A conexão não tem inscrição de avisos.", statusCode: StatusCodes.Status404NotFound, title: "Não encontrado",
                        extensions: new Dictionary<string, object?> { ["code"] = Error.Codes.NotFound }))
            .RequireConnectedAppSelf(AppContracts.IntegrationV1).WithName("GetIntegrationWebhookSubscription").Produces<IntegrationWebhookSubscriptionView>();
        return api;
    }
}

public sealed record OutboundTestResult(Guid DeliveryId);
