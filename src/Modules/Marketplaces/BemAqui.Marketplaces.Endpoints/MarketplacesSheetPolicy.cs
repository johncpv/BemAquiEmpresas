using System.Globalization;
using System.Threading.RateLimiting;
using BemAqui.BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>
/// Política nomeada <c>marketplaces-sheet</c> (MKT-00e2 CA 15 e 16): "Exportar vínculos" e a prévia de "Importar vínculos" leem a conta inteira ou um arquivo, então
/// valem 10 por minuto por tenant e usuário. Acima disso, 429 ProblemDetails com <c>Retry-After</c>; nunca cita o canal.
/// </summary>
public sealed class MarketplacesSheetPolicy : IRateLimiterPolicy<string>
{
    public const string Name = "marketplaces-sheet";
    public const int PermitPerMinute = 10;

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } = async (context, _) =>
    {
        var wait = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? retry : TimeSpan.FromMinutes(1);
        context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: MarketplacesRetryPolicy.Message, detail: MarketplacesRetryPolicy.Message,
            extensions: new Dictionary<string, object?> { ["code"] = "marketplaces_rate_limited" }).ExecuteAsync(context.HttpContext);
    };

    public RateLimitPartition<string> GetPartition(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var tenant = httpContext.RequestServices.GetService<ITenantContext>()?.Tenant?.Id.ToString() ?? "-";
        var user = httpContext.User.FindFirst("sub")?.Value ?? "-";
        return RateLimitPartition.GetFixedWindowLimiter(Name + "|" + tenant + "|" + user, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = PermitPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });
    }
}
