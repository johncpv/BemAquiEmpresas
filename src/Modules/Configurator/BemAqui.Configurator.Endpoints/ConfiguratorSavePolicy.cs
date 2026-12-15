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
/// Base das políticas de taxa do configurador: partição por tenant, usuário (<c>sub</c>) e padrão da rota (não o caminho cru: variar caixa ou formato do
/// Guid não cria partição nova); acima do teto, 429 ProblemDetails com <c>Retry-After</c>.
/// </summary>
public abstract class ConfiguratorRatePolicy(string name, string message, string code) : IRateLimiterPolicy<string>
{
    private static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(1);

    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } = async (context, _) =>
    {
        var wait = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? retry : DefaultWindow;
        context.HttpContext.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        await Results.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: message, detail: message,
            extensions: new Dictionary<string, object?> { ["code"] = code }).ExecuteAsync(context.HttpContext);
    };

    protected abstract int Permit(HttpContext httpContext);

    /// <summary>A janela da cota: um minuto por padrão.</summary>
    protected virtual TimeSpan Window => DefaultWindow;

    /// <summary>O que separa as cotas dentro de tenant e usuário: por padrão, o padrão da rota; a política pode juntar rotas numa cota só.</summary>
    protected virtual string Scope(HttpContext httpContext) =>
        (httpContext.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText ?? "-";

    public RateLimitPartition<string> GetPartition(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var tenant = httpContext.RequestServices.GetService<ITenantContext>()?.Tenant?.Id.ToString() ?? "-";
        var user = httpContext.User.FindFirst("sub")?.Value ?? "-";
        var route = Scope(httpContext);
        var permit = Math.Max(1, Permit(httpContext));
        return RateLimitPartition.GetFixedWindowLimiter(name + "|" + tenant + "|" + user + "|" + route, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permit,
            Window = Window,
            QueueLimit = 0,
        });
    }
}

/// <summary>
/// Política nomeada <c>configurator-save</c> (CFG-01b CA 36, revisão A-3): o "Salvar rascunho" lê e confere o documento inteiro (e, nas próximas histórias,
/// gera as regras prontas), então tem teto por tenant, usuário e rota: 20 por minuto (<see cref="ConfiguratorSaveOptions"/>).
/// </summary>
public sealed class ConfiguratorSavePolicy() : ConfiguratorRatePolicy(Name, Message, "configurator_save_rate_limited")
{
    public const string Name = "configurator-save";
    public const string Message = "Muitas gravações seguidas. Aguarde um instante para salvar de novo.";

    protected override int Permit(HttpContext httpContext) => httpContext.RequestServices.GetService<IOptions<ConfiguratorSaveOptions>>()?.Value.PermitPerMinute ?? 20;

    /// <summary>Salvar rascunho e excluir cálculo (que sai pelo mesmo salvar) dividem a mesma cota por tenant e usuário.</summary>
    protected override string Scope(HttpContext httpContext) => "save";
}

/// <summary>Política nomeada <c>configurator-lookup</c> (revisão de segurança): busca de item e resolução de códigos em lote, 60 por minuto por tenant, usuário e rota.</summary>
public sealed class ConfiguratorLookupPolicy() : ConfiguratorRatePolicy(Name, Message, "configurator_lookup_rate_limited")
{
    public const string Name = "configurator-lookup";
    public const string Message = "Muitas buscas seguidas. Aguarde um instante para buscar de novo.";
    public const int PermitPerMinute = 60;

    protected override int Permit(HttpContext httpContext) => PermitPerMinute;
}

/// <summary>
/// Política nomeada <c>configurator-simulate</c> (CFG-02b CA 26, revisão M-6): cada simulação roda o motor, então vale 30 por minuto por tenant e usuário
/// (<see cref="ConfiguratorSimulateOptions"/>). Soma-se aos semáforos por tenant e global do <see cref="ConfiguratorCalculator"/>.
/// </summary>
public sealed class ConfiguratorSimulatePolicy() : ConfiguratorRatePolicy(Name, Message, "configurator_simulate_rate_limited")
{
    public const string Name = "configurator-simulate";
    public const string Message = "Muitas simulações seguidas. Aguarde um instante para simular de novo.";

    protected override int Permit(HttpContext httpContext) => httpContext.RequestServices.GetService<IOptions<ConfiguratorSimulateOptions>>()?.Value.PermitPerMinute ?? 30;

    /// <summary>Todas as simulações do usuário dividem a mesma cota, qualquer que seja a revisão.</summary>
    protected override string Scope(HttpContext httpContext) => "simulate";
}

/// <summary>
/// Política nomeada <c>configurator-analyze</c> (CFG-02d CA 2): a análise da fórmula em edição só lê e confere, sem calcular, mas roda a cada pausa da digitação:
/// 120 por minuto por tenant e usuário (<see cref="ConfiguratorAnalyzeOptions"/>), todas as revisões na mesma cota.
/// </summary>
public sealed class ConfiguratorAnalyzePolicy() : ConfiguratorRatePolicy(Name, Message, "configurator_analyze_rate_limited")
{
    public const string Name = "configurator-analyze";
    public const string Message = "Muitas conferências seguidas. Aguarde um instante para continuar digitando.";

    protected override int Permit(HttpContext httpContext) => httpContext.RequestServices.GetService<IOptions<ConfiguratorAnalyzeOptions>>()?.Value.PermitPerMinute ?? 120;

    protected override string Scope(HttpContext httpContext) => "analyze";
}

/// <summary>
/// Política nomeada <c>configurator-export</c> (CFG-02e, revisão M-3): exportar entrega o segredo industrial e custa leitura e auditoria, então vale 20 por
/// hora por tenant e usuário (<see cref="ConfiguratorExportOptions"/>), todas as revisões na mesma cota.
/// </summary>
public sealed class ConfiguratorExportPolicy() : ConfiguratorRatePolicy(Name, Message, "configurator_export_rate_limited")
{
    public const string Name = "configurator-export";
    public const string Message = "Muitas exportações seguidas. Aguarde um pouco para exportar de novo.";

    protected override int Permit(HttpContext httpContext) => httpContext.RequestServices.GetService<IOptions<ConfiguratorExportOptions>>()?.Value.PermitPerHour ?? 20;

    protected override TimeSpan Window => TimeSpan.FromHours(1);

    protected override string Scope(HttpContext httpContext) => "export";
}

/// <summary>
/// Política nomeada <c>configurator-import</c> (CFG-02e CA 10): a prévia e a importação leem e conferem o arquivo inteiro e regeram toda regra pronta, então
/// valem 10 por minuto por tenant e usuário (<see cref="ConfiguratorImportOptions"/>), prévia e importação na mesma cota.
/// </summary>
public sealed class ConfiguratorImportPolicy() : ConfiguratorRatePolicy(Name, Message, "configurator_import_rate_limited")
{
    public const string Name = "configurator-import";
    public const string Message = "Muitas importações seguidas. Aguarde um instante para importar de novo.";

    protected override int Permit(HttpContext httpContext) => httpContext.RequestServices.GetService<IOptions<ConfiguratorImportOptions>>()?.Value.PermitPerMinute ?? 10;

    /// <summary>Prévia, importação de configurador novo e de nova revisão e prévia do exemplo dividem a mesma cota.</summary>
    protected override string Scope(HttpContext httpContext) => "import";
}
