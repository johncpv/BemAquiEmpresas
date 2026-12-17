using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>
/// Rotas do WhatsApp do ERP pelo Conecta (ATD-06a): as do aplicativo em <c>/api/v1/integration</c> (ler, varrer e informar a situação com
/// <c>conecta.send_whatsapp</c>; SAIR só com o token da conexão) e a tela de pessoa no módulo <c>conecta</c> (<c>settings.view</c>; ligar com
/// <c>settings.edit</c> e 2FA de novo).
/// </summary>
public static class WhatsAppEndpoints
{
    public const string Scope = WhatsAppDispatcher.Scope;

    public static IEndpointRouteBuilder MapWhatsAppEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var messages = api.MapIntegrationGroup();
        messages.MapGet("/whatsapp-messages/{id:guid}", async (Guid id, WhatsAppIntegrationService service, CancellationToken ct) =>
            {
                var (outcome, message) = await service.ReadAsync(id, ct);
                return outcome switch
                {
                    WhatsAppIntegrationService.ReadOutcome.Ok => Results.Ok(message),
                    WhatsAppIntegrationService.ReadOutcome.Gone => Results.Problem(statusCode: StatusCodes.Status410Gone, title: WhatsAppIntegrationService.NotSendableMessage,
                        extensions: new Dictionary<string, object?> { ["code"] = WhatsAppIntegrationService.NotSendableCode }),
                    _ => IntegrationApi.NotFound(),
                };
            })
            .RequirePermission(Scope).WithName("IntegrationGetWhatsAppMessage").Produces<IntegrationWhatsAppMessage>();
        messages.MapGet("/whatsapp-messages", async (string? status, int? page, int? pageSize, WhatsAppIntegrationService service, CancellationToken ct) =>
            {
                if (status is not null && !string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase))
                {
                    const string message = "Só a varredura das pendentes: status=pending.";
                    return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["status"] = [message] }).ToProblem();
                }

                return Results.Ok(await service.PendingAsync(new PageRequest(page ?? 1, pageSize ?? PageRequest.MaxPageSize).Normalize(), ct));
            })
            .RequirePermission(Scope).WithName("IntegrationListWhatsAppMessages").Produces<PagedList<IntegrationWhatsAppMessageRef>>();
        messages.MapPost("/whatsapp-messages/{id:guid}/status", async (Guid id, IntegrationWhatsAppStatusInput input, WhatsAppIntegrationService service, CancellationToken ct) =>
            {
                var result = await service.UpdateStatusAsync(id, input, ct);
                return result.IsFailure && result.Error!.Type == ErrorType.NotFound ? IntegrationApi.NotFound() : result.ToHttpResult();
            })
            .RequirePermission(Scope).RequireIdempotencyKey().WithName("IntegrationUpdateWhatsAppMessageStatus").Produces<IntegrationWhatsAppStatusResult>();

        // CA 9: rota da própria conexão (só recebe dado, não expõe nada), para o SAIR valer mesmo sem o escopo do WhatsApp.
        var self = api.MapGroup("/integration").WithTags(IntegrationApi.Tag).RequireRateLimiting(ConnectedAppEndpoints.RateLimitPolicy);
        self.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        self.MapPost("/whatsapp-opt-outs", async (IntegrationWhatsAppOptOutInput input, WhatsAppIntegrationService service, CancellationToken ct) =>
                (await service.OptOutAsync(input, ct)).ToHttpResult())
            .RequireConnectedAppSelf(AppContracts.IntegrationV1).RequireFirstPartyApp().RequireIdempotencyKey().WithName("IntegrationReportWhatsAppOptOut").Produces<IntegrationWhatsAppOptOutResult>();

        // CA 11: o Conecta lê a mudança avisada por whatsapp_opt_out.changed e, ao reconectar, reconcilia os vigentes. Mesmo escopo e módulo do CA 9.
        self.MapGet("/whatsapp-opt-outs/{id:guid}", async (Guid id, WhatsAppOptOutService service, CancellationToken ct) =>
                await service.ReadAsync(id, ct) is { } change ? Results.Ok(change) : IntegrationApi.NotFound())
            .RequireConnectedAppSelf(AppContracts.IntegrationV1).RequireFirstPartyApp().WithName("IntegrationGetWhatsAppOptOut").Produces<IntegrationWhatsAppOptOutChange>();
        // Reconciliação por cursor (revisão E3), já com o telefone (C2): o Conecta não lê item por item. Quem não é o Conecta recebe 404 (E5).
        self.MapGet("/whatsapp-opt-outs", async (string? after, int? limit, WhatsAppOptOutService service, CancellationToken ct) =>
                (await service.ReconcileAsync(after, limit, ct)).ToHttpResult())
            .RequireConnectedAppSelf(AppContracts.IntegrationV1).RequireFirstPartyApp().WithName("IntegrationListWhatsAppOptOuts")
            .Produces<IntegrationWhatsAppOptOutPage>();

        // CA 11: "Pediu para sair" ou "Pediu para voltar" marcado no ERP (a WPP-01 leva a marcação para o contato e o portal).
        var optOuts = api.MapGroup("/whatsapp-opt-outs").RequireModule(Modules.ModuleCatalog.ConectaCode).WithTags("WhatsApp");
        // Revisão E2: o "Pediu para voltar" exige o 2FA recente (o mesmo 403 two_factor_required do RequireRecentTwoFactor; o front pede o código e repete).
        optOuts.MapPost(string.Empty, async (WhatsAppOptOutInput input, HttpContext http, TimeProvider clock, WhatsAppOptOutService service, CancellationToken ct) =>
                WhatsAppOptOutService.NormalizedAction(input?.Action) == WhatsAppOptOutService.Resume && !RecentTwoFactorEndpoints.IsSatisfied(http, clock.GetUtcNow())
                    ? RecentTwoFactorEndpoints.Refused(http.User)
                    : (await service.MarkAsync(input!, ct)).ToHttpResult())
            .RequirePermission("settings.edit").WithName("MarkWhatsAppOptOut").Produces<WhatsAppOptOutView>();

        var settings = api.MapGroup("/whatsapp-settings").RequireModule(Modules.ModuleCatalog.ConectaCode).WithTags("WhatsApp");
        settings.MapGet(string.Empty, async (WhatsAppSettingsService service, CancellationToken ct) => Results.Ok(await service.GetAsync(ct)))
            .RequirePermission("settings.view").WithName("GetWhatsAppSettings").Produces<WhatsAppSettingsView>();
        settings.MapPut(string.Empty, async (WhatsAppSettingsInput input, ICurrentUser user, WhatsAppSettingsService service, CancellationToken ct) =>
                (await service.SetAsync(input, user.UserId!.Value, ct)).ToHttpResult())
            .RequirePermission("settings.edit").RequireRecentTwoFactor().WithName("UpdateWhatsAppSettings").Produces<WhatsAppSettingsView>();
        return api;
    }
}

public static class WhatsAppServiceCollectionExtensions
{
    /// <summary>WhatsApp do ERP pelo Conecta (ATD-06a): transporte, liberação, rotas do Conecta, tela e varredor. Sem BSP (adendo à ADR 0041).</summary>
    public static IServiceCollection AddBemAquiWhatsApp(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<WhatsAppOptions>(configuration.GetSection(WhatsAppOptions.Section));
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<WhatsAppDispatcher>();
        services.AddScoped<IWhatsAppSender, ConectaWhatsAppSender>();
        services.AddScoped<WhatsAppIntegrationService>();
        services.TryAddSingleton<PhoneAuditHash>();
        services.AddScoped<WhatsAppOptOutService>();
        services.AddScoped<WhatsAppSettingsService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Integration.Overview.IIntegrationStatusSource, WhatsAppIntegrationStatusSource>()); // ITG-02
        services.AddAuditableEntity<WhatsAppSettings>("settings");
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Privacy.IPersonalDataProvider, WhatsAppPersonalDataProvider>());
        return services;
    }
}
