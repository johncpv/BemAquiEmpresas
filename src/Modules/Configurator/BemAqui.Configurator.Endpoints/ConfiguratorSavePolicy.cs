using System.Globalization;
using System.Threading.RateLimiting;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.Configurator.Endpoints;

/// <summary>
/// Política nomeada <c>configurator-save</c> (CFG-01b CA 36, revisão A-3): o "Salvar rascunho" lê e confere o documento inteiro (e, nas próximas histórias,
/// gera as regras prontas), então tem teto por tenant, usuário e rota: 20 por minuto (<see cref="ConfiguratorSaveOptions"/>); acima, 429 com
/// <c>Retry-After</c>.
/// </summary>
public sealed class ConfiguratorSavePolicy : IRateLimiterPolicy<string>
{
    public const string Name = "configurator-save";
    public const string Message = "Muitas gravações seguidas. Aguarde um instante para salvar de novo.";
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } = async (context, _) =>
    {
        var wait = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? retry : Window;
        context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: Message, detail: Message,
            extensions: new Dictionary<string, object?> { ["code"] = "configurator_save_rate_limited" }).ExecuteAsync(context.HttpContext);
    };

    public RateLimitPartition<string> GetPartition(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var tenant = httpContext.RequestServices.GetService<ITenantContext>()?.Tenant?.Id.ToString() ?? "-";
        var user = httpContext.User.FindFirst("sub")?.Value ?? "-";
        var route = httpContext.Request.Path.Value ?? "-";
        var permit = Math.Max(1, httpContext.RequestServices.GetService<IOptions<ConfiguratorSaveOptions>>()?.Value.PermitPerMinute ?? 20);
        return RateLimitPartition.GetFixedWindowLimiter("configurator-save|" + tenant + "|" + user + "|" + route, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permit,
            Window = Window,
            QueueLimit = 0,
        });
    }
}
