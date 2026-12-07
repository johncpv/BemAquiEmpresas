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

/// <summary>
/// Contrato público das assinaturas para a cobrança (REC-01b CA 2): só as que cobram, só os campos da cobrança. REC-01e: a cancelada no aviso prévio segue
/// cobrando até o fim (<c>BillUntil</c>); a suspensa não cobra; a troca de plano e o reajuste viram degraus de preço.
/// </summary>
public sealed class SubscriptionReader(ICommercialDb db) : ISubscriptionReader
{
    /// <summary>Folga para a cancelada: a rodada que falhou alguns dias ainda alcança as competências até o fim.</summary>
    private const int CancelledGraceDays = 45;

    public async Task<IReadOnlyList<BillableSubscription>> ListDueAsync(DateOnly until, CancellationToken cancellationToken = default)
    {
        var graceFrom = until.AddDays(-CancelledGraceDays);
        return await WithStepsAsync(await Billable(db.ContractSubscriptions.AsNoTracking()
                .Where(s => s.MergedIntoId == null && (s.ExternalId == null || s.BillingByErp) && s.StartedOn != null && s.StartedOn <= until
                    && (s.Status == SubscriptionStatus.Active || (s.Status == SubscriptionStatus.Cancelled && s.EndsOn != null && s.CancelledAt != null && s.EndsOn >= graceFrom)))
                .OrderBy(s => s.StartedOn).ThenBy(s => s.Id), cancellationToken),
            cancellationToken);
    }

    public async Task<BillableSubscription?> FindActiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var rows = await Billable(db.ContractSubscriptions.AsNoTracking().Where(s => s.Id == id && s.ExternalId == null && s.MergedIntoId == null && s.Status == SubscriptionStatus.Active && s.StartedOn != null), cancellationToken);
        return rows.Count == 0 ? null : (await WithStepsAsync(rows, cancellationToken))[0];
    }

    public async Task<BillableSubscription?> FindBillableAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var rows = await Billable(db.ContractSubscriptions.AsNoTracking().Where(s => s.Id == id && s.MergedIntoId == null && (s.ExternalId == null || s.BillingByErp) && s.StartedOn != null
            && (s.Status == SubscriptionStatus.Active || (s.Status == SubscriptionStatus.Cancelled && s.EndsOn != null && s.CancelledAt != null))), cancellationToken);
        return rows.Count == 0 ? null : (await WithStepsAsync(rows, cancellationToken))[0];
    }

    /// <summary>REC-01d/e: os reajustes confirmados e as trocas aprovadas viram degraus de preço; o nome do plano antes da 1ª troca é o de origem.</summary>
    private async Task<IReadOnlyList<BillableSubscription>> WithStepsAsync(List<BillableSubscription> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return rows;
        }

        var ids = rows.Select(r => r.Id).ToList();
        var steps = await SubscriptionPricing.StepsAsync(db, ids, ct);
        // REC-01g CA 4 e 5: a assinatura do aplicativo cobra pelo uso (degraus por competência, com as linhas) e espera a confirmação da variação.
        var usage = await SubscriptionUsagePricing.PricingAsync(db, ids, ct);
        return rows.Select(r => usage.TryGetValue(r.Id, out var u)
            ? r with { MonthlyAmount = u.BaseAmount, PriceSteps = u.Steps, BaseLines = u.BaseLines, HeldCompetences = u.Held }
            : steps.TryGetValue(r.Id, out var list)
                ? r with { PriceSteps = list.Steps, PlanName = list.BasePlanName ?? r.PlanName }
                : r).ToList();
    }

    /// <summary>REC-01c: o piso da cobrança (<c>billing_start_competence</c>) vai como <c>BillFrom</c>; REC-01e: o fim, como <c>BillUntil</c>.</summary>
    private static async Task<List<BillableSubscription>> Billable(IQueryable<ContractSubscription> rows, CancellationToken ct) =>
        (await rows.Select(s => new
            {
                s.Id, s.ContractId, s.PartyId, s.PlanName, s.MonthlyAmount, s.DueDay, StartedOn = s.StartedOn!.Value, s.FreeMonths,
                Prorated = s.FirstMonthMode == FirstMonthMode.Prorated, s.BillingStartCompetence,
                Until = s.Status == SubscriptionStatus.Cancelled || !s.AutoRenew ? s.EndsOn : null,
            }).ToListAsync(ct))
        .Select(s => new BillableSubscription(s.Id, s.ContractId, s.PartyId, s.PlanName, s.MonthlyAmount, s.DueDay, s.StartedOn, s.FreeMonths, s.Prorated,
            s.BillingStartCompetence, null, s.Until is { } u ? SubscriptionLifecycleRules.MonthOf(u) : null)).ToList();
}

