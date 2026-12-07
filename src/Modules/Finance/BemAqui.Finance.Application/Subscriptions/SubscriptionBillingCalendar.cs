using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// REC-01d CA 8: a primeira competência sem cobrança da assinatura (qualquer situação, menos a desvinculada da migração desfeita) e fora da janela que o
/// job diário já alcança (vencimento − antecedência ≤ hoje). O reajuste confirmado só vale daí em diante: nenhum título gerado muda e nenhuma rodada em
/// andamento cobra o valor antigo num mês que já é do novo.
/// </summary>
public sealed class SubscriptionBillingCalendar(IFinanceDb db, SubscriptionSettingsService settings, TimeProvider clock) : ISubscriptionBillingCalendar
{
    public async Task<DateOnly> NextOpenCompetenceAsync(Guid subscriptionId, int dueDay, CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var lead = (await settings.GetAsync(cancellationToken)).LeadDays;
        var last = await db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.SubscriptionId == subscriptionId && i.Status != SubscriptionInvoiceStatus.Unlinked && SubscriptionInvoice.CoveringKinds.Contains(i.Kind))
            .MaxAsync(i => (DateOnly?)i.Competence, cancellationToken);
        var competence = last is { } l && l >= SubscriptionSchedule.CompetenceOf(today) ? l.AddMonths(1) : SubscriptionSchedule.CompetenceOf(today);
        while (Due(competence, dueDay).AddDays(-lead) <= today)
        {
            competence = competence.AddMonths(1);
        }

        return competence;
    }

    public Task<bool> HasChargeAsync(Guid subscriptionId, DateOnly competence, CancellationToken cancellationToken = default) =>
        db.SubscriptionInvoices.AsNoTracking()
            .AnyAsync(i => i.SubscriptionId == subscriptionId && i.Competence == competence && i.Status != SubscriptionInvoiceStatus.Unlinked
                && SubscriptionInvoice.CoveringKinds.Contains(i.Kind), cancellationToken);

    public Task<DateOnly?> LastChargedCompetenceAsync(Guid subscriptionId, DateOnly before, CancellationToken cancellationToken = default) =>
        db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.SubscriptionId == subscriptionId && i.Competence < before && i.Status != SubscriptionInvoiceStatus.Unlinked
                && SubscriptionInvoice.CoveringKinds.Contains(i.Kind))
            .MaxAsync(i => (DateOnly?)i.Competence, cancellationToken);

    private static DateOnly Due(DateOnly competence, int dueDay) =>
        new(competence.Year, competence.Month, Math.Min(dueDay, DateTime.DaysInMonth(competence.Year, competence.Month)));
}
