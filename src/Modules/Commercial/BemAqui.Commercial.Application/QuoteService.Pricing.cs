using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class QuoteService
{
    /// <summary>Origens de custo que acompanham a fonte: "Atualizar custos" olha o material com uma delas (PRC-03 CA 7).</summary>
    internal static readonly string[] LiveMaterialSources = ["AverageCost", "LastPurchase", "Sheet"];

    private const string FixedSource = "Fixed";

    /// <summary>
    /// Escolhido o item, copia a ficha (PRC-03 CA 2 a 5): composição (snapshot com o custo vivo do momento), % e despesas efetivos e o preço (digitado,
    /// tabela padrão ou sugerido). Sem política (contrato nulo), nada muda: a linha nasce como antes (CA 1).
    /// </summary>
    private async Task<Error?> CopySheetAsync(Quote quote, QuoteItem item, decimal? typedPrice, CancellationToken ct)
    {
        if (item.ItemId is not { } itemId || await pricingSource.ForItemAsync(itemId, ct) is not { } sheet)
        {
            return null;
        }

        var lines = sheet.Lines.Select(l =>
        {
            var quantity = Math.Round(l.Quantity, 4, MidpointRounding.AwayFromZero);
            var unit = Math.Round(l.UnitCost ?? 0m, 6, MidpointRounding.AwayFromZero);
            return new QuoteItemCost
            {
                QuoteItemId = item.Id, CostType = l.CostType, Description = l.Description, ItemId = l.CostType == CostType.Material ? l.ItemId : null,
                WorkCenterId = l.CostType == CostType.Labor ? l.WorkCenterId : null, PositionId = l.CostType == CostType.Labor ? l.PositionId : null,
                PartyId = l.CostType == CostType.Installation ? l.PartyId : null, Quantity = quantity, UnitCost = unit, Total = QuotePricing.LineTotal(quantity, unit),
                CostSource = l.Source,
            };
        }).ToList();
        db.QuoteItemCosts.AddRange(lines);
        item.UnitCost = lines.Sum(l => l.Total);
        item.CostSheetRevision = sheet.SheetRevision;
        item.CostOrigin = sheet.SheetRevision is not null ? QuoteCostOrigin.CostSheet : lines.Count > 0 ? QuoteCostOrigin.OwnItem : null;
        item.TaxPct = sheet.TaxPct;
        item.CommissionPct = sheet.CommissionPct;
        item.ExpensesPct = sheet.ExpensesPct;
        // O % da ficha está no modo da política; o orçamento guarda o modo de quando nasceu (CA 4).
        item.Pct = sheet.Pct is { } pct ? QuotePricing.ConvertPct(pct, sheet.Mode, QuotePricing.Of(quote.PricingMode), sheet.VariablePct) : null;

        // CAT-03a CA 8: o resolvedor (promoção > cliente > Venda direta > padrão); sem tabela nova, a padrão de antes.
        var resolved = await pricingSource.ListPriceAsync(itemId, quote.PartyId == Guid.Empty ? null : quote.PartyId, ct);
        if (typedPrice is { } typed)
        {
            item.UnitPrice = QuotePricing.Money(typed);
            item.PriceOverridden = true;
            item.PriceSource = item.UnitPrice == resolved?.Price ? QuotePriceSource.PriceList : QuotePriceSource.Manual;
            StampList(item, item.PriceSource == QuotePriceSource.PriceList ? resolved : null);
            return null;
        }

        if (resolved is { } list)
        {
            // A tabela vence a ficha (CA 5) e não acompanha o custo, como o preço digitado.
            item.UnitPrice = list.Price;
            item.PriceOverridden = true;
            item.PriceSource = QuotePriceSource.PriceList;
            StampList(item, list);
            return null;
        }

        item.PriceSource = QuotePriceSource.Suggested;
        item.PriceOverridden = false;
        if (sheet.ReferenceCost is null)
        {
            // Linha sem custo: nunca um sugerido baixo por faltar custo (PRC-02 decisão 1).
            item.UnitPrice = 0m;
            return null;
        }

        return item.Pct is null && await commercialParameters.DefaultPricingPctAsync(ct) is null ? null : await SuggestAsync(quote, item, item.Pct, ct);
    }

    /// <summary>A tabela de onde veio o preço (CAT-03a CA 8): id, versão e nome (nulo na padrão, para o chip continuar "Da tabela").</summary>
    private static void StampList(QuoteItem item, BemAqui.Catalog.Contracts.ResolvedPrice? resolved)
    {
        item.PriceListId = resolved?.PriceListId;
        item.PriceListVersion = resolved?.PriceListVersion;
        item.PriceListName = resolved is { IsDefaultList: false } ? resolved.PriceListName : null;
    }

    /// <summary>
    /// Despesas % na composição (PRC-03 CA 4): nulas mantêm as atuais, 0 = nenhuma; 0 a 99,99 com até 4 casas. Grava nulo no 0 para a linha sem despesas
    /// ficar como antes.
    /// </summary>
    private static Error? ApplyExpenses(QuoteItem item, QuoteCostsInput input)
    {
        foreach (var (field, value) in new[] { ("taxPct", input.TaxPct), ("commissionPct", input.CommissionPct), ("expensesPct", input.ExpensesPct) })
        {
            if (value is { } v && (v < 0m || v >= 100m || decimal.Round(v, 4) != v))
            {
                return Invalid(field, "Informe um percentual de 0% a 99,99%.");
            }
        }

        static decimal? Keep(decimal? input, decimal? current) => input is { } v ? (v == 0m ? null : v) : current;
        item.TaxPct = Keep(input.TaxPct, item.TaxPct);
        item.CommissionPct = Keep(input.CommissionPct, item.CommissionPct);
        item.ExpensesPct = Keep(input.ExpensesPct, item.ExpensesPct);
        return QuotePricing.Variable(item.TaxPct, item.CommissionPct, item.ExpensesPct) >= 100m ? Invalid("taxPct", "A soma das despesas precisa ficar abaixo de 100%.") : null;
    }

    /// <summary>
    /// Origem do custo ao salvar a composição: a linha que volta igual (natureza, item, cargo e custo) mantém a de antes; o resto é digitado (nula).
    /// </summary>
    private static void KeepCostSources(IReadOnlyList<QuoteItemCost> previous, IEnumerable<QuoteItemCost> lines)
    {
        var pool = previous.Where(p => p.CostSource is not null).ToList();
        foreach (var line in lines)
        {
            var match = pool.FirstOrDefault(p => p.CostType == line.CostType && p.ItemId == line.ItemId && p.PositionId == line.PositionId && p.UnitCost == line.UnitCost);
            if (match is not null)
            {
                line.CostSource = match.CostSource;
                pool.Remove(match);
            }
        }
    }

    /// <summary>
    /// Material com custo vivo cujo custo atual mudou (PRC-03 CA 7): só com a política configurada (o contrato devolve vazio sem ela); custo atual
    /// ausente não zera a linha.
    /// </summary>
    private async Task<List<CostRefreshLine>> MaterialChangesAsync(IReadOnlyList<QuoteItem> quoteItems, CancellationToken ct)
    {
        var ids = quoteItems.Select(i => i.Id).ToList();
        var material = await db.QuoteItemCosts.AsNoTracking()
            .Where(c => ids.Contains(c.QuoteItemId) && c.CostType == CostType.Material && c.ItemId != null && c.CostSource != null && LiveMaterialSources.Contains(c.CostSource))
            .ToListAsync(ct);
        if (material.Count == 0)
        {
            return [];
        }

        var live = (await pricingSource.LiveUnitCostsAsync(material.Select(m => m.ItemId!.Value).Distinct().ToList(), ct)).ToDictionary(l => l.ItemId);
        var names = (await items.FindAsync(material.Select(m => m.ItemId!.Value).Distinct().ToList(), ct)).ToDictionary(i => i.Id, i => i.Name);
        var changes = new List<CostRefreshLine>();
        foreach (var line in material)
        {
            if (live.GetValueOrDefault(line.ItemId!.Value)?.UnitCost is not { } cost)
            {
                continue;
            }

            var current = Math.Round(cost, 6, MidpointRounding.AwayFromZero);
            if (current != line.UnitCost)
            {
                var item = quoteItems.Single(i => i.Id == line.QuoteItemId);
                changes.Add(new CostRefreshLine(item.Id, item.Description, line.Id, null, line.Quantity, line.UnitCost, current, line.Total, QuotePricing.LineTotal(line.Quantity, current),
                    CostType.Material, names.GetValueOrDefault(line.ItemId!.Value)));
            }
        }

        return changes;
    }

    /// <summary>Despesas do orçamento em R$ (PRC-03 CA 8 e 11): Σ preço × quantidade × despesas %, 2 casas.</summary>
    internal static decimal ExpensesOf(IEnumerable<QuoteItem> quoteItems) =>
        QuotePricing.Money(quoteItems.Sum(i => i.UnitPrice * i.Quantity * QuotePricing.Variable(i.TaxPct, i.CommissionPct, i.ExpensesPct) / 100m));
}