/// <summary>Degraus de preço da assinatura (REC-01d e REC-01e), para a cobrança, o reajuste e a tela.</summary>
public static class SubscriptionPricing
{
    public sealed record PriceSteps(IReadOnlyList<SubscriptionPriceStep> Steps, string? BasePlanName);

    /// <summary>
    /// Reajustes confirmados e trocas de plano aprovadas, em ordem de vigência (na mesma vigência, a troca vale por último: o preço novo é o negociado).
    /// <c>BasePlanName</c>: o plano antes da primeira troca.
    /// </summary>
    public static async Task<Dictionary<Guid, PriceSteps>> StepsAsync(ICommercialDb db, List<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var adjustments = await db.SubscriptionAdjustments.AsNoTracking()
            .Where(a => ids.Contains(a.SubscriptionId) && a.Status == AdjustmentStatus.Confirmed && a.NewAmount != null && a.EffectiveCompetence != null)
            .Select(a => new { a.SubscriptionId, Effective = a.EffectiveCompetence!.Value, Amount = a.NewAmount!.Value }).ToListAsync(ct);
        var changes = await db.SubscriptionChanges.AsNoTracking()
            .Where(c => ids.Contains(c.SubscriptionId) && c.Kind == SubscriptionChangeKind.PlanChange && c.Status == SubscriptionChangeStatus.Approved
                && c.EffectiveCompetence != null && c.ToAmount != null)
            .Select(c => new { c.SubscriptionId, Effective = c.EffectiveCompetence!.Value, Amount = c.ToAmount!.Value, c.ToPlanName, c.FromPlanName, c.CreatedAt })
            .ToListAsync(ct);
        var result = new Dictionary<Guid, PriceSteps>();
        foreach (var id in adjustments.Select(a => a.SubscriptionId).Concat(changes.Select(c => c.SubscriptionId)).Distinct())
        {
            var steps = adjustments.Where(a => a.SubscriptionId == id).Select(a => (a.Effective, Order: 0, Step: new SubscriptionPriceStep(a.Effective, a.Amount)))
                .Concat(changes.Where(c => c.SubscriptionId == id).Select(c => (c.Effective, Order: 1, Step: new SubscriptionPriceStep(c.Effective, c.Amount, c.ToPlanName))))
                .OrderBy(x => x.Effective).ThenBy(x => x.Order).Select(x => x.Step).ToList();
            var first = changes.Where(c => c.SubscriptionId == id).OrderBy(c => c.Effective).ThenBy(c => c.CreatedAt).FirstOrDefault();
            result[id] = new PriceSteps(steps, first?.FromPlanName);
        }

        return result;
    }

    /// <summary>Valor da competência pelos degraus (o mesmo cálculo do <see cref="BillableSubscription.AmountFor"/>).</summary>
    public static decimal AmountFor(decimal contracted, IReadOnlyList<SubscriptionPriceStep>? steps, DateOnly competence) =>
        new BillableSubscription(Guid.Empty, Guid.Empty, Guid.Empty, string.Empty, contracted, 1, competence, 0, false, PriceSteps: steps).AmountFor(competence);

    /// <summary>Valor vigente para a próxima mudança (reajuste ou troca): o do degrau de vigência mais tarde; sem degrau, o contratado.</summary>
    public static async Task<decimal> CurrentAmountAsync(ICommercialDb db, ContractSubscription subscription, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var steps = await StepsAsync(db, [subscription.Id], ct);
        return steps.TryGetValue(subscription.Id, out var s) && s.Steps.Count > 0 ? s.Steps[^1].MonthlyAmount : subscription.MonthlyAmount;
    }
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
