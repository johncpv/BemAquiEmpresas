using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace BemAqui.Configurator.Endpoints;

/// <summary>
/// Memorial de cálculo (CFG-03a), em <c>/api/v1/configurator/configurations</c>. Listar e ler com <c>configurator.view</c> (todos, com o "Por quê?") ou
/// <c>configurator.configure</c> (só os próprios, sem a explicação); calcular, salvar, pedir validação e cancelar com <c>configure</c>; recalcular com
/// <c>configure</c> ou <c>approve</c>; ajustar linha, definir produto, revisar e validar com <c>approve</c>, e validar também com 2FA recente (E-1, adendo da
/// ADR 0008 pela ADR 0059). Calcular, salvar, recalcular e revisar rodam o motor: cota de 30 por minuto por usuário além dos semáforos do cálculo.
/// </summary>
internal static class ConfigurationEndpoints
{
    private const string Base = "/api/v1/configurator/configurations/";

    /// <summary>Corpo de calcular e salvar: só o configurador e as respostas (até 16 KB; 413 acima).</summary>
    private const int MaxBodyBytes = 16 * 1024;

    public static RouteGroupBuilder MapConfigurations(this RouteGroupBuilder routes)
    {
        routes.MapGet(string.Empty, async (string? tab, bool? requested, string? q, int? page, int? pageSize, ConfigurationService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(new ConfigurationFilter(tab, requested == true, q), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)))
            .RequireAnyPermission("configurator.view", "configurator.configure").WithName("ListConfigurations").Produces<PagedList<ConfigurationRow>>();

        // "Novo memorial": os configuradores liberados e as perguntas da revisão vigente (sem regras), para quem só configura.
        routes.MapGet("/configurators", async (string? q, ConfigurationService service, CancellationToken ct) => Results.Ok(await service.FormsAsync(q, ct)))
            .RequireAnyPermission("configurator.view", "configurator.configure").WithName("ListConfigurationForms").Produces<IReadOnlyList<ConfiguratorForm>>();
        routes.MapGet("/configurators/{configuratorId:guid}", async (Guid configuratorId, ConfigurationService service, CancellationToken ct) =>
                (await service.FormAsync(configuratorId, ct)).ToHttpResult())
            .RequireAnyPermission("configurator.view", "configurator.configure").WithName("GetConfigurationForm").Produces<ConfiguratorFormQuestions>();

        // CA 1 a 5: calcula sem gravar (nenhum memorial, número, evento ou auditoria).
        routes.MapPost("/calculate", async (HttpRequest request, HttpContext http, ConfigurationService service, IOptions<JsonOptions> json, CancellationToken ct) =>
            {
                var read = await ConfiguratorEndpoints.ReadLimitedJsonAsync<CalculateConfigurationInput>(request, json.Value.SerializerOptions, ct, MaxBodyBytes);
                return read.Error ?? Respond(http, await service.CalculateAsync(read.Body!, ct));
            })
            .Accepts<CalculateConfigurationInput>("application/json")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .RequirePermission("configurator.configure").RequireRateLimiting(ConfiguratorCalculatePolicy.Name)
            .WithName("CalculateConfiguration").Produces<ConfigurationView>().ProducesProblem(StatusCodes.Status429TooManyRequests);

        // CA 6 e 7: "Salvar memorial" recalcula no servidor e numera; a chave de idempotência evita dois memoriais no clique duplo.
        routes.MapPost(string.Empty, async (CalculateConfigurationInput input, HttpContext http, ConfigurationService service, CancellationToken ct) =>
            {
                var saved = await service.SaveAsync(input, ct);
                return saved.IsSuccess ? Results.Created(Base + saved.Value.Id, saved.Value) : Respond(http, saved);
            })
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .RequirePermission("configurator.configure").RequireRateLimiting(ConfiguratorCalculatePolicy.Name).RequireIdempotencyKey()
            .WithName("SaveConfiguration").Produces<ConfigurationView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status429TooManyRequests);

