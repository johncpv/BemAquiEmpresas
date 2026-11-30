using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>Componente na seção "Kit" do produto: disponível só com <c>inventory.view</c>; custo médio só com <c>catalog.view_cost</c> (ausentes sem elas).</summary>
public sealed record KitComponentView(
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string UnitCode,
    bool Stock,
    decimal Quantity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Available,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCost);

/// <summary>
/// Seção "Kit" do produto (CAT-09): se é kit, os componentes, o disponível do kit e o componente que limita (com <c>inventory.view</c>), o custo do
/// kit (com <c>catalog.view_cost</c>), a versão do produto e, quando o produto não pode virar kit, o motivo.
/// </summary>
public sealed record KitView(
    Guid ProductId,
    bool IsKit,
    IReadOnlyList<KitComponentView> Components,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Available,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LimitingItemName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Cost,
    string? CannotBeKitReason,
    uint Version);

public sealed record KitComponentInput(Guid ItemId, decimal Quantity);

/// <summary>Gravar a seção "Kit": ligado com 1 a 30 componentes, ou desligado (sem componentes); <c>Version</c> é a do produto.</summary>
public sealed record KitInput(bool IsKit, [property: MaxLength(KitRules.MaxComponents)] IReadOnlyList<KitComponentInput>? Components, uint Version);

