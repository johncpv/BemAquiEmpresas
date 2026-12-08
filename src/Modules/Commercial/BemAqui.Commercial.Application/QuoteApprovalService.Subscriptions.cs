using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Aprovação com plano de assinatura (REC-01a CA 5 a 8): cada plano vira uma assinatura do contrato, com as condições congeladas; a do início na aprovação ou
/// numa data que já chegou nasce ativa, a do início por evento fica agendada até o evento do projeto.
/// </summary>
public sealed partial class QuoteApprovalService
{
    /// <summary>Planos do orçamento, na ordem das linhas, com o nome da linha.</summary>
    private async Task<List<(QuoteSubscription Subscription, string Plan, int Sequence, Guid? ItemId)>> PlansAsync(Guid quoteId, CancellationToken ct)
    {
        var rows = await (from s in db.QuoteSubscriptions.AsNoTracking()
                          join i in db.QuoteItems.AsNoTracking() on s.QuoteItemId equals i.Id
                          where s.QuoteId == quoteId
                          orderby i.Sequence
                          select new { Subscription = s, i.Description, i.Sequence, i.ItemId }).ToListAsync(ct);
        return rows.Select(r => (r.Subscription, r.Description, r.Sequence, r.ItemId)).ToList();
    }

    /// <summary>Pré-condições dos planos (CA 3 e 12): recurso liberado e condições válidas agora (o início por evento exige projeto).</summary>
    private async Task<List<ApprovalPrecondition>> SubscriptionPreconditionsAsync(
        Guid quoteId, List<(QuoteSubscription Subscription, string Plan, int Sequence, Guid? ItemId)> plans, bool oneTime, CancellationToken ct)
    {
        var checks = new List<ApprovalPrecondition>
        {
            new(tenant.Resolved?.IsReleased(QuoteSubscriptionPlans.ModuleCode) == true, "Plano de assinatura: funcionalidade não liberada nessa versão do sistema.", "itens"),
        };
        var kinds = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId).Select(i => new { i.Id, i.Kind }).ToListAsync(ct);
        var ids = plans.Select(p => p.Subscription.QuoteItemId).ToHashSet();
        var kind = ExecutionKindRule.For(ServiceExecutionReleased, kinds.Where(k => !ids.Contains(k.Id)).Select(k => k.Kind).ToList());
        IReadOnlyCollection<string> execution = [];
        if (kind == ExecutionKind.Service && plans.Any(p => p.Subscription.TriggerEvent == SharedKernel.TriggerEvent.StageCompleted))
        {
            var items = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId && !ids.Contains(i.Id)).OrderBy(i => i.Sequence).Select(i => new { i.ItemId, i.Quantity }).ToListAsync(ct);
            var plan = await stages.ForApprovalAsync(items.Select(i => (i.ItemId, i.Quantity)).ToList(), await ChosenTemplateAsync(quoteId, ct), ct);
            execution = plan is { } copied ? copied.Stages.Where(s => s.Role == StageRole.Execution).Select(s => s.Code).ToHashSet(StringComparer.Ordinal) : [];
        }

        foreach (var (subscription, name, _, _) in plans)
        {
            var violation = subscription.Terms.Validate(null, oneTime, kind, execution);
            checks.Add(new(violation is null, violation is null ? $"Plano {name}: condições completas." : $"Plano {name}: {violation.Message}", "itens"));
        }

        if (!oneTime)
        {
            checks.Add(new(!await db.QuoteMilestones.AnyAsync(m => m.QuoteId == quoteId, ct), "Orçamento só com plano de assinatura não leva marco de pagamento: remova os marcos.", "condicoes"));
        }

        return checks;
    }

    /// <summary>As assinaturas do contrato (CA 5 a 8): uma por plano; ativa já na aprovação ou na data que chegou, agendada no início por evento.</summary>
    private async Task<List<ContractSubscription>> CreateSubscriptionsAsync(Contract contract, DateTimeOffset now, CancellationToken ct)
    {
        var today = BusinessTime.Today(clock);
        var created = new List<ContractSubscription>();
        var plans = await PlansAsync(contract.QuoteId!.Value, ct);
        var lineIds = plans.Select(p => p.Subscription.QuoteItemId).ToList();
        var lines = await db.QuoteItems.AsNoTracking().Where(i => lineIds.Contains(i.Id)).Select(i => new { i.Id, i.Quantity, i.UnitPrice }).ToDictionaryAsync(i => i.Id, ct);
        foreach (var (subscription, name, _, itemId) in plans)
        {
            var row = ContractSubscription.From(contract.Id, contract.PartyId, itemId, subscription.QuoteItemId, name, subscription.Terms, now);
            // REC-01g CA 1: a assinatura nasce com um item na quantidade e no preço da linha; sem quantidade (linha antiga), 1 × a mensalidade.
            var line = lines.GetValueOrDefault(subscription.QuoteItemId);
            var quantity = line is { Quantity: > 0 } ? line.Quantity : 1m;
            var unitPrice = line is not null && QuotePricing.Money(line.UnitPrice * quantity) == subscription.MonthlyAmount ? line.UnitPrice : subscription.MonthlyAmount;
            if (unitPrice == subscription.MonthlyAmount)
            {
                quantity = 1m;
            }

            db.SubscriptionItems.Add(new SubscriptionItem
            {
                SubscriptionId = row.Id, ItemId = itemId, Description = name.Length > SubscriptionItem.MaxDescriptionLength ? name[..SubscriptionItem.MaxDescriptionLength] : name,
                UnitPrice = unitPrice, Quantity = quantity, Position = 1, CreatedAt = now,
            });
            var startsOn = row.StartMode switch
            {
                SubscriptionStartMode.Approval => today,
                SubscriptionStartMode.Date when row.StartDate is { } date && date <= today => date,
                _ => (DateOnly?)null,
            };
            if (startsOn is { } on && row.Activate(on))
            {
                events.Publish(new SubscriptionActivated(row.Id, contract.Id, contract.PartyId, on));
            }

            db.ContractSubscriptions.Add(row);
            created.Add(row);
        }

        return created;
    }
}
