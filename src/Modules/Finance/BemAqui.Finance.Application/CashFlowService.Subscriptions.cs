using System.Globalization;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>Competência futura de assinatura ainda sem título (REC-01b CA 11): id sintético estável por (assinatura, competência).</summary>
public sealed record SubscriptionForecast(Guid Id, Guid SubscriptionId, Guid PartyId, string PlanName, DateOnly Competence, decimal Amount, DateOnly DueDate);

public sealed partial class CashFlowService
{
    public const string SubscriptionForecastKind = "SubscriptionForecast";

    /// <summary>Até quantos meses à frente as assinaturas entram previstas no fluxo (CA 11).</summary>
    public const int SubscriptionForecastMonths = 12;

    /// <summary>
    /// "Assinaturas previstas" (CA 11): as competências das assinaturas <c>Active</c> com vencimento de hoje até <paramref name="to"/> (no máximo 12 meses),
    /// pelo valor vigente, sem as já cobertas (mensal, proporcional, cortesia ou migrada; a multa e a diferença não cobrem) nem as cortesias; nada é gravado.
    /// </summary>
    public async Task<IReadOnlyList<SubscriptionForecast>> SubscriptionForecastsAsync(DateOnly today, DateOnly to, CancellationToken cancellationToken = default)
    {
        var limit = today.AddMonths(SubscriptionForecastMonths);
        var until = to < limit ? to : limit;
        var active = await subscriptions.ListDueAsync(until, cancellationToken);
        if (active.Count == 0)
        {
            return [];
        }

        var ids = active.Select(s => s.Id).ToList();
        var titled = (await db.SubscriptionInvoices.AsNoTracking().Where(i => ids.Contains(i.SubscriptionId) && SubscriptionInvoice.CoveringKinds.Contains(i.Kind)).Select(i => new { i.SubscriptionId, i.Competence }).ToListAsync(cancellationToken))
            .Select(i => (i.SubscriptionId, i.Competence)).ToHashSet();
        var result = new List<SubscriptionForecast>();
        foreach (var s in active)
        {
            var leadDays = (until.DayNumber - today.DayNumber) + 31;
            foreach (var charge in SubscriptionSchedule.DueUntil(s.AmountFor, s.DueDay, s.StartedOn, s.FreeMonths, s.ProratedFirstMonth, today, leadDays, s.BillFrom, s.BillUntil))
            {
                if (charge.DueDate < today || charge.DueDate > until || charge.Kind == SubscriptionInvoiceKind.Waived || titled.Contains((s.Id, charge.Competence)))
                {
                    continue;
                }

                result.Add(new SubscriptionForecast(ForecastId(s.Id, charge.Competence), s.Id, s.PartyId, s.PlanNameFor(charge.Competence), charge.Competence, charge.Amount, charge.DueDate));
            }
        }

        return result;
    }

    /// <summary>Id do item previsto: o da assinatura com a competência (aaaamm) misturada nos últimos bytes.</summary>
    public static Guid ForecastId(Guid subscriptionId, DateOnly competence)
    {
        Span<byte> bytes = stackalloc byte[16];
        subscriptionId.TryWriteBytes(bytes);
        var stamp = (competence.Year * 100) + competence.Month;
        for (var i = 0; i < 4; i++)
        {
            bytes[12 + i] ^= (byte)(stamp >> (8 * i));
        }

        return new Guid(bytes);
    }

    private static string ForecastDescription(SubscriptionForecast f) =>
        $"Assinaturas previstas: {f.PlanName} {f.Competence.ToString("MM/yyyy", CultureInfo.InvariantCulture)}";

    private static CashFlowItem ForecastItem(SubscriptionForecast f, string? partyName) =>
        new(SubscriptionForecastKind, f.Id, null, ForecastDescription(f), partyName, f.Amount, f.DueDate, false, true, SubscriptionBillingService.Link);
}
