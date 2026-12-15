using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Contracts;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Refaz o vínculo do memorial com o projeto (CFG-03d CA 16): na aprovação com o Configurador desligado (trava "Só antes da lista de materiais"), o item do projeto
/// nasce com a raiz do memorial e sem data de vínculo. Quando o módulo volta, este job grava o projeto e o item no memorial, pelo mesmo contrato da aprovação
/// (a origem gravada no memorial é conferida; idempotente). Item que o Configurador recusa fica pendente e é tentado de novo na próxima rodada, os menos tentados primeiro (um item que nunca vincula não trava o lote);
/// depois de <see cref="MaxAttempts"/> tentativas o job para de tentar esse item e registra um aviso uma única vez (a última recusa fica no item).
/// </summary>
public sealed partial class ConfigurationProjectLinker(ICommercialDb db, IProductConfigurations configurations, TenantContextHolder tenant, TimeProvider clock, ILogger<ConfigurationProjectLinker> logger)
{
    public const int BatchSize = 200;
    public const int MaxAttempts = 24;

    public async Task<int> RetryAsync(CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved?.IsReleased("configurator") != true)
        {
            return 0;
        }

        var pending = await db.ProjectItems.Where(i => i.ConfigurationRootId != null && i.ConfigurationLinkedAt == null && i.ConfigurationLinkAttempts < MaxAttempts)
            .OrderBy(i => i.ConfigurationLinkAttempts).ThenBy(i => i.Id).Take(BatchSize).ToListAsync(cancellationToken);
        var linked = 0;
        var changed = false;
        foreach (var item in pending)
        {
            var result = await configurations.AttachProjectAsync(item.ConfigurationRootId!.Value, item.QuoteItemId, item.ProjectId, item.Id, cancellationToken);
            if (result.IsFailure)
            {
                item.ConfigurationLinkAttempts++;
                item.ConfigurationLinkRefusal = result.Error?.Code is { Length: > 0 } code ? code[..Math.Min(code.Length, 80)] : "unknown";
                changed = true;
                if (item.ConfigurationLinkAttempts >= MaxAttempts)
                {
                    LogGaveUp(logger, item.Id, item.ConfigurationLinkRefusal, MaxAttempts);
                }
                else
                {
                    LogRefused(logger, item.Id, item.ConfigurationLinkRefusal);
                }

                continue;
            }

            item.ConfigurationLinkedAt = clock.GetUtcNow();
            linked++;
            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return linked;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Vínculo do memorial com o item do projeto {ProjectItemId} recusado {Attempts} vezes (último motivo {Code}); o job desistiu e o item precisa de atenção.")]
    private static partial void LogGaveUp(ILogger logger, Guid projectItemId, string? code, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Vínculo do memorial com o item do projeto {ProjectItemId} recusado ({Code}); fica pendente.")]
    private static partial void LogRefused(ILogger logger, Guid projectItemId, string? code);
}

public sealed record LinkConfigurationsArgs;

public sealed class LinkConfigurationsJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<LinkConfigurationsJob> logger) : TenantJob<LinkConfigurationsArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, LinkConfigurationsArgs args, CancellationToken cancellationToken) =>
        services.GetRequiredService<ConfigurationProjectLinker>().RetryAsync(cancellationToken);
}

/// <summary>Recorrente global de hora em hora (minuto 40) que enfileira o vínculo pendente por tenant ativo; sem pendente, o job termina sem ler mais nada.</summary>
public sealed class LinkConfigurationsRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs) : GlobalRecurringJob<LinkConfigurationsJob, LinkConfigurationsArgs>(directory, jobs)
{
    public const string Id = "configuration-project-link";
    public const string Cron = "40 * * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override LinkConfigurationsArgs ArgsFor(TenantInfo tenant) => new();
}
