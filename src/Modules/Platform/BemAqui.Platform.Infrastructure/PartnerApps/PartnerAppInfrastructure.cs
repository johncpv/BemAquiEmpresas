using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Infrastructure.PartnerApps;

/// <summary>Seção <c>Integrations:PartnerApps</c> da foto dos aplicativos parceiros.</summary>
public sealed class PartnerAppCatalogOptions
{
    public const string Section = "Integrations:PartnerApps";

    /// <summary>
    /// Quanto tempo a última foto boa vale quando o catálogo não responde (padrão 2 min). Passado esse tempo sem carga bem-sucedida, a foto fica vazia (falha
    /// fechada). Suspensão e liberação só mudam com carga bem-sucedida.
    /// </summary>
    public TimeSpan StaleGrace { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// Foto em memória dos aplicativos parceiros (INT-06a-2 CA 2 a 4). Recarregada na subida, a cada 30 s (<see cref="PartnerAppRefresher"/>) e no aviso
/// <c>pg_notify</c> do catálogo (<see cref="CatalogChangeListener"/>). Cada aplicativo passa pelas regras de carga (<see cref="PartnerAppRules.Load"/>); o
/// <c>client_id</c> do Conecta é reservado e o parceiro que o usa é ignorado. O que a carga recusa ou corrige vira alerta da plataforma, uma vez por mudança.
/// <para>
/// Recargas agrupadas: no máximo uma rodando e uma pendente; quem chega com uma pendente espera por ela (ela começa depois da chegada e vê a mudança). A
/// recarga em si nunca lança: falha ao ler o catálogo mantém a última foto boa por até <see cref="PartnerAppCatalogOptions.StaleGrace"/> e depois a esvazia
/// (falha fechada, o Conecta segue pela configuração); falha do alerta só vai para o log. Quem chama só recebe o cancelamento do próprio token.
/// </para>
/// </summary>
public sealed partial class CatalogPartnerAppCatalog(
    IServiceScopeFactory scopes, IAlertSink alerts, TimeProvider clock, IOptions<PartnerAppCatalogOptions> options, ILogger<CatalogPartnerAppCatalog> logger)
    : IPartnerAppCatalog, IDisposable
{
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _running = new(1, 1);
    private readonly CancellationTokenSource _disposed = new();
    private Task? _pending;
    private volatile IReadOnlyList<AppDefinition> _current = [];
    private DateTimeOffset? _lastGood;
    private long _loadedAtTicks;
    private string _lastProblems = string.Empty;

    public IReadOnlyList<AppDefinition> Current => _current;

    public DateTimeOffset? LoadedAt => Volatile.Read(ref _loadedAtTicks) is var ticks and > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        Task pending;
        lock (_lock)
        {
            // A recarga pendente ainda não começou: quem chega agora entra nela. Senão agenda a próxima (espera a que está rodando).
            _pending ??= Task.Run(RunAsync, CancellationToken.None);
            pending = _pending;
        }

        return pending.WaitAsync(cancellationToken);
    }

    private async Task RunAsync()
    {
        var acquired = false;
        try
        {
            await _running.WaitAsync(_disposed.Token);
            acquired = true;
            lock (_lock)
            {
                _pending = null; // começou: quem chegar daqui em diante agenda a próxima
            }

            if (await LoadAsync() is { } problems)
            {
                await AlertQuietlyAsync(problems);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException && _disposed.IsCancellationRequested)
        {
            // desligando
        }
        catch (Exception ex)
        {
            RefreshFailed(logger, ex.GetType().Name);
        }
        finally
        {
            if (acquired)
            {
                ReleaseQuietly();
            }
        }
    }

    private void ReleaseQuietly()
    {
        try
        {
            _running.Release();
        }
        catch (ObjectDisposedException)
        {
            // desligando
        }
    }

    /// <summary>Lê o catálogo e publica a foto; null quando a leitura falhou (a foto fica como está dentro da tolerância, ou vazia depois dela).</summary>
    private async Task<List<string>?> LoadAsync()
    {
        IReadOnlyList<PartnerAppRecord> records;
        string? reserved;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            records = await scope.ServiceProvider.GetRequiredService<IPartnerAppStore>().LoadAsync(clock.GetUtcNow(), _disposed.Token);
            // O Conecta vem da configuração, sem o catálogo (resolução tardia: a definição do Conecta não depende desta foto).
            reserved = scope.ServiceProvider.GetService<IAppDefinitions>()?.Conecta.ClientId;
        }
        catch (Exception ex) when (!_disposed.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            if (_lastGood is { } good && now - good < options.Value.StaleGrace)
            {
                RefreshFailedKept(logger, ex.GetType().Name, good);
            }
            else
            {
                _current = [];
                RefreshFailed(logger, ex.GetType().Name);
            }

            return null;
        }

        var definitions = new List<AppDefinition>();
        var problems = new List<string>();
        foreach (var record in records)
        {
            if (reserved is not null && string.Equals(record.ClientId, reserved, StringComparison.Ordinal))
            {
                problems.Add(record.ClientId + ": client_id reservado ao Conecta: aplicativo ignorado");
                continue;
            }

            var load = PartnerAppRules.Load(record);
            problems.AddRange(load.Problems);
            if (load.Definition is { } definition)
            {
                definitions.Add(definition);
            }
        }

        _current = definitions;
        _lastGood = clock.GetUtcNow();
        Volatile.Write(ref _loadedAtTicks, _lastGood.Value.UtcTicks);
        return problems;
    }

    /// <summary>Alerta fora da publicação da foto: qualquer falha (inclusive cancelamento) só vai para o log e o alerta sai de novo na próxima carga.</summary>
    private async Task AlertQuietlyAsync(List<string> problems)
    {
        var text = string.Join("\n", problems.Order(StringComparer.Ordinal));
        if (string.Equals(text, _lastProblems, StringComparison.Ordinal))
        {
            return;
        }

        if (problems.Count == 0)
        {
            _lastProblems = text;
            return;
        }

        foreach (var problem in problems)
        {
            LoadProblem(logger, problem);
        }

        try
        {
            await alerts.RaiseAsync(new Alert(AlertKinds.PartnerAppDefinition, null, "Cadastro de aplicativo parceiro corrigido na carga do catálogo", text), _disposed.Token);
            _lastProblems = text;
        }
        catch (Exception ex)
        {
            AlertFailed(logger, ex.GetType().Name);
        }
    }

    // O contêiner descarta duas vezes (registro concreto e pela interface): o segundo descarte não faz nada.
    private int _disposeCount;

    public void Dispose()
    {
        if (Interlocked.Increment(ref _disposeCount) != 1)
        {
            return;
        }

        _disposed.Cancel();
        _disposed.Dispose();
        _running.Dispose();
    }

    [LoggerMessage(EventId = 6102, Level = LogLevel.Warning, Message = "Aplicativos parceiros: não consegui ler o catálogo ({Error}); todo parceiro fica recusado até a próxima carga.")]
    private static partial void RefreshFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 6103, Level = LogLevel.Warning, Message = "Aplicativo parceiro corrigido na carga: {Problem}")]
    private static partial void LoadProblem(ILogger logger, string problem);

    [LoggerMessage(EventId = 6104, Level = LogLevel.Warning, Message = "Aplicativos parceiros: não consegui ler o catálogo ({Error}); sigo com a foto de {LastGood} dentro da tolerância.")]
    private static partial void RefreshFailedKept(ILogger logger, string error, DateTimeOffset lastGood);

    [LoggerMessage(EventId = 6105, Level = LogLevel.Warning, Message = "Aplicativos parceiros: o alerta da carga falhou ({Error}); a foto foi publicada e o alerta sai na próxima carga.")]
    private static partial void AlertFailed(ILogger logger, string error);
}

