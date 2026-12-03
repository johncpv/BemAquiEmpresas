using BemAqui.BuildingBlocks.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BemAqui.Platform.Infrastructure.Catalog;

/// <summary>
/// LISTEN no canal <c>tenant_changed</c> do catálogo: qualquer mudança em tenants ou domínios limpa o cache. Mudança nos aplicativos parceiros
/// (cadastro, hash ou liberação, INT-06a-2) também recarrega a foto dos parceiros.
/// </summary>
public sealed partial class CatalogChangeListener(
    IConfiguration configuration, ITenantResolver resolver, BemAqui.BuildingBlocks.Integration.IPartnerAppCatalog partners, ILogger<CatalogChangeListener> logger)
    : BackgroundService
{
    private void Changed()
    {
        resolver.Invalidate();
        _ = RefreshPartnersAsync(); // sem await (o aviso não espera a carga), mas com a exceção observada
    }

    private async Task RefreshPartnersAsync()
    {
        try
        {
            await partners.RefreshAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            LogPartnersFailed(logger, ex.GetType().Name);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration.GetConnectionString("Catalog");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(stoppingToken);
                connection.Notification += (_, _) => Changed();
                await using (var listen = new NpgsqlCommand("LISTEN " + CatalogDbContext.ChangeChannel, connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                Changed(); // pode ter perdido avisos enquanto estava desconectado
                while (!stoppingToken.IsCancellationRequested)
                {
                    await connection.WaitAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
            {
                LogListenFailed(logger, ex);
                Changed();
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Catálogo: LISTEN tenant_changed caiu; reconectando em 5 s (cache invalidado).")]
    private static partial void LogListenFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Catálogo: a recarga dos aplicativos parceiros pelo aviso falhou ({Error}); a recarga de 30 s tenta de novo.")]
    private static partial void LogPartnersFailed(ILogger logger, string error);
}
