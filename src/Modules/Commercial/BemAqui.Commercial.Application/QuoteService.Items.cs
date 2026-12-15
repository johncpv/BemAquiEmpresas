using BemAqui.Commercial.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class QuoteService
{
    private const int MaxItems = 200;

    /// <summary>Adicionar item (CA 7): nasce com custo zero e composição vazia.</summary>
    public async Task<Result<QuoteDetail>> AddItemAsync(Guid id, QuoteItemInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        var check = await CheckItemAsync(input, null, cancellationToken);
        if (check.Error is { } error)
        {
            return error;
        }

        var count = await db.QuoteItems.CountAsync(i => i.QuoteId == quote.Id, cancellationToken);
        if (count >= MaxItems)
        {
            return Invalid("items", $"O orçamento aceita até {MaxItems} itens.");
        }

        var sequence = count == 0 ? 1 : await db.QuoteItems.Where(i => i.QuoteId == quote.Id).MaxAsync(i => i.Sequence, cancellationToken) + 1;
        var item = new QuoteItem { QuoteId = quote.Id, Sequence = sequence };
        Apply(item, input with { Kind = check.Kind });
        db.QuoteItems.Add(item);
        // PRC-03: a ficha é copiada só para item comum; REC-01a: a assinatura fica fora do custo e da margem.
        if (!check.Recurring && await CopySheetAsync(quote, item, input.ResetPrice ? null : input.UnitPrice, cancellationToken) is { } copyError)
        {
            return copyError;
        }

        // REC-01a CA 2: item recorrente vira "Assinatura" com as condições padrão.
        if (await SyncSubscriptionAsync(quote, item, check.Recurring, cancellationToken) is { } planError)
        {
            return planError;
        }

        await RecalculateAsync(quote, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(quote, cancellationToken);
    }

    /// <summary>
    /// Alterar item (CA 3 e 14): quem não vê custo muda descrição, quantidade e preço; preço digitado vale (<c>price_overridden</c>)
    /// até "Voltar ao sugerido".
    /// </summary>
    public async Task<Result<QuoteDetail>> UpdateItemAsync(Guid id, Guid itemId, QuoteItemInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        var item = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
        if (item is null)
        {
            return Error.NotFound("quote_item_not_found", "Item não encontrado neste orçamento.");
        }

        var check = await CheckItemAsync(input, item.ItemId, cancellationToken);
        if (check.Error is { } error)
        {
            return error;
        }

        // CFG-03b B-1: no item configurado, produto e tipo saem do memorial; trocar só pelo "Configurar" (a trava lê a situação na fonte).
        if (item.ConfigurationRootId is not null && (input.ItemId != item.ItemId || check.Kind != item.Kind))
        {
            return Invalid("itemId", ConfiguredProductLockedMessage);
        }

        Apply(item, input with { Kind = check.Kind });
        if (input.ResetPrice || !item.PriceOverridden)
        {
            if (await SuggestAsync(quote, item, item.Pct, cancellationToken) is { } suggestError)
            {
                return suggestError;
            }
        }

        if (await SyncSubscriptionAsync(quote, item, check.Recurring, cancellationToken) is { } planError)
        {
            return planError;
        }

        await RecalculateAsync(quote, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(quote, cancellationToken);
    }

    public async Task<Result<QuoteDetail>> RemoveItemAsync(Guid id, Guid itemId, uint version, CancellationToken cancellationToken = default)
    {
        var editable = await EditableAsync(id, version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        var item = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
        if (item is null)
        {
            return Error.NotFound("quote_item_not_found", "Item não encontrado neste orçamento.");
        }

        db.QuoteItemCosts.RemoveRange(await db.QuoteItemCosts.Where(c => c.QuoteItemId == item.Id).ToListAsync(cancellationToken));
        db.QuoteItems.Remove(item);
        await RecalculateAsync(quote, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        // CFG-03b CA 28: o memorial não validado do item removido é cancelado; o validado fica.
        if (item.ConfigurationRootId is { } root)
        {
            await CancelMemorialAsync(root, item.Id, "Item removido do orçamento", cancellationToken);
        }

        return await DetailAsync(quote, cancellationToken);
    }

    /// <summary>
    /// Valida a linha (CA 7) e o vínculo (PRC-00 CA 5 e 6): o item tem de existir no banco do tenant, ativo e não excluído; o vínculo que a
    /// linha já tinha (<paramref name="linked"/>) é aceito mesmo inativado. Com item, o tipo da linha sai do tipo do item.
    /// </summary>
    private async Task<(Error? Error, QuoteItemKind Kind, bool Recurring)> CheckItemAsync(QuoteItemInput input, Guid? linked, CancellationToken ct)
    {
        if (FieldError(input) is { } error)
        {
            return (error, input.Kind, false);
        }

        if (input.ItemId is not { } itemId)
        {
            return (null, input.Kind, false);
        }

        var found = First(await items.FindAsync([itemId], ct));
        var accepted = found is not null && (found is { IsActive: true, IsDeleted: false } || itemId == linked);
        // REC-01a CA 2: o item recorrente (plano de assinatura, sempre Serviço) faz da linha uma assinatura.
        return accepted ? (null, KindFor(found!.Type), found!.IsRecurring) : (Invalid("itemId", "Escolha um item ativo do estoque."), input.Kind, false);
    }

    /// <summary>PRC-00 CA 3: Serviço → Serviço, Produto acabado → Equipamento, os demais → Produto.</summary>
    internal static QuoteItemKind KindFor(ItemType type) => type switch
    {
        ItemType.Service => QuoteItemKind.Service,
        ItemType.Finished => QuoteItemKind.Equipment,
        _ => QuoteItemKind.Product,
    };

    private static Error? FieldError(QuoteItemInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Description) || input.Description.Trim().Length > 300)
        {
            return Invalid("description", "Informe a descrição, com até 300 caracteres.");
        }

        if (input.Quantity <= 0 || input.Quantity > 1_000_000)
        {
            return Invalid("quantity", "Informe uma quantidade maior que zero.");
        }

        if (input.UnitPrice is < 0)
        {
            return Invalid("unitPrice", "O preço não pode ser negativo.");
        }

        return null;
    }

    private static void Apply(QuoteItem item, QuoteItemInput input)
    {
        item.Kind = input.Kind;
        item.ItemId = input.ItemId;
        item.Description = input.Description.Trim();
        item.Quantity = Math.Round(input.Quantity, 4, MidpointRounding.AwayFromZero);
        if (input.UnitPrice is { } price && !input.ResetPrice)
        {
            var money = QuotePricing.Money(price);
            // PRC-03 CA 6: salvar sem mudar o preço não troca a origem (o preço da tabela continua "Da tabela").
            if (item.PriceSource is not null && !(item.PriceOverridden && item.UnitPrice == money))
            {
                item.PriceSource = QuotePriceSource.Manual;
                item.PriceListId = null;
                item.PriceListVersion = null;
                item.PriceListName = null;
            }

            item.UnitPrice = money;
            item.PriceOverridden = true;
        }
        else if (input.ResetPrice)
        {
            item.PriceOverridden = false;
        }
    }

    /// <summary>Preço sugerido pelo modo do orçamento e pelo % do item (ou o padrão do tenant); margem ≥ 100% é recusada.</summary>
    private async Task<Error?> SuggestAsync(Quote quote, QuoteItem item, decimal? pct, CancellationToken ct)
    {
        var effective = pct ?? await commercialParameters.DefaultPricingPctAsync(ct);
        if (effective is null)
        {
            // Sem % definido: o preço fica como está até o usuário informar (CA 12).
            return item.UnitCost > 0 && !item.PriceOverridden ? Invalid("pct", "Defina o % que a empresa costuma aplicar.") : null;
        }

        // PRC-03: despesas "por dentro" e arredondamento da política só nas linhas com Precificação; sem elas, a fórmula de antes.
        var variable = QuotePricing.Variable(item.TaxPct, item.CommissionPct, item.ExpensesPct);
        var rounding = item.PriceSource is null ? PriceRounding.Cent : await pricingSource.RoundingAsync(ct);
        if (QuotePricing.SuggestedPrice(item.UnitCost, quote.PricingMode, effective.Value, variable, rounding) is not { } price)
        {
            return Invalid("pct", variable > 0 ? "A margem mais as despesas precisa ficar abaixo de 100%." : "A margem precisa ser menor que 100%.");
        }

        item.UnitPrice = price;
        item.PriceOverridden = false;
        if (item.PriceSource is not null)
        {
            item.PriceSource = QuotePriceSource.Suggested;
            item.PriceListId = null;
            item.PriceListVersion = null;
            item.PriceListName = null;
        }

        return null;
    }
}
