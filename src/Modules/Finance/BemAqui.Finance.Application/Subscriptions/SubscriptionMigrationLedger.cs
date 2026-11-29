using System.Globalization;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Lado Finance da migração (REC-01c): lista os títulos, confere os vínculos e grava as linhas <c>Migrated</c>. Nunca muda título (número, valor,
/// vencimento, boleto, origem): só aponta a competência para ele. A trava de dupla cobrança é do banco (índice único da competência coberta e do título
/// migrado) mais esta checagem.
/// </summary>
public sealed class SubscriptionMigrationLedger(IFinanceDb db, TimeProvider clock) : ISubscriptionMigrationLedger
{
    public const string CancelledBlocker = "Título cancelado: não entra na assinatura.";
    public const string OpeningBlocker = "Título de implantação: não entra na assinatura.";
    public const string OriginBlocker = "Título de outra origem: não entra na assinatura.";
    public const string LinkedBlocker = "Título já ligado a uma assinatura.";
    public const string NoDueBlocker = "Título sem vencimento (marco por evento): não entra na assinatura.";
    public const string RefusedCode = "migration_title_refused";
    public const string CoveredCompetenceIndex = "ux_subscription_invoices_covered_competence";
    public const string MigratedReceivableIndex = "ux_subscription_invoices_migrated_receivable";

    public async Task<IReadOnlyList<MigrationTitle>> TitlesAsync(Guid partyId, Guid contractId, decimal monthlyAmount, CancellationToken cancellationToken = default)
    {
        var rows = await db.Receivables.AsNoTracking()
            .Where(r => r.PartyId == partyId && (r.ContractId == contractId || (r.ContractId == null && (r.Origin == DocumentOrigin.Manual || r.Origin == DocumentOrigin.Opening))))
            .OrderBy(r => r.DueDate == null).ThenBy(r => r.DueDate).ThenBy(r => r.Number)
            .Take(500)
            .ToListAsync(cancellationToken);
        var linked = await LinkedAsync(rows.Select(r => r.Id).ToList(), cancellationToken);
        var blockers = rows.ToDictionary(r => r.Id, r => Blocker(r, linked));
        var suggested = SubscriptionMigrationRules.Suggest(rows.Select(r => new MigrationTitleFacts(r.Id, r.DueDate, r.Amount, blockers[r.Id] is null)), monthlyAmount);
        return rows.Select(r => new MigrationTitle(r.Id, r.Number, r.Description, r.Origin, r.ContractId == contractId, r.Status, r.DueDate, r.Amount, r.Balance,
            r.BillingSlipId != null, blockers[r.Id], suggested.TryGetValue(r.Id, out var c) ? c : null)).ToList();
    }

    public async Task<Result<MigrationPlan>> PlanAsync(MigrationPlanInput input, CancellationToken cancellationToken = default)
    {
        var checkedLinks = await CheckAsync(input, cancellationToken);
        return checkedLinks.IsFailure ? checkedLinks.Error! : Plan(input, checkedLinks.Value);
    }

    public async Task<Result<MigrationPlan>> LinkAsync(Guid subscriptionId, MigrationPlanInput input, CancellationToken cancellationToken = default)
    {
        var checkedLinks = await CheckAsync(input, cancellationToken);
        if (checkedLinks.IsFailure)
        {
            return checkedLinks.Error!;
        }

        var now = clock.GetUtcNow();
        foreach (var (link, receivable) in checkedLinks.Value)
        {
            db.SubscriptionInvoices.Add(SubscriptionInvoice.Migrated(subscriptionId, input.PartyId, link.Competence, receivable.Id, receivable.Amount, receivable.DueDate!.Value,
                link.CollectManually, now));
        }

        return Plan(input, checkedLinks.Value);
    }

    public async Task<Result<int>> UnlinkAsync(Guid subscriptionId, CancellationToken cancellationToken = default)
    {
        if (await db.SubscriptionInvoices.AnyAsync(i => i.SubscriptionId == subscriptionId && i.Kind != SubscriptionInvoiceKind.Migrated, cancellationToken))
        {
            return Error.Conflict("subscription_already_billed",
                "O ERP já gerou cobrança desta assinatura: a migração não pode mais ser desfeita. Para encerrar, use o cancelamento da assinatura.");
        }

        var rows = await db.SubscriptionInvoices.Where(i => i.SubscriptionId == subscriptionId && i.Status == SubscriptionInvoiceStatus.Migrated).ToListAsync(cancellationToken);
        return rows.Count(r => r.Unlink());
    }

    /// <summary>Confere cada vínculo (CA 7): título do tenant e do cliente (senão 404, IDOR), elegível (senão 422), sem repetir título nem competência.</summary>
    private async Task<Result<List<(MigrationLink Link, Receivable Receivable)>>> CheckAsync(MigrationPlanInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Links is not { Count: > 0 } links)
        {
            return Error.Validation("migration_links_required", "Confirme o vínculo de ao menos um título.",
                new Dictionary<string, string[]> { ["links"] = ["Confirme o vínculo de ao menos um título."] });
        }

        if (links.Count > SubscriptionMigrationRules.MaxLinks)
        {
            return Error.Validation("migration_links_too_many", $"No máximo {SubscriptionMigrationRules.MaxLinks} títulos por migração.");
        }

        if (input.MonthlyAmount <= 0 || input.DueDay is < 1 or > 28)
        {
            return Error.Validation("migration_terms_invalid", "Informe a mensalidade (maior que zero) e o dia do vencimento (1 a 28).");
        }

        var normalized = links.Select(l => l with { Competence = SubscriptionSchedule.CompetenceOf(l.Competence) }).ToList();
        if (normalized.Select(l => l.ReceivableId).Distinct().Count() != normalized.Count)
        {
            return Error.Validation("migration_title_repeated", "O mesmo título foi vinculado a duas competências.");
        }

        var repeated = normalized.GroupBy(l => l.Competence).FirstOrDefault(g => g.Count() > 1);
        if (repeated is not null)
        {
            var month = Month(repeated.Key);
            return Error.Validation("migration_competence_repeated", $"Dois títulos na competência {month}: escolha um só (o outro fica fora da assinatura).",
                new Dictionary<string, string[]> { ["links"] = [$"Dois títulos na competência {month}."] });
        }

        var first = SubscriptionSchedule.CompetenceOf(input.StartedOn);
        var ids = normalized.Select(l => l.ReceivableId).ToList();
        var receivables = await db.Receivables.AsNoTracking().Where(r => ids.Contains(r.Id) && r.PartyId == input.PartyId && (r.ContractId == input.ContractId || r.ContractId == null))
            .ToDictionaryAsync(r => r.Id, ct);
        if (receivables.Count != ids.Count)
        {
            // Outro cliente, outro contrato ou outro tenant: não existe para quem pediu (IDOR).
            return Error.NotFound("receivable_not_found", "Título não encontrado para este contrato e cliente.");
        }

        var linked = await LinkedAsync(ids, ct);
        var result = new List<(MigrationLink, Receivable)>();
        for (var i = 0; i < normalized.Count; i++)
        {
            var link = normalized[i];
            var receivable = receivables[link.ReceivableId];
            if (Blocker(receivable, linked) is { } blocker)
            {
                return Error.Validation(RefusedCode, $"{receivable.Number}: {blocker}", new Dictionary<string, string[]> { [$"links[{i}]"] = [blocker] });
            }

            if (link.Competence < first)
            {
                var message = $"A competência {Month(link.Competence)} fica antes do início da assinatura.";
                return Error.Validation(RefusedCode, $"{receivable.Number}: {message}", new Dictionary<string, string[]> { [$"links[{i}]"] = [message] });
            }

            result.Add((link, receivable));
        }

        return result;
    }

    private MigrationPlan Plan(MigrationPlanInput input, List<(MigrationLink Link, Receivable Receivable)> links)
    {
        var today = BusinessTime.Today(clock);
        var covered = links.Select(l => l.Link.Competence).ToHashSet();
        var start = SubscriptionMigrationRules.BillingStart(input.StartedOn, input.DueDay, covered, today);
        var skipped = SubscriptionMigrationRules.Skipped(input.StartedOn, start, covered);
        var upcoming = new List<DateOnly>();
        for (var c = start; upcoming.Count < 3; c = c.AddMonths(1))
        {
            if (!covered.Contains(c))
            {
                upcoming.Add(c);
            }
        }

        var monthly = Math.Round(input.MonthlyAmount, 2, MidpointRounding.AwayFromZero);
        var coveredRows = links.OrderBy(l => l.Link.Competence)
            .Select(l => new MigrationCovered(l.Link.Competence, l.Receivable.Id, l.Receivable.Number, l.Receivable.Amount, l.Receivable.DueDate, l.Receivable.Status, l.Link.CollectManually))
            .ToList();
        var summary = $"O ERP vai gerar a partir de {Month(start)}, a cada mês, no dia {input.DueDay}, {ReceivableService.Money(monthly)}; vai respeitar: "
            + string.Join(", ", coveredRows.Select(c => Month(c.Competence))) + ".";
        return new MigrationPlan(start, monthly, input.DueDay, coveredRows, skipped, upcoming, summary);
    }

    /// <summary>Títulos que já cobrem competência de alguma assinatura (o vínculo desfeito não conta).</summary>
    private async Task<HashSet<Guid>> LinkedAsync(List<Guid> ids, CancellationToken ct) =>
        (await db.SubscriptionInvoices.AsNoTracking().Where(i => i.ReceivableId != null && ids.Contains(i.ReceivableId.Value) && i.Status != SubscriptionInvoiceStatus.Unlinked)
            .Select(i => i.ReceivableId!.Value).ToListAsync(ct)).ToHashSet();

    private static string? Blocker(Receivable r, HashSet<Guid> linked) => r switch
    {
        { Status: ReceivableStatus.Cancelled } => CancelledBlocker,
        { Origin: DocumentOrigin.Opening } => OpeningBlocker,
        { Origin: not (DocumentOrigin.Manual or DocumentOrigin.Contract) } => OriginBlocker,
        _ when linked.Contains(r.Id) => LinkedBlocker,
        { DueDate: null } => NoDueBlocker,
        _ => null,
    };

    private static string Month(DateOnly competence) => competence.ToString("MM/yyyy", CultureInfo.InvariantCulture);
}
