using BemAqui.BuildingBlocks.Agenda;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Application;

/// <summary>Argumentos do job de reajuste de um tenant (sem dado): <c>RefreshIndexes</c> = rodada mensal dos índices; senão, a diária das propostas.</summary>
public sealed record SubscriptionAdjustmentArgs(bool RefreshIndexes = false);

/// <summary>
/// Reajuste anual de um tenant (REC-01d): sempre com <c>tenantId</c> (FND-16), mesmo o índice sendo dado público. Só com o módulo <c>subscriptions</c>
/// liberado, conferido de novo aqui (o módulo pode ter sido desligado entre o enfileiramento e a execução).
/// </summary>
public sealed class SubscriptionAdjustmentJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<SubscriptionAdjustmentJob> logger)
    : TenantJob<SubscriptionAdjustmentArgs>(directory, scopes, logger)
{
    public const string Module = "subscriptions";

    /// <summary>Enfileira só para o tenant com o módulo <c>subscriptions</c> liberado (recurso ligado).</summary>
    public static async Task<bool> ReleasedAsync(ITenantResolver resolver, TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(Module) == true;
    }

    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, SubscriptionAdjustmentArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(Module) != true)
        {
            return Task.CompletedTask;
        }

        var service = services.GetRequiredService<SubscriptionAdjustmentService>();
        return args.RefreshIndexes ? service.RefreshIndexesAsync(cancellationToken) : service.RunDailyAsync(cancellationToken);
    }
}

/// <summary>Recorrente diário (05:40 de São Paulo) que enfileira as propostas de reajuste por tenant ativo.</summary>
public sealed class SubscriptionAdjustmentRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<SubscriptionAdjustmentJob, SubscriptionAdjustmentArgs>(directory, jobs)
{
    public const string Id = "commercial-subscription-adjustments";
    public const string Cron = "40 5 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override SubscriptionAdjustmentArgs ArgsFor(TenantInfo tenant) => new();

    protected override Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken) =>
        SubscriptionAdjustmentJob.ReleasedAsync(resolver, tenant, cancellationToken);
}

/// <summary>Recorrente mensal (dia 12, 05:20; o IPCA sai por volta do dia 10) que atualiza as variações dos índices em uso, por tenant.</summary>
public sealed class IndexValuesRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<SubscriptionAdjustmentJob, SubscriptionAdjustmentArgs>(directory, jobs)
{
    public const string Id = "commercial-index-values";
    public const string Cron = "20 5 12 * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override SubscriptionAdjustmentArgs ArgsFor(TenantInfo tenant) => new(RefreshIndexes: true);

    protected override Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken) =>
        SubscriptionAdjustmentJob.ReleasedAsync(resolver, tenant, cancellationToken);
}

/// <summary>
/// Reajustes na Minha pauta e no card "Aguardando sua decisão" do painel (REC-01d): propostas pendentes ou vencidas, para quem tem
/// <c>subscriptions.approve</c>; o link abre a aba Assinatura do contrato.
/// </summary>
public sealed class SubscriptionsAgendaSource(ICommercialDb db) : IAgendaSource
{
    public const string AdjustmentsPending = "subscriptions.adjustments_pending";

    private static readonly AgendaCategory[] Declared =
    [
        new(AdjustmentsPending, "subscriptions", "subscriptions.approve", AgendaTier.Unblocks, "os reajustes de assinatura aguardando confirmação"),
    ];

    public string Module => "subscriptions";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Wants(AdjustmentsPending))
        {
            return [];
        }

        var open = db.SubscriptionAdjustments.AsNoTracking().Where(a => a.Status == AdjustmentStatus.Pending || a.Status == AdjustmentStatus.Overdue);
        var count = await open.CountAsync(cancellationToken);
        if (count == 0)
        {
            return [];
        }

        var rows = await open.OrderBy(a => a.Anniversary).Take(AgendaLimits.EntriesPerCategory)
            .Join(db.ContractSubscriptions.AsNoTracking(), a => a.SubscriptionId, s => s.Id, (a, s) => new { a.ContractId, a.Anniversary, a.Status, s.PlanName })
            .ToListAsync(cancellationToken);
        var title = count == 1 ? "1 reajuste de assinatura aguarda confirmação" : $"{count} reajustes de assinatura aguardam confirmação";
        return
        [
            new AgendaItem(AdjustmentsPending, title, "Nada muda de valor sem a sua confirmação; o cliente é avisado ao confirmar.", null, rows[0].Anniversary, null,
                AgendaTier.Unblocks, count, "Confirmar reajuste",
                [.. rows.Select(r => new AgendaEntry($"Reajuste de {r.PlanName}", r.Status == AdjustmentStatus.Overdue ? "Passou do aniversário" : $"Aniversário em {r.Anniversary:dd'/'MM'/'yyyy}",
                    SubscriptionAdjustmentService.Link(r.ContractId), r.Anniversary, null, r.Status == AdjustmentStatus.Overdue ? "Vencido" : null))]),
        ];
    }
}
