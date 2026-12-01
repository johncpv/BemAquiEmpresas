using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Platform.Application.Conecta;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BemAqui.Platform.Infrastructure.Conecta;

/// <summary>
/// Cliente do registro no Conecta (INT-05 CA 14 e 16): <c>HttpClient</c> <c>conecta-registration</c> com o guarda de rede dos avisos (só
/// <c>https</c>, só IP público, sem redirecionamento), 10 s, resposta até 16 KB. Só os códigos de erro conhecidos voltam; nada do corpo vai para log.
/// </summary>
public sealed class HttpConectaRegistrationClient(IHttpClientFactory factory) : IConectaRegistrationClient
{
    public const string HttpClientName = "conecta-registration";
    private const int MaxBody = 16 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ConectaCall<ConectaRegisterResponse>> RegisterAsync(string url, ConectaRegisterRequest request, CancellationToken cancellationToken)
    {
        var (status, body) = await PostAsync(url, new { code = request.Code, host = request.Host, proofId = request.ProofId, erpLabel = request.ErpLabel }, cancellationToken);
        if (status is null)
        {
            return ConectaCall<ConectaRegisterResponse>.Failed("unreachable");
        }

        if (status == HttpStatusCode.OK)
        {
            try
            {
                var response = JsonSerializer.Deserialize<RegisterBody>(body!, Json);
                return response is null
                    ? ConectaCall<ConectaRegisterResponse>.Failed("invalid_response")
                    : new ConectaCall<ConectaRegisterResponse>(new ConectaRegisterResponse(response.EnvironmentId, response.ClientId ?? string.Empty,
                        response.ClientSecretSha256 ?? string.Empty, response.ConfirmToken ?? string.Empty, response.ConfirmBefore, response.RedirectUri ?? string.Empty,
                        response.StartUrl ?? string.Empty, response.WebhookUrl ?? string.Empty), null);
            }
            catch (JsonException)
            {
                return ConectaCall<ConectaRegisterResponse>.Failed("invalid_response");
            }
        }

        return ConectaCall<ConectaRegisterResponse>.Failed(ErrorCode(status.Value, body));
    }

    public async Task<ConectaCall<bool>> ConfirmAsync(string url, Guid environmentId, string confirmToken, CancellationToken cancellationToken)
    {
        var (status, body) = await PostAsync(url, new { environmentId, confirmToken }, cancellationToken);
        return status switch
        {
            null => ConectaCall<bool>.Failed("unreachable"),
            HttpStatusCode.OK or HttpStatusCode.NoContent => new ConectaCall<bool>(true, null),
            _ => ConectaCall<bool>.Failed(ErrorCode(status.Value, body)),
        };
    }

    private async Task<(HttpStatusCode? Status, byte[]? Body)> PostAsync(string url, object payload, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return (null, null);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await factory.CreateClient(HttpClientName).PostAsJsonAsync(uri, payload, Json, timeout.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + read > MaxBody)
                {
                    return (null, null);
                }

                buffer.Write(chunk, 0, read);
            }

            return (response.StatusCode, buffer.ToArray());
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return (null, null);
        }
    }

    private static string ErrorCode(HttpStatusCode status, byte[]? body)
    {
        if (status == HttpStatusCode.TooManyRequests || (int)status >= 500)
        {
            return "unreachable";
        }

        try
        {
            using var doc = JsonDocument.Parse(body ?? []);
            var code = doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return code is "domain_proof_failed" or "registration_refused" ? code : "registration_refused";
        }
        catch (JsonException)
        {
            return "registration_refused";
        }
    }

    private sealed record RegisterBody(
        [property: JsonPropertyName("environmentId")] Guid EnvironmentId,
        [property: JsonPropertyName("clientId")] string? ClientId,
        [property: JsonPropertyName("clientSecretSha256")] string? ClientSecretSha256,
        [property: JsonPropertyName("confirmToken")] string? ConfirmToken,
        [property: JsonPropertyName("confirmBefore")] DateTimeOffset ConfirmBefore,
        [property: JsonPropertyName("redirectUri")] string? RedirectUri,
        [property: JsonPropertyName("startUrl")] string? StartUrl,
        [property: JsonPropertyName("webhookUrl")] string? WebhookUrl);
}

/// <summary>
/// Estado dos registros em memória (INT-05 CA 17): os hashes aceitos e os endereços do registro mais recente. Recarregado na subida, a cada 30 s
/// (<see cref="ConectaRegistrationRefresher"/>) e na hora em que esta instância muda um registro. Falha ao ler o catálogo mantém o último estado.
/// </summary>
public sealed partial class CatalogConectaRegistrationState(IServiceScopeFactory scopes, TimeProvider clock, ILogger<CatalogConectaRegistrationState> logger) : IConectaRegistrationState
{
    private volatile ConectaRegistrationSnapshot current = ConectaRegistrationSnapshot.Empty;

    public ConectaRegistrationSnapshot Current => current;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            var rows = await db.ConectaRegistrations.AsNoTracking().Where(r => r.Status != ConectaRegistrationStatus.Revoked)
                .OrderByDescending(r => r.RegisteredAt).ToListAsync(cancellationToken);
            var now = clock.GetUtcNow();
            var latest = rows.FirstOrDefault(r => r.Status == ConectaRegistrationStatus.Active) ?? rows.FirstOrDefault();
            current = new ConectaRegistrationSnapshot(rows.SelectMany(r => r.AcceptedHashes(now)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                NullIfEmpty(latest?.StartUrl), NullIfEmpty(latest?.RedirectUri), NullIfEmpty(latest?.WebhookUrl));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RefreshFailed(logger, ex.GetType().Name);
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Registro no Conecta: não consegui recarregar do catálogo ({Error}); sigo com o último estado.")]
    private static partial void RefreshFailed(ILogger logger, string error);
}

/// <summary>Recarga do estado na subida e a cada 30 s (o anterior da rotação some sozinho depois dos 10 min).</summary>
public sealed class ConectaRegistrationRefresher(IConectaRegistrationState state, TimeProvider clock) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            await state.RefreshAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public static class ConectaRegistrationSetup
{
    public static IServiceCollection AddConectaRegistration(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        services.Configure<ConectaRegistrationOptions>(configuration.GetSection(ConectaRegistrationOptions.Section));
        services.AddScoped<IConectaRegistrationDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.AddScoped<ConectaRegistrationService>();
        services.AddScoped<IConectaRegistrationClient, HttpConectaRegistrationClient>();
        services.AddSingleton<CatalogConectaRegistrationState>();
        services.AddSingleton<IConectaRegistrationState>(sp => sp.GetRequiredService<CatalogConectaRegistrationState>());
        services.AddHostedService<ConectaRegistrationRefresher>();
        services.AddHttpClient(HttpConectaRegistrationClient.HttpClientName, c =>
            {
                c.Timeout = TimeSpan.FromSeconds(10);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("BemAqui-Empresas/1");
            })
            .ConfigurePrimaryHttpMessageHandler(sp => OutboundUrlGuard.CreateHandler(OutboundSubscriptionService.PrivateAllowed(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<OutboundWebhookOptions>>().Value, sp.GetRequiredService<IHostEnvironment>())))
            .RedactLoggedHeaders(_ => true);
        return services;
    }
}
