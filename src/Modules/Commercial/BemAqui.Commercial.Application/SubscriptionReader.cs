using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Application;

/// <summary>Contrato público das assinaturas para a cobrança (REC-01b CA 2): só as ativas, só os campos da cobrança.</summary>
public sealed class SubscriptionReader(ICommercialDb db) : ISubscriptionReader
{
    public async Task<IReadOnlyList<BillableSubscription>> ListDueAsync(DateOnly until, CancellationToken cancellationToken = default) =>
        await WithStepsAsync(await Billable(db.ContractSubscriptions.AsNoTracking().Where(s => s.Status == SubscriptionStatus.Active && s.StartedOn != null && s.StartedOn <= until)
            .OrderBy(s => s.StartedOn).ThenBy(s => s.Id))
            .ToListAsync(cancellationToken), cancellationToken);

    public async Task<BillableSubscription?> FindActiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await Billable(db.ContractSubscriptions.AsNoTracking().Where(s => s.Id == id && s.Status == SubscriptionStatus.Active && s.StartedOn != null))
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : (await WithStepsAsync([row], cancellationToken))[0];
    }

    /// <summary>REC-01d: os reajustes confirmados viram degraus de preço (novo valor a partir da competência de vigência).</summary>
    private async Task<IReadOnlyList<BillableSubscription>> WithStepsAsync(List<BillableSubscription> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return rows;
        }

        var ids = rows.Select(r => r.Id).ToList();
        var steps = (await db.SubscriptionAdjustments.AsNoTracking()
                .Where(a => ids.Contains(a.SubscriptionId) && a.Status == AdjustmentStatus.Confirmed && a.NewAmount != null && a.EffectiveCompetence != null)
                .Select(a => new { a.SubscriptionId, Effective = a.EffectiveCompetence!.Value, Amount = a.NewAmount!.Value }).ToListAsync(ct))
            .ToLookup(a => a.SubscriptionId);
        return rows.Select(r => steps.Contains(r.Id)
            ? r with { PriceSteps = steps[r.Id].OrderBy(x => x.Effective).Select(x => new SubscriptionPriceStep(x.Effective, x.Amount)).ToList() }
            : r).ToList();
    }

    /// <summary>REC-01c: o piso da cobrança (<c>billing_start_competence</c>) vai como <c>BillFrom</c>.</summary>
    private static IQueryable<BillableSubscription> Billable(IQueryable<ContractSubscription> rows) =>
        rows.Select(s => new BillableSubscription(s.Id, s.ContractId, s.PartyId, s.PlanName, s.MonthlyAmount, s.DueDay, s.StartedOn!.Value, s.FreeMonths,
            s.FirstMonthMode == FirstMonthMode.Prorated, s.BillingStartCompetence));
}

/// <summary>
/// Início por data (ADR 0056 §5, REC-01b): a assinatura agendada para uma data que chegou ativa no job diário, uma vez só, com <c>started_on</c> = a data
/// combinada, e publica <c>SubscriptionActivated</c>. A aprovação já ativa a data que passou; aqui ficam as futuras.
/// </summary>
public sealed class SubscriptionStartService(ICommercialDb db, IEventPublisher events, TimeProvider clock)
{
    public async Task<int> ActivateDueAsync(CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var due = await db.ContractSubscriptions
            .Where(s => s.Status == SubscriptionStatus.Scheduled && s.StartMode == SubscriptionStartMode.Date && s.StartDate != null && s.StartDate <= today)
            .ToListAsync(cancellationToken);
        var count = 0;
        foreach (var subscription in due)
        {
            if (subscription.Activate(subscription.StartDate!.Value))
            {
                events.Publish(new SubscriptionActivated(subscription.Id, subscription.ContractId, subscription.PartyId, subscription.StartedOn!.Value));
                count++;
            }
        }

        if (count > 0)
        {
            // xmin: outro job no mesmo tenant que ativou primeiro faz este falhar inteiro (o Hangfire repete e não acha mais nada agendado).
            await db.SaveChangesAsync(cancellationToken);
        }

        return count;
    }
}

public sealed record SubscriptionStartArgs;

/// <summary>Ativação das assinaturas por data de um tenant (REC-01b); argumentos sem dado.</summary>
public sealed class SubscriptionStartJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<SubscriptionStartJob> logger)
    : TenantJob<SubscriptionStartArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, SubscriptionStartArgs args, CancellationToken cancellationToken) =>
        services.GetRequiredService<SubscriptionStartService>().ActivateDueAsync(cancellationToken);
}

/// <summary>Recorrente global diário (05:50 de São Paulo, antes da cobrança das 06:00) que enfileira a ativação por tenant ativo.</summary>
public sealed class SubscriptionStartRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<SubscriptionStartJob, SubscriptionStartArgs>(directory, jobs)
{
    public const string Id = "commercial-subscription-start";
    public const string Cron = "50 5 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override SubscriptionStartArgs ArgsFor(TenantInfo tenant) => new();
}
