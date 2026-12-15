using System.Globalization;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

public sealed partial class SubscriptionInvoiceService
{
    public const string CoveredCode = "subscription_competence_covered";

    /// <summary>
    /// "Gerar competência agora" (REC-01c CA 8, <c>finance.edit</c>): cobra um mês específico da assinatura ativa, inclusive antes do piso da migração (a
    /// competência passada sem título que a prévia mostrou como "não será gerada"). Mesma trava do job: competência com qualquer cobrança (inclusive a
    /// migrada) = 409, e o índice único decide a corrida.
    /// </summary>
    public async Task<Result<GeneratedCompetence>> GenerateNowAsync(GenerateCompetenceInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var subscription = await subscriptions.FindActiveAsync(input.SubscriptionId, cancellationToken);
        if (subscription is null)
        {
            return Error.NotFound("subscription_not_found", "Assinatura ativa não encontrada.");
        }

        var today = BusinessTime.Today(clock);
        var competence = SubscriptionSchedule.CompetenceOf(input.Competence);
        var month = competence.ToString("MM/yyyy", CultureInfo.InvariantCulture);
        if (competence < SubscriptionSchedule.CompetenceOf(subscription.StartedOn))
        {
            return Error.Validation("competence_before_start", $"A competência {month} fica antes do início da assinatura.",
                new Dictionary<string, string[]> { ["competence"] = ["Antes do início da assinatura."] });
        }

        if (subscription.BillUntil is { } until && competence > until)
        {
            return Error.Validation("competence_after_end", $"A competência {month} fica depois do fim da assinatura.",
                new Dictionary<string, string[]> { ["competence"] = ["Depois do fim da assinatura."] });
        }

        if (competence > SubscriptionSchedule.CompetenceOf(today).AddMonths(1))
        {
            return Error.Validation("competence_too_far", "Gere à mão só até o mês que vem: as próximas o ERP gera sozinho, na antecedência combinada.",
                new Dictionary<string, string[]> { ["competence"] = ["Só até o mês que vem."] });
        }

        if (await CoveredByAsync(subscription.Id, competence, cancellationToken) is { } covered)
        {
            return Error.Conflict(CoveredCode, covered);
        }

        var charge = SubscriptionSchedule.ChargeFor(subscription.AmountFor(competence), subscription.DueDay, subscription.StartedOn, subscription.FreeMonths,
            subscription.ProratedFirstMonth, competence);
        Guid? revenue = null;
        if (charge.Kind != SubscriptionInvoiceKind.Waived && (revenue = await settings.RevenueAccountAsync(cancellationToken)) is null)
        {
            return Error.Conflict("subscription_revenue_missing", NoRevenueMessage);
        }

        if (!await TryCreateAsync(subscription, charge, revenue, today, cancellationToken))
        {
            // Outro job ou clique gravou a competência primeiro: a trava do banco segurou.
            return Error.Conflict(CoveredCode, await CoveredByAsync(subscription.Id, competence, cancellationToken) ?? $"A competência {month} já tem cobrança.");
        }

        var created = await db.SubscriptionInvoices.AsNoTracking().Where(i => i.SubscriptionId == subscription.Id && i.Competence == competence && i.Kind == charge.Kind)
            .Select(i => new { i.Id, i.ReceivableId }).FirstAsync(cancellationToken);
        return new GeneratedCompetence(created.Id, competence, created.ReceivableId, created.ReceivableId is null ? $"Cortesia de {month} registrada" : $"Cobrança de {month} gerada");
    }

    /// <summary>Mensagem da competência já coberta (qualquer tipo, inclusive a migrada), com o número do título quando há.</summary>
    private async Task<string?> CoveredByAsync(Guid subscriptionId, DateOnly competence, CancellationToken ct)
    {
        var row = await db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.SubscriptionId == subscriptionId && i.Competence == competence && i.Status != SubscriptionInvoiceStatus.Unlinked)
            .Select(i => new { i.ReceivableId, i.Kind }).FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var month = competence.ToString("MM/yyyy", CultureInfo.InvariantCulture);
        var number = row.ReceivableId is { } id ? await db.Receivables.AsNoTracking().Where(r => r.Id == id).Select(r => r.Number).FirstOrDefaultAsync(ct) : null;
        return number is null ? $"A competência {month} já está coberta (cortesia)." : $"A competência {month} já tem cobrança: título {number}.";
    }
}
