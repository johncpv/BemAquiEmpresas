using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Catalog.Domain;
using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// Formação de preço no produto (CAT-08): a ficha do item ligado vem só do contrato <see cref="IItemPricing"/> (ADR 0006) e o Catálogo compara
/// com o preço da tabela escolhida. "Aplicar sugerido" recalcula no servidor e grava pelo <see cref="PriceService"/> (versão, histórico e
/// <c>PriceChanged</c>), só se o sugerido for o mesmo que a pessoa viu. Tudo exige <c>pricing.view</c> (custo e margem são da Precificação, §9);
/// sem política, 409 e nada muda (Konebras e PDV seguem como antes).
/// </summary>
public sealed class ProductPricingService(ICatalogDb db, CatalogDefaults defaults, PriceService prices, PriceListPrices listPrices, IItemPricing pricing, IPricingPolicy policy, IPermissionChecker permissions)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Prévia (CA 2 a 4): preço na tabela, custo de referência, sugerido, mínimo, margem atual e com o sugerido.</summary>
    public async Task<Result<ProductPriceSuggestionView>> SuggestionAsync(Guid productId, Guid? priceListId, CancellationToken cancellationToken = default)
    {
        var context = await ContextAsync(productId, priceListId, cancellationToken);
        if (context.IsFailure)
        {
            return context.Error!;
        }

        var (product, list) = context.Value!;
        var result = await pricing.ResultForItemAsync(product.ItemId, cancellationToken);
        // CAT-03a: o preço efetivo da tabela (na derivada, o da base com a regra).
        var current = (await listPrices.ForAsync([list], [product.Id], cancellationToken)).TryGetValue((list.Id, product.Id), out var effective) ? effective : (decimal?)null;
        var variable = result?.VariablePct ?? 0m;
        return new ProductPriceSuggestionView(
            product.Id, product.ItemId, list.Id, list.Name, list.Version, current, result?.SheetRevision, result?.ReferenceCost, result?.SuggestedPrice, result?.MinimumPrice,
            PriceSuggestionRules.MarginOf(current, result?.ReferenceCost, variable), result?.SuggestedMarginPct, variable,
            PriceSuggestionRules.ToneOf(current, result?.ReferenceCost, result?.SuggestedPrice, result?.MinimumPrice));
    }

    /// <summary>"Aplicar sugerido" (CA 5 e 6): grava o sugerido na tabela, se for o mesmo da prévia; preço igual não gera versão nova.</summary>
    public async Task<Result> ApplySuggestedAsync(Guid productId, ApplySuggestedInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = await ContextAsync(productId, input.PriceListId, cancellationToken);
        if (context.IsFailure)
        {
            return context.Error!;
        }

        var (product, list) = context.Value!;
        var suggested = (await pricing.ResultForItemAsync(product.ItemId, cancellationToken))?.SuggestedPrice;
        if (suggested is not { } price || price <= 0m)
        {
            return Error.Validation("no_suggested_price", "Sem preço sugerido: complete a ficha de custo do item.",
                new Dictionary<string, string[]> { ["expectedPrice"] = ["Sem preço sugerido: complete a ficha de custo do item."] });
        }

        if (price != input.ExpectedPrice)
        {
            return Error.Conflict("suggested_price_changed", $"O preço sugerido mudou para R$ {price.ToString("N2", PtBr)}. Confira a prévia e aplique de novo.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var applied = await prices.ApplyAsync([product.Id], price, list.Id, onlyIfChanged: true, cancellationToken);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return Result.Success();
    }

    /// <summary>Permissão → política → produto → tabela, nessa ordem: sem <c>pricing.view</c>, nem se sabe se o produto existe.</summary>
    private async Task<Result<(Product Product, PriceList List)>> ContextAsync(Guid productId, Guid? priceListId, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync("pricing", "view", ct))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Ver custo e margem exige a permissão de ver a Precificação. Fale com o administrador.");
        }

        if (await policy.CurrentAsync(ct) is null)
        {
            return Error.Conflict("pricing_not_configured", "Configure a política de preço antes.");
        }

        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null)
        {
            return Error.NotFound("product_not_found", "Produto não encontrado.");
        }

        var list = priceListId is { } id
            ? await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct)
            : await defaults.DefaultPriceListAsync(ct);
        if (list is null || !list.IsActive)
        {
            return Error.Validation("validation", "Escolha uma tabela de preço ativa.", new Dictionary<string, string[]> { ["priceListId"] = ["Escolha uma tabela de preço ativa."] });
        }

        return (product, list);
    }
}
