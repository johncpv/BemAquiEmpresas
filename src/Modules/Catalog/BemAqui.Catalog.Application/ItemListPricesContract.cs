using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// <see cref="IItemListPrices"/> (PRC-05): o preço efetivo na tabela padrão (o mesmo do <see cref="PriceListPrices"/>) e a gravação em lote pelo
/// <see cref="PriceService"/> (versão, histórico, evento), conferindo o preço que a pessoa viu sob a trava da tabela. Com usuário no escopo, a
/// gravação confere <c>catalog.edit_price</c> aqui também (defesa em profundidade, revisão de segurança M5).
/// </summary>
public sealed class ItemListPricesContract(
    ICatalogDb db, PriceListPrices listPrices, PriceService prices, BemAqui.BuildingBlocks.Authorization.IPermissionChecker permissions,
    BemAqui.BuildingBlocks.Identity.ICurrentUser currentUser) : IItemListPrices
{
    public async Task<IReadOnlyDictionary<Guid, ItemListPrice>> DefaultListPricesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var result = new Dictionary<Guid, ItemListPrice>();
        var ids = itemIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return result;
        }

        var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.SeedKey == PriceList.DefaultSeedKey, cancellationToken);
        if (list is null)
        {
            return result;
        }

        var products = (await db.Products.AsNoTracking().Where(p => ids.Contains(p.ItemId) && p.IsActive && !p.HasVariants)
                .Select(p => new { p.Id, p.ItemId, p.SaleName, p.CreatedAt }).ToListAsync(cancellationToken))
            .GroupBy(p => p.ItemId).Select(g => g.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).First()).ToList();
        var effective = await listPrices.ForAsync([list], products.Select(p => p.Id).ToList(), cancellationToken);
        foreach (var p in products)
        {
            result[p.ItemId] = new ItemListPrice(
                p.ItemId, p.Id, p.SaleName, list.Id, list.Name, effective.TryGetValue((list.Id, p.Id), out var price) ? price : null);
        }

        return result;
    }

    public async Task<Result<IReadOnlyList<Guid>>> ApplyToDefaultAsync(IReadOnlyList<ListPriceUpdate> updates, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updates);
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("ApplyToDefaultAsync exige a transação de quem chama.");
        }

        if (currentUser.UserId is not null && !await permissions.HasPermissionAsync("catalog", "edit_price", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Alterar preço exige a permissão de alterar preço no Catálogo. Fale com o administrador.");
        }

        if (updates.Count == 0)
        {
            return Result<IReadOnlyList<Guid>>.Success([]);
        }

        if (updates.Any(u => !ProductRules.IsValidPrice(u.NewPrice)) || updates.Select(u => u.ProductId).Distinct().Count() != updates.Count)
        {
            return Error.Validation("validation", "Preço inválido ou produto repetido no lote.");
        }

        var defaultId = await db.PriceLists.AsNoTracking().Where(l => l.SeedKey == PriceList.DefaultSeedKey).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(cancellationToken);
        if (defaultId is not { } listId)
        {
            return Error.Validation("no_list_price", "A tabela de preço padrão ainda não existe.");
        }

        // A mesma trava do PriceService: a conferência e a gravação veem a mesma tabela.
        var list = await db.PriceLists.FromSql($"SELECT * FROM catalog_products.price_lists WHERE id = {listId} FOR UPDATE").FirstOrDefaultAsync(cancellationToken);
        if (list is null || !list.IsActive)
        {
            return Error.Validation("validation", "A tabela de preço padrão está inativa.");
        }

        await db.Entry(list).ReloadAsync(cancellationToken);
        var productIds = updates.Select(u => u.ProductId).ToList();
        var current = await listPrices.ForAsync([list], productIds, cancellationToken);
        var changed = updates.Where(u => (current.TryGetValue((list.Id, u.ProductId), out var price) ? price : (decimal?)null) != u.ExpectedPrice)
            .Select(u => u.ProductId).ToList();
        if (changed.Count > 0)
        {
            return Result<IReadOnlyList<Guid>>.Success(changed);
        }

        var applied = await prices.ApplyManyAsync(
            updates.ToDictionary(u => u.ProductId, u => u.NewPrice), list.Id, onlyIfChanged: true, asException: null, bulk: updates.Count > 1, cancellationToken);
        return applied.IsFailure ? applied.Error! : Result<IReadOnlyList<Guid>>.Success([]);
    }
}