/// <summary>
/// Recarga da foto na subida e a cada 30 s (o vencimento de um hash e o aviso perdido entram aqui). A cada volta também limpa o cache do resolvedor de tenant,
/// para a liberação por empresa (<c>catalog.tenant_partner_apps</c>, que vem no tenant resolvido) valer em até 30 s mesmo sem o NOTIFY.
/// </summary>
public sealed partial class PartnerAppRefresher(IPartnerAppCatalog catalog, ITenantResolver resolver, TimeProvider clock, ILogger<PartnerAppRefresher> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await catalog.RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                RefreshFailed(logger, ex.GetType().Name); // nunca derruba o serviço (a foto já trata a própria falha)
            }

            resolver.Invalidate();
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(EventId = 6106, Level = LogLevel.Warning, Message = "Aplicativos parceiros: a recarga periódica falhou ({Error}); tento de novo em 30 s.")]
    private static partial void RefreshFailed(ILogger logger, string error);
}

public static class PartnerAppSetup
{
    public static IServiceCollection AddPartnerApps(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PartnerAppCatalogOptions>(configuration.GetSection(PartnerAppCatalogOptions.Section));
        services.TryAddScoped<IPartnerAppsDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.TryAddScoped<IPartnerAppStore, CatalogPartnerAppStore>();
        services.TryAddSingleton<CatalogPartnerAppCatalog>();
        services.TryAddSingleton<IPartnerAppCatalog>(sp => sp.GetRequiredService<CatalogPartnerAppCatalog>());
        services.AddMemoryCache();
        services.TryAddSingleton<IPartnerAppLogos, CatalogPartnerAppLogos>();
        services.AddHostedService<PartnerAppRefresher>();
        // INT-11: Plataforma → Aplicativos parceiros.
        services.TryAddScoped<PartnerAppSupport>();
        services.TryAddScoped<PartnerAppAdminService>();
        services.TryAddScoped<IPartnerAppEvidenceCollector, SandboxPartnerEvidenceCollector>(); // INT-17: evidência nas empresas de teste
        services.TryAddScoped<PartnerAppChecklistService>();
        services.TryAddScoped<PartnerAppCredentialService>();
        services.TryAddScoped<PartnerAppReleaseService>();
        services.TryAddTransient<PartnerAppWithdrawnJob>();
        services.TryAddTransient<PartnerAppStatusNoticeJob>();
        return services;
    }
}