/// <summary>
/// Kit do produto (CAT-09): ler e gravar a composição, com as regras (sem grade, sem peso, sem lote ou série, sem kit dentro de kit, item sem estoque
/// próprio). A marca no item do Estoque vai pelo <see cref="IItemRegistration.SetKitAsync"/> na mesma transação; o feed do caixa recarrega pelo
/// <see cref="ProductChanged"/>.
/// </summary>
public sealed class KitService(
    ICatalogDb db, IItems items, IItemCosts costs, KitsContract kits, IItemRegistration registration, IPermissionChecker permissions, IEventPublisher events, TimeProvider clock,
    IEnumerable<IKitOpenOrders> openOrders)
{
    /// <summary>Teto do corpo do <c>PUT …/kit</c> (revisão B6): 30 componentes cabem com folga em 16 KB.</summary>
    public const long MaxBodyBytes = 16 * 1024;

    public async Task<Result<KitView>> GetAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, cancellationToken);
        return product is null ? NotFound() : await ViewAsync(product, cancellationToken);
    }

    public async Task<Result<KitView>> SaveAsync(Guid productId, KitInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, cancellationToken);
        if (product is null)
        {
            return NotFound();
        }

        db.Entry(product).Property(p => p.Version).OriginalValue = input.Version;
        var components = input.IsKit ? input.Components ?? [] : [];
        if (!input.IsKit && !product.IsKit)
        {
            return await ViewAsync(product, cancellationToken);
        }

        // Tudo numa transação (revisão M1): a primeira conferência dá a mensagem certa sem travar nada; a segunda, sob a trava, pega outra gravação.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (input.IsKit && await CheckAsync(product, components, cancellationToken) is { } early)
        {
            return early;
        }

        var marked = await registration.SetKitAsync(product.ItemId, input.IsKit, components.Select(c => c.ItemId).ToList(), cancellationToken);
        if (marked.IsFailure)
        {
            return marked.Error!;
        }

        // Sob a trava do item e dos componentes: outro kit gravado no meio (este item virou componente, um componente virou kit) aparece aqui (B2).
        var late = input.IsKit ? await CheckAsync(product, components, cancellationToken) : null;
        // Revisão M3: o pedido reservou os componentes pela composição atual e a venda dele baixa por ela; trocar agora deixaria reserva e baixa diferentes.
        if (late is null && product.IsKit && await HasOpenOrdersAsync(product.ItemId, cancellationToken))
        {
            late = Error.Conflict("kit_has_open_orders",
                "Há pedidos abertos com este kit; conclua ou cancele esses pedidos antes de mudar a composição ou desligar o kit.");
        }

        if (late is not null)
        {
            // Nada foi salvo; a marca do item volta no contexto para nenhuma gravação posterior do pedido levá-la.
            await registration.SetKitAsync(product.ItemId, product.IsKit, [], cancellationToken);
            return late;
        }

        db.KitComponents.RemoveRange(await db.KitComponents.Where(k => k.ProductId == product.Id).ToListAsync(cancellationToken));
        var now = clock.GetUtcNow();
        db.KitComponents.AddRange(components.Select((c, i) =>
            new KitComponent { ProductId = product.Id, ItemId = c.ItemId, Quantity = c.Quantity, SortOrder = i + 1, CreatedAt = now }));
        product.IsKit = input.IsKit;
        // A versão do produto sobe sempre (a composição é parte do produto): duas gravações sobre a mesma versão dão 409.
        db.Entry(product).Property(p => p.IsKit).IsModified = true;
        events.Publish(new ProductChanged(product.Id));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        var saved = await db.Products.AsNoTracking().FirstAsync(p => p.Id == product.Id, cancellationToken);
        return await ViewAsync(saved, cancellationToken);
    }

    private async Task<Error?> CheckAsync(Product product, IReadOnlyList<KitComponentInput> components, CancellationToken ct) =>
        await ReasonAsync(product, ct) is { } reason ? Invalid("isKit", reason) : await ValidateAsync(product, components, ct);

    private async Task<bool> HasOpenOrdersAsync(Guid kitItemId, CancellationToken ct)
    {
        foreach (var orders in openOrders)
        {
            if (await orders.HasActiveReservationsAsync(kitItemId, ct))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Itens que podem ser componentes (CA 2), para o editor: ativos, sem lote nem série e que não são item de kit (Serviço entra). Até 20.
    /// </summary>
    public async Task<IReadOnlyList<ItemChoice>> ComponentChoicesAsync(string? q, CancellationToken cancellationToken = default)
    {
        var found = (await items.SearchAsync(null, q, 40, cancellationToken)).Where(i => !i.TracksLot && !i.TracksSerial).ToList();
        var ids = found.Select(i => i.Id).ToList();
        var kitItems = await db.Products.Where(p => p.IsKit && ids.Contains(p.ItemId)).Select(p => p.ItemId).ToListAsync(cancellationToken);
        return found.Where(i => !kitItems.Contains(i.Id)).Take(20).Select(i => new ItemChoice(i.Id, i.Code, i.Name, i.UnitCode, i.Ncm, i.Type.ToString())).ToList();
    }

    /// <summary>Por que o produto não pode ser kit (CA 1); nulo quando pode.</summary>
    private async Task<string?> ReasonAsync(Product product, CancellationToken ct)
    {
        if (product.VariantOfProductId is not null || product.HasVariants)
        {
            return "Produto com grade não pode ser kit.";
        }

        if (product.IsWeighable)
        {
            return "Produto vendido por peso não pode ser kit.";
        }

        var found = await items.FindAsync([product.ItemId], ct);
        var item = found.Count == 0 ? null : found[0];
        if (item is null || item.Type == ItemType.Service || item.TracksLot || item.TracksSerial)
        {
            return "O item deste produto é serviço ou controla lote ou série: kit precisa de um item de estoque simples.";
        }

        return await db.KitComponents.AnyAsync(k => k.ItemId == product.ItemId && db.Products.Any(p => p.Id == k.ProductId && p.IsKit && p.Id != product.Id), ct)
            ? "Este produto é componente de outro kit, e kit dentro de kit não é permitido."
            : null;
    }

    private async Task<Error?> ValidateAsync(Product product, IReadOnlyList<KitComponentInput> components, CancellationToken ct)
    {
        if (components.Count is 0 or > KitRules.MaxComponents)
        {
            return Invalid("components", $"O kit precisa de 1 a {KitRules.MaxComponents} componentes.");
        }

        for (var i = 0; i < components.Count; i++)
        {
            if (!KitRules.IsValidQuantity(components[i].Quantity))
            {
                return Invalid($"components[{i}].quantity", "Informe a quantidade por kit, maior que zero, com até 4 casas.");
            }

            if (components[i].ItemId == product.ItemId)
            {
                return Invalid($"components[{i}].itemId", "O kit não pode ser componente dele mesmo.");
            }
        }

        if (components.Select(c => c.ItemId).Distinct().Count() != components.Count)
        {
            return Invalid("components", "O mesmo item foi informado duas vezes. Some as quantidades numa linha só.");
        }

        var ids = components.Select(c => c.ItemId).ToList();
        var found = (await items.FindAsync(ids, ct)).ToDictionary(i => i.Id);
        var kitItems = (await db.Products.Where(p => p.IsKit && ids.Contains(p.ItemId) && p.Id != product.Id).Select(p => p.ItemId).ToListAsync(ct)).ToHashSet();
        for (var i = 0; i < components.Count; i++)
        {
            var field = $"components[{i}].itemId";
            if (found.GetValueOrDefault(components[i].ItemId) is not { IsActive: true, IsDeleted: false } item)
            {
                return Invalid(field, InvalidComponent);
            }

            if (item.TracksLot || item.TracksSerial)
            {
                return Invalid(field, InvalidComponent);
            }

            if (kitItems.Contains(item.Id))
            {
                return Invalid(field, InvalidComponent);
            }
        }

        return found.Values.Any(i => i.Type != ItemType.Service)
            ? null
            : Invalid("components", "O kit precisa de ao menos um componente de estoque (serviço sozinho não forma kit).");
    }

    private async Task<KitView> ViewAsync(Product product, CancellationToken ct)
    {
        var withCost = await permissions.HasPermissionAsync(ProductService.Module, "view_cost", ct);
        var withStock = await permissions.HasPermissionAsync("inventory", "view", ct);
        var reason = product.IsKit ? null : await ReasonAsync(product, ct);
        if (!product.IsKit || !(await kits.ForItemsAsync([product.ItemId], ct)).TryGetValue(product.ItemId, out var kit))
        {
            return new KitView(product.Id, false, [], null, null, null, reason, product.Version);
        }

        var ids = kit.Components.Select(c => c.ItemId).ToList();
        var found = (await items.FindAsync(ids, ct)).ToDictionary(i => i.Id);
        var averages = withCost ? await costs.AverageCostsAsync(ids, ct) : null;
        KitAvailability? availability = null;
        Dictionary<Guid, decimal>? perItem = null;
        if (withStock)
        {
            availability = (await kits.AvailableAsync([kit], null, ct)).GetValueOrDefault(kit.ItemId);
            perItem = await ComponentAvailableAsync(ids, ct);
        }

        var views = kit.Components.Select(c =>
        {
            var item = found.GetValueOrDefault(c.ItemId);
            return new KitComponentView(c.ItemId, item?.Code ?? string.Empty, item?.Name ?? string.Empty, item?.UnitCode ?? string.Empty, c.Stock, c.Quantity,
                perItem is null || !c.Stock ? null : perItem.GetValueOrDefault(c.ItemId), averages is null ? null : averages.GetValueOrDefault(c.ItemId));
        }).ToList();
        decimal? cost = averages is null ? null : Math.Round(kit.Components.Sum(c => c.Quantity * averages.GetValueOrDefault(c.ItemId)), 6, MidpointRounding.AwayFromZero);
        var limiting = availability?.LimitingItemId is { } limitingId ? found.GetValueOrDefault(limitingId)?.Name : null;
        return new KitView(product.Id, true, views, availability?.Available, limiting, cost, null, product.Version);
    }

    private async Task<Dictionary<Guid, decimal>> ComponentAvailableAsync(List<Guid> ids, CancellationToken ct) =>
        (await kits.BalancesAsync(ids, null, ct)).GroupBy(a => a.ItemId).ToDictionary(g => g.Key, g => g.Sum(a => a.Available));

    /// <summary>Revisão B4: uma mensagem só para o componente recusado (não encontrado, inativo, com lote ou série, ou kit), sem o nome do item.</summary>
    private const string InvalidComponent = "Componente inválido para kit.";

    private static Error Invalid(string field, string message) =>
        Error.Validation("validation", message, new Dictionary<string, string[]> { [field] = [message] });

    private static Error NotFound() => Error.NotFound("product_not_found", "Produto não encontrado.");
}

/// <summary>
/// <see cref="IKits"/> (CAT-09): composição por item do kit, kits que usam um componente e o disponível derivado. Uma consulta da composição e
/// uma de saldos por chamada, para a lista toda.
/// </summary>
public sealed class KitsContract(ICatalogDb db, IItems items, IStockBalances balances) : IKits
{
    public async Task<IReadOnlyDictionary<Guid, KitComposition>> ForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
        {
            return new Dictionary<Guid, KitComposition>();
        }

        var ids = itemIds.Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => p.IsKit && ids.Contains(p.ItemId)).Select(p => new { p.Id, p.ItemId, p.SaleName }).ToListAsync(cancellationToken);
        var built = await BuildAsync(products.Select(p => (p.Id, p.ItemId, p.SaleName)).ToList(), cancellationToken);
        return built.ToDictionary(k => k.ItemId);
    }

    public async Task<IReadOnlyList<KitComposition>> UsingComponentsAsync(IReadOnlyCollection<Guid> componentItemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(componentItemIds);
        if (componentItemIds.Count == 0)
        {
            return [];
        }

        var ids = componentItemIds.Distinct().ToList();
        var productIds = db.KitComponents.AsNoTracking().Where(k => ids.Contains(k.ItemId)).Select(k => k.ProductId);
        var products = await db.Products.AsNoTracking().Where(p => p.IsKit && productIds.Contains(p.Id)).Select(p => new { p.Id, p.ItemId, p.SaleName }).ToListAsync(cancellationToken);
        return await BuildAsync(products.Select(p => (p.Id, p.ItemId, p.SaleName)).ToList(), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, KitAvailability>> AvailableAsync(
        IReadOnlyCollection<KitComposition> kits, Guid? locationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kits);
        var result = new Dictionary<Guid, KitAvailability>();
        if (kits.Count == 0)
        {
            return result;
        }

        var ids = kits.SelectMany(k => k.Components).Where(c => c.Stock).Select(c => c.ItemId).Distinct().ToList();
        var rows = await BalancesAsync(ids, locationId, cancellationToken);
        var byLocation = rows.GroupBy(r => r.LocationId).Select(g => g.GroupBy(r => r.ItemId).ToDictionary(x => x.Key, x => x.Sum(r => r.Available))).ToList();
        foreach (var kit in kits)
        {
            // Sem local: soma por local (componentes em locais diferentes não montam o mesmo kit).
            KitAvailability? best = null;
            decimal total = 0m;
            foreach (var location in byLocation)
            {
                var here = KitStock.Available(kit.Components, id => location.GetValueOrDefault(id));
                total += here.Available;
                best ??= here;
            }

            var limiting = KitStock.Available(kit.Components, id => byLocation.Sum(l => l.GetValueOrDefault(id))).LimitingItemId;
            result[kit.ItemId] = new KitAvailability(total, limiting ?? best?.LimitingItemId);
        }

        return result;
    }

    /// <summary>Saldos dos itens (uma consulta); lista vazia sem item.</summary>
    public async Task<IReadOnlyList<StockAvailability>> BalancesAsync(IReadOnlyCollection<Guid> itemIds, Guid? locationId, CancellationToken cancellationToken) =>
        itemIds.Count == 0 ? [] : await balances.GetAsync(itemIds, locationId, cancellationToken);

    private async Task<List<KitComposition>> BuildAsync(List<(Guid ProductId, Guid ItemId, string Name)> products, CancellationToken ct)
    {
        if (products.Count == 0)
        {
            return [];
        }

        var productIds = products.Select(p => p.ProductId).ToList();
        var components = await db.KitComponents.AsNoTracking().Where(k => productIds.Contains(k.ProductId)).OrderBy(k => k.SortOrder).ToListAsync(ct);
        var types = (await items.FindAsync(components.Select(c => c.ItemId).Distinct().ToList(), ct)).ToDictionary(i => i.Id, i => i.Type);
        return products.Select(p => new KitComposition(p.ProductId, p.ItemId, p.Name, components.Where(c => c.ProductId == p.ProductId)
            .Select(c => new KitComponentInfo(c.ItemId, c.Quantity, types.GetValueOrDefault(c.ItemId, ItemType.Merchandise) != ItemType.Service)).ToList())).ToList();
    }
}