        routes.MapGet("/{id:guid}", async (Guid id, ConfigurationService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequireAnyPermission("configurator.view", "configurator.configure").WithName("GetConfiguration").Produces<ConfigurationView>();

        // CFG-04b CA 2 e 4: o memorial lado a lado com outra revisão da mesma raiz (a vendida, a anterior); sem custo; mesma visibilidade da leitura do memorial.
        routes.MapGet("/{id:guid}/compare", async (Guid id, int? revision, ConfigurationService service, CancellationToken ct) => (await service.CompareAsync(id, revision, ct)).ToHttpResult())
            .RequireAnyPermission("configurator.view", "configurator.configure").WithName("CompareConfiguration").Produces<ConfigurationComparison>();

        routes.MapGet("/{id:guid}/history",async (Guid id, int? page, int? pageSize, ConfigurationService service, AuditHistory history, CancellationToken ct) =>
            {
                var found = await service.GetAsync(id, ct);
                return found.IsFailure
                    ? found.ToHttpResult()
                    : (await history.GetAsync(nameof(Configuration), id.ToString(), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)).ToHttpResult();
            })
            .RequirePermission("configurator.view").WithName("GetConfigurationHistory").Produces<PagedList<AuditEntryDto>>();

        routes.MapPost("/{id:guid}/recalculate", async (Guid id, RecalculateConfigurationInput input, HttpContext http, ConfigurationService service, CancellationToken ct) =>
                Respond(http, await service.RecalculateAsync(id, input, ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .RequireAnyPermission("configurator.configure", "configurator.approve").RequireRateLimiting(ConfiguratorCalculatePolicy.Name)
            .WithName("RecalculateConfiguration").Produces<ConfigurationView>().ProducesProblem(StatusCodes.Status429TooManyRequests);

        routes.MapPost("/{id:guid}/lines", async (Guid id, AdjustLineInput input, ConfigurationService service, CancellationToken ct) =>
                (await service.AdjustLineAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("configurator.approve").WithName("AdjustConfigurationLine").Produces<ConfigurationView>();

        routes.MapPost("/{id:guid}/product", async (Guid id, DefineProductInput input, ConfigurationService service, CancellationToken ct) =>
                (await service.DefineProductAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("configurator.approve").WithName("DefineConfigurationProduct").Produces<ConfigurationView>();

        routes.MapPost("/{id:guid}/request-validation", async (Guid id, ConfigurationService service, CancellationToken ct) =>
                (await service.RequestValidationAsync(id, ct)).ToHttpResult())
            .RequirePermission("configurator.configure").WithName("RequestConfigurationValidation").Produces<ConfigurationView>();

        routes.MapGet("/{id:guid}/validation-preview", async (Guid id, ConfigurationService service, CancellationToken ct) =>
                (await service.ValidationPreviewAsync(id, ct)).ToHttpResult())
            .RequirePermission("configurator.approve").WithName("GetConfigurationValidationPreview").Produces<ValidationPreview>();

        // E-1: validar pede 2FA recente (TOTP dos últimos 15 min); a recusa (403 two_factor_required) não grava nada e o front repete depois do código.
        routes.MapPost("/{id:guid}/validate", async (Guid id, ValidateConfigurationInput input, ConfigurationService service, CancellationToken ct) =>
                (await service.ValidateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("configurator.approve").RequireRecentTwoFactor().WithName("ValidateConfiguration").Produces<ConfigurationView>();

        routes.MapPost("/{id:guid}/revise", async (Guid id, ConfigurationVersionInput input, HttpContext http, ConfigurationService service, CancellationToken ct) =>
            {
                var revised = await service.ReviseAsync(id, input, ct);
                return revised.IsSuccess ? Results.Created(Base + revised.Value.Id, revised.Value) : Respond(http, revised);
            })
            .RequirePermission("configurator.approve").RequireRateLimiting(ConfiguratorCalculatePolicy.Name).RequireIdempotencyKey()
            .WithName("ReviseConfiguration").Produces<ConfigurationView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status429TooManyRequests);

        routes.MapPost("/{id:guid}/cancel", async (Guid id, CancelConfigurationInput input, ConfigurationService service, CancellationToken ct) =>
                (await service.CancelAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("configurator.configure").WithName("CancelConfiguration").Produces<ConfigurationView>();
        return routes;
    }

    /// <summary>A resposta do cálculo, com o <c>Retry-After</c> quando os semáforos estão cheios (429 <c>calculation_busy</c>).</summary>
    private static IResult Respond<T>(HttpContext http, Result<T> result)
    {
        if (result.IsFailure && result.Error!.Code == "calculation_busy")
        {
            http.Response.Headers.RetryAfter = "1";
        }

        return result.ToHttpResult();
    }
}

/// <summary>
/// Política nomeada <c>configurator-calculate</c> (CFG-03a CA 5, M-6): calcular, salvar, recalcular e revisar rodam o motor, então dividem uma cota de 30 por
/// minuto por tenant e usuário (<see cref="ConfiguratorCalculateOptions"/>), além dos semáforos por tenant e global do <see cref="ConfiguratorCalculator"/>.
/// </summary>
public sealed class ConfiguratorCalculatePolicy() : ConfiguratorRatePolicy(Name, Message, "configurator_calculate_rate_limited")
{
    public const string Name = "configurator-calculate";
    public const string Message = "Muitos cálculos seguidos. Aguarde um instante para calcular de novo.";

    protected override int Permit(HttpContext httpContext) =>
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<IOptions<ConfiguratorCalculateOptions>>(httpContext.RequestServices)?.Value.PermitPerMinute ?? 30;

    protected override string Scope(HttpContext httpContext) => "calculate";
}
