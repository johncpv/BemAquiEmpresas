using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Plano de assinatura no orçamento (REC-01a CA 1 a 5): a linha ligada a um item recorrente vira "Assinatura" (REC-01g: quantidade × preço = mensalidade) com as
/// condições em <c>quote_subscriptions</c>. A mensalidade não entra no total à vista/marcos nem nos marcos.
/// </summary>
public sealed partial class QuoteService
{
    /// <summary>Condições da linha (CA 2): 404 se a linha não é deste orçamento ou não é assinatura (IDOR).</summary>
    public async Task<Result<QuoteSubscriptionView>> SubscriptionAsync(Guid id, Guid itemId, CancellationToken cancellationToken = default)
    {
        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (quote is null)
        {
            return NotFound();
        }

        var subscription = await db.QuoteSubscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.QuoteId == id && s.QuoteItemId == itemId, cancellationToken);
        return subscription is null ? SubscriptionNotFound() : await SubscriptionViewAsync(quote, subscription, cancellationToken);
    }

    /// <summary>"Salvar condições" (CA 3): só no rascunho e na versão aberta; a mensalidade vira o preço da linha.</summary>
    public async Task<Result<QuoteSubscriptionView>> SaveSubscriptionAsync(Guid id, Guid itemId, QuoteSubscriptionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        // CA 12: ninguém muda o orçamento sem quotes.edit (a rota já exige subscriptions.edit).
        if (!await permissions.HasPermissionAsync("quotes", "edit", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Para salvar as condições, você precisa poder editar o orçamento.");
        }

        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        var subscription = await db.QuoteSubscriptions.FirstOrDefaultAsync(s => s.QuoteId == id && s.QuoteItemId == itemId, cancellationToken);
        var item = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == id, cancellationToken);
        if (subscription is null || item is null)
        {
            return SubscriptionNotFound();
        }

        var terms = input.Terms.Normalized();
        var (hasProject, kind, stages) = await SubscriptionContextAsync(id, cancellationToken);
        if (terms.Validate(BusinessTime.Today(clock), hasProject, kind, MilestoneStages.Execution(stages)) is { } violation)
        {
            return Invalid(violation.Field, violation.Message);
        }

        // REC-01g CA 7: quantidade × preço unitário = mensalidade. Com quantidade 1 (o padrão), como antes; com outra, o preço unitário sai da mensalidade
        // informada e a mensalidade é recalculada (2 casas).
        var quantity = item.Quantity > 0 ? item.Quantity : 1m;
        item.UnitPrice = quantity == 1m ? terms.MonthlyAmount : QuotePricing.Money(terms.MonthlyAmount / quantity);
        subscription.Apply(terms with { MonthlyAmount = QuotePricing.Money(item.UnitPrice * quantity) });
        item.PriceOverridden = true;
        await RecalculateAsync(quote, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await SubscriptionViewAsync(quote, subscription, cancellationToken);
    }

    /// <summary>
    /// Linha ligada a item recorrente (CA 2): nasce a assinatura com as condições padrão (mensalidade do Catálogo, senão a digitada), quantidade 1 e preço
    /// fixo; a linha que deixou de ser recorrente perde as condições. Chamado depois de aplicar a linha.
    /// </summary>
    private async Task<Error?> SyncSubscriptionAsync(Quote quote, QuoteItem item, bool recurring, CancellationToken ct)
    {
        var current = await db.QuoteSubscriptions.FirstOrDefaultAsync(s => s.QuoteItemId == item.Id, ct);
        if (!recurring)
        {
            if (current is not null)
            {
                db.QuoteSubscriptions.Remove(current);
            }

            return null;
        }

        if (!plans.Released)
        {
            return Invalid("itemId", "Plano de assinatura: funcionalidade não liberada nessa versão do sistema.");
        }

        // REC-01g CA 7: a linha do plano aceita quantidade (usuários, unidades): a mensalidade é quantidade × preço unitário.
        if (current is null)
        {
            if (!item.PriceOverridden && item.ItemId is { } plan && await plans.CatalogPriceAsync(plan, ct) is { } price)
            {
                item.UnitPrice = QuotePricing.Money(price);
            }

            current = new QuoteSubscription { QuoteId = quote.Id, QuoteItemId = item.Id };
            current.Apply(SubscriptionTerms.Defaults(QuotePricing.Money(item.UnitPrice * item.Quantity), await plans.DefaultDueDayAsync(ct)));
            db.QuoteSubscriptions.Add(current);
        }

        item.PriceOverridden = true;
        current.MonthlyAmount = QuotePricing.Money(item.UnitPrice * item.Quantity);
        return null;
    }

    /// <summary>Ids das linhas de assinatura do orçamento, contando as ainda não gravadas e sem as removidas.</summary>
    private async Task<HashSet<Guid>> SubscriptionLinesAsync(Guid quoteId, CancellationToken ct)
    {
        await db.QuoteSubscriptions.Where(s => s.QuoteId == quoteId).LoadAsync(ct);
        return db.QuoteSubscriptions.Local.Where(s => s.QuoteId == quoteId && db.Entry(s).State != EntityState.Deleted).Select(s => s.QuoteItemId).ToHashSet();
    }

    /// <summary>O orçamento terá projeto (itens além dos planos)? Com o tipo e as etapas de referência, para o início por evento (CA 3).</summary>
    private async Task<(bool HasProject, ExecutionKind Kind, IReadOnlyList<MilestoneStageOption> Stages)> SubscriptionContextAsync(Guid quoteId, CancellationToken ct)
    {
        var lines = await SubscriptionLinesAsync(quoteId, ct);
        var kinds = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId).Select(i => new { i.Id, i.Kind }).ToListAsync(ct);
        var oneTime = kinds.Where(k => !lines.Contains(k.Id)).Select(k => k.Kind).ToList();
        var kind = ExecutionKindRule.For(tenant.Resolved?.HasFeature(BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.ServiceExecutionFeature) == true, oneTime);
        return (oneTime.Count > 0, kind, await milestoneStages.ForQuoteAsync(quoteId, ct));
    }

    private async Task<QuoteSubscriptionView> SubscriptionViewAsync(Quote quote, QuoteSubscription s, CancellationToken ct)
    {
        var plan = await db.QuoteItems.AsNoTracking().Where(i => i.Id == s.QuoteItemId).Select(i => i.Description).FirstAsync(ct);
        var (hasProject, kind, stages) = await SubscriptionContextAsync(quote.Id, ct);
        var terms = s.Terms;
        return new QuoteSubscriptionView(
            s.QuoteItemId, plan, s.MonthlyAmount, s.DueDay, s.StartMode, s.StartDate, s.TriggerEvent, s.TriggerStageCode, s.FidelityMonths, s.FreeMonths, s.FirstMonthMode,
            s.AdjustmentIndex, s.AdjustmentFixedPct, s.EarlyCancelFeePct, s.NoticeDays, SubscriptionTexts.Summary(terms, kind, MilestoneStages.NameOf(stages, s.TriggerStageCode)),
            hasProject, kind, stages, quote.Version);
    }

    /// <summary>Copiar e revisar (COM-01b, COM-02): as condições da linha vão junto.</summary>
    private async Task CopySubscriptionsAsync(Quote target, IReadOnlyDictionary<Guid, QuoteItem> copies, CancellationToken ct)
    {
        var sources = copies.Keys.ToList();
        foreach (var s in await db.QuoteSubscriptions.AsNoTracking().Where(x => sources.Contains(x.QuoteItemId)).ToListAsync(ct))
        {
            var copy = new QuoteSubscription { QuoteId = target.Id, QuoteItemId = copies[s.QuoteItemId].Id };
            copy.Apply(s.Terms);
            db.QuoteSubscriptions.Add(copy);
        }
    }

    private static Error SubscriptionNotFound() => Error.NotFound("quote_subscription_not_found", "Plano de assinatura não encontrado neste orçamento.");
}
