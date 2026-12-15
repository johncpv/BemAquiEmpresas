using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Assinatura lida para o painel (REC-01f): a visão da receita e o que a tabela mostra (fidelidade, fim, situação).</summary>
public sealed record RevenueSource(RevenueSubscription Revenue, int DueDay, int FidelityMonths, DateOnly? FidelityStart, DateOnly? EndsOn, bool AutoRenew, DateOnly? CancelRequestedOn);

/// <summary>
/// Leitura das assinaturas do tenant para a receita recorrente (REC-01f CA 5): só tabelas do Commercial, em três consultas fixas (assinaturas, degraus de preço e
/// suspensões), sem N+1: 10 mil assinaturas viram três idas ao banco. Sem dado pessoal (o nome do cliente vem do Parties, só para a tabela).
/// </summary>
public sealed class RecurringRevenueLoader(ICommercialDb db)
{
    /// <summary>As assinaturas (todas, ou as do contrato), com os degraus de preço e as suspensões do histórico.</summary>
    public async Task<IReadOnlyList<RevenueSource>> LoadAsync(Guid? contractId, CancellationToken ct)
    {
        // REC-01g: a linha antiga da INT-07b juntada na assinatura do mesmo código fica fora (a receita dela está na assinatura).
        var query = db.ContractSubscriptions.AsNoTracking().Where(s => s.MergedIntoId == null);
        if (contractId is { } c)
        {
            query = query.Where(s => s.ContractId == c);
        }

        var rows = await query.Select(s => new
        {
            s.Id, s.ContractId, s.PartyId, s.PlanName, s.MonthlyAmount, s.Status, s.StartedOn, s.FreeMonths, s.DueDay, s.FidelityMonths, s.FidelityFrom, s.EndsOn,
            s.AutoRenew, s.CancelRequestedOn, s.CancelledAt,
        }).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return [];
        }

        // Degraus e suspensões do tenant inteiro (ou do contrato) em uma consulta cada: com milhares de assinaturas, uma lista de ids no IN seria maior que a tabela.
        var adjustments = db.SubscriptionAdjustments.AsNoTracking()
            .Where(a => a.Status == AdjustmentStatus.Confirmed && a.NewAmount != null && a.EffectiveCompetence != null);
        var changes = db.SubscriptionChanges.AsNoTracking();
        if (contractId is { } contract)
        {
            adjustments = adjustments.Where(a => a.ContractId == contract);
            changes = changes.Where(x => x.ContractId == contract);
        }

        var adjustmentSteps = (await adjustments.Select(a => new { a.SubscriptionId, Effective = a.EffectiveCompetence!.Value, Amount = a.NewAmount!.Value }).ToListAsync(ct))
            .ToLookup(a => a.SubscriptionId);
        var history = (await changes
                .Where(x => (x.Kind == SubscriptionChangeKind.PlanChange && x.Status == SubscriptionChangeStatus.Approved && x.EffectiveCompetence != null && x.ToAmount != null)
                    || ((x.Kind == SubscriptionChangeKind.Suspend || x.Kind == SubscriptionChangeKind.Resume) && x.On != null))
                .Select(x => new { x.SubscriptionId, x.Kind, x.EffectiveCompetence, x.ToAmount, x.ToPlanName, x.FromPlanName, x.On, x.CreatedAt })
                .ToListAsync(ct))
            .ToLookup(x => x.SubscriptionId);
        // REC-01g CA 6: a assinatura por uso vira degraus na competência de cada uso (expansão e contração pela quantidade).
        var usage = await SubscriptionUsagePricing.PricingAsync(db, contractId is null ? null : rows.Select(r => r.Id).ToList(), ct);

        return rows.Select(s =>
        {
            // Sem reajuste, troca nem suspensão (a maioria): sem degraus nem pausas, sem montar as listas (carga de 10 mil, REC-01f CA 5).
            IReadOnlyList<SubscriptionPriceStep> steps = [];
            IReadOnlyList<RevenuePause> pauses = [];
            var basePlan = s.PlanName;
            if (history.Contains(s.Id) || adjustmentSteps.Contains(s.Id))
            {
                var own = history[s.Id].OrderBy(x => x.CreatedAt).ToList();
                var plans = own.Where(x => x.Kind == SubscriptionChangeKind.PlanChange).ToList();
                // Mesma ordem do SubscriptionPricing.StepsAsync: por vigência e, na mesma vigência, a troca depois do reajuste.
                steps = adjustmentSteps[s.Id].Select(a => (a.Effective, Order: 0, Step: new SubscriptionPriceStep(a.Effective, a.Amount)))
                    .Concat(plans.Select(p => (Effective: p.EffectiveCompetence!.Value, Order: 1, Step: new SubscriptionPriceStep(p.EffectiveCompetence!.Value, p.ToAmount!.Value, p.ToPlanName))))
                    .OrderBy(x => x.Effective).ThenBy(x => x.Order).Select(x => x.Step).ToList();
                basePlan = plans.OrderBy(p => p.EffectiveCompetence).ThenBy(p => p.CreatedAt).FirstOrDefault()?.FromPlanName ?? s.PlanName;
                pauses = RecurringRevenue.Pauses(own.Where(x => x.Kind is SubscriptionChangeKind.Suspend or SubscriptionChangeKind.Resume)
                    .Select(x => (x.On!.Value, x.Kind == SubscriptionChangeKind.Suspend)), s.DueDay);
            }

            // Fim da receita: a última competência cobrada (cancelada no aviso prévio, encerrada ou com prazo final). Cancelada junto com o contrato, sem fim
            // registrado (COM-04b): o mês do cancelamento, se houver; sem data nenhuma, fica fora da receita (decisão conservadora, registrada na story).
            DateOnly? last = s.EndsOn is { } end && (s.Status is SubscriptionStatus.Cancelled or SubscriptionStatus.Ended || !s.AutoRenew)
                ? RecurringRevenue.MonthOf(end)
                : null;
            var started = s.StartedOn;
            if (s.Status == SubscriptionStatus.Cancelled && s.EndsOn is null)
            {
                if (s.CancelledAt is { } at)
                {
                    last = RecurringRevenue.MonthOf(DateOnly.FromDateTime(BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(at).DateTime));
                }
                else
                {
                    started = null;
                }
            }

            var contracted = s.MonthlyAmount;
            if (usage.TryGetValue(s.Id, out var byUsage))
            {
                contracted = byUsage.BaseAmount;
                steps = byUsage.Steps;
            }

            var revenue = new RevenueSubscription(s.Id, s.ContractId, s.PartyId, basePlan, contracted, s.Status, started, s.FreeMonths, last, steps, pauses);
            return new RevenueSource(revenue, s.DueDay, s.FidelityMonths, s.FidelityFrom ?? s.StartedOn, s.EndsOn, s.AutoRenew, s.CancelRequestedOn);
        }).ToList();
    }
}
