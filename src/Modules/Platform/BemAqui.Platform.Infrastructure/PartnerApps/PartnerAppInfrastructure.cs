using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BemAqui.Platform.Infrastructure.PartnerApps;

/// <summary>
/// Foto em memória dos aplicativos parceiros (INT-06a-2 CA 2 a 4). Recarregada na subida, a cada 30 s (<see cref="PartnerAppRefresher"/>) e no aviso
/// <c>pg_notify</c> do catálogo (<see cref="CatalogChangeListener"/>). Cada aplicativo passa pelas regras de carga (<see cref="PartnerAppRules.Load"/>); o
/// <c>client_id</c> do Conecta é reservado e o parceiro que o usa é ignorado. O que a carga recusa ou corrige vira alerta da plataforma, uma vez por mudança.
/// Falha ao ler o catálogo esvazia a foto (falha fechada): todo parceiro é recusado e o Conecta segue pela configuração.
/// </summary>
public sealed partial class CatalogPartnerAppCatalog(IServiceScopeFactory scopes, IAlertSink alerts, TimeProvider clock, ILogger<CatalogPartnerAppCatalog> logger)
    : IPartnerAppCatalog, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IReadOnlyList<AppDefinition> _current = [];
    private string _lastProblems = string.Empty;

    public IReadOnlyList<AppDefinition> Current => _current;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            IReadOnlyList<PartnerAppRecord> records;
            string? reserved;
            await using (var scope = scopes.CreateAsyncScope())
            {
                records = await scope.ServiceProvider.GetRequiredService<IPartnerAppStore>().LoadAsync(clock.GetUtcNow(), cancellationToken);
                // O Conecta vem da configuração, sem o catálogo (resolução tardia: a definição do Conecta não depende desta foto).
                reserved = scope.ServiceProvider.GetService<IAppDefinitions>()?.Conecta.ClientId;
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
            await AlertAsync(problems, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _current = [];
            RefreshFailed(logger, ex.GetType().Name);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AlertAsync(List<string> problems, CancellationToken cancellationToken)
    {
        var text = string.Join("\n", problems.Order(StringComparer.Ordinal));
        if (string.Equals(text, _lastProblems, StringComparison.Ordinal))
        {
            return;
        }

        _lastProblems = text;
        if (problems.Count == 0)
        {
            return;
        }

        foreach (var problem in problems)
        {
            LoadProblem(logger, problem);
        }

        await alerts.RaiseAsync(new Alert(AlertKinds.PartnerAppDefinition, null, "Cadastro de aplicativo parceiro corrigido na carga do catálogo", text), cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    [LoggerMessage(EventId = 6102, Level = LogLevel.Warning, Message = "Aplicativos parceiros: não consegui ler o catálogo ({Error}); todo parceiro fica recusado até a próxima carga.")]
    private static partial void RefreshFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 6103, Level = LogLevel.Warning, Message = "Aplicativo parceiro corrigido na carga: {Problem}")]
    private static partial void LoadProblem(ILogger logger, string problem);
}

/// <summary>Recarga da foto na subida e a cada 30 s (o vencimento de um hash e o aviso perdido entram aqui).</summary>
public sealed class PartnerAppRefresher(IPartnerAppCatalog catalog, TimeProvider clock) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            await catalog.RefreshAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public static class PartnerAppSetup
{
    public static IServiceCollection AddPartnerApps(IServiceCollection services)
    {
        services.TryAddScoped<IPartnerAppsDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.TryAddScoped<IPartnerAppStore, CatalogPartnerAppStore>();
        services.TryAddSingleton<CatalogPartnerAppCatalog>();
        services.TryAddSingleton<IPartnerAppCatalog>(sp => sp.GetRequiredService<CatalogPartnerAppCatalog>());
        services.AddHostedService<PartnerAppRefresher>();
        return services;
    }
}
