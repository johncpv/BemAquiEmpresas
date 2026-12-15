using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Infrastructure.Demo;

/// <summary>
/// Conferência na subida (DEMO-02 CA 3): com <c>Platform:Demo:Enabled</c> desligado (o dedicado da Konebras) e tenant de demonstração no catálogo, ele já é tratado
/// como suspenso pelo resolvedor; aqui sai o alerta de plataforma. Falha de leitura (catálogo ainda sem a coluna) só vai para o log.
/// </summary>
public sealed partial class DemoStartupCheck(IServiceScopeFactory scopes, IOptions<DemoOptions> options, IAlertSink alerts, ILogger<DemoStartupCheck> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Value.Enabled)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var count = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.AsNoTracking().CountAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
            if (count > 0)
            {
                await alerts.RaiseAsync(new Alert(AlertKinds.Demo, null,
                    count + " tenant(s) de demonstração no catálogo com a demonstração desligada: tratados como suspensos.",
                    "Ligue Platform:Demo:Enabled só no SaaS ou suspenda os tenants de demonstração."), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCheckFailed(logger, ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível conferir os tenants de demonstração na subida.")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);
}
