using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// Preço na tabela (CA 8): a mudança trava a linha da tabela (<c>SELECT … FOR UPDATE</c>), sobe a versão uma vez por gravação, guarda no
/// histórico o preço anterior, o novo, quem e quando, e publica <see cref="PriceChanged"/> no outbox, tudo na mesma transação. A rota exige
/// <c>catalog.edit_price</c>; quem chama por dentro (criar produto, gerar grade) já conferiu a permissão.
/// </summary>
public sealed class PriceService(ICatalogDb db, CatalogDefaults defaults, PriceListPrices listPrices, ICurrentUser currentUser, IUserDirectory users, IEventPublisher events, TimeProvider clock)
{
    /// <summary>"Alterar preço" (CA 8 e 16): no pai de grade, <c>ApplyToVariants</c> grava o mesmo preço nas variações.</summary>
    public async Task<Result> SetAsync(Guid productId, PriceInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, cancellationToken);
        if (product is null)
        {
            return Error.NotFound("product_not_found", "Produto não encontrado.");
        }

        if (!ProductRules.IsValidPrice(input.Price))
        {
            return Error.Validation("validation", "Informe um preço maior que zero, com até 2 casas.", new Dictionary<string, string[]> { ["price"] = ["Informe um preço maior que zero, com até 2 casas."] });
        }

        await defaults.DefaultPriceListAsync(cancellationToken);
        var ids = new List<Guid> { productId };
        if (input.ApplyToVariants && product.HasVariants)
        {
            ids.AddRange(await db.Products.Where(v => v.VariantOfProductId == productId).Select(v => v.Id).ToListAsync(cancellationToken));
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var applied = await ApplyAsync(ids, input.Price, input.PriceListId, onlyIfChanged: true, cancellationToken);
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
    /// <summary>
    /// Grava o preço dos produtos numa tabela (nula = padrão), dentro da transação aberta por quem chama. Uma versão nova por chamada; produto
    /// com o mesmo preço fica de fora quando <paramref name="onlyIfChanged"/>. Na tabela derivada ou pelo custo, o preço digitado vira exceção
    /// (CAT-03a CA 5); as derivadas desta tabela acompanham (CA 3).
    /// </summary>
    public Task<Result<IReadOnlyList<PriceChange>>> ApplyAsync(
        IReadOnlyCollection<Guid> productIds, decimal price, Guid? priceListId, bool onlyIfChanged = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        return ApplyManyAsync(productIds.Distinct().ToDictionary(id => id, _ => price), priceListId, onlyIfChanged, null, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Grava um preço por produto numa tabela, com uma versão só (CAT-03a: a geração pelo custo). <paramref name="asException"/> nulo = exceção quando
    /// a tabela tem regra (preço digitado); falso = linha gerada pela regra (a geração pelo custo), que nunca sobrescreve produto marcado como exceção.
    /// <paramref name="bulk"/> = reprecificação em massa (A1): o histórico continua por produto, mas sai um <see cref="PriceListRepriced"/> só, em vez
    /// de um <see cref="PriceChanged"/> por produto.
    /// </summary>
    public async Task<Result<IReadOnlyList<PriceChange>>> ApplyManyAsync(
        IReadOnlyDictionary<Guid, decimal> pricesByProduct, Guid? priceListId, bool onlyIfChanged, bool? asException, bool bulk = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pricesByProduct);
        var listId = priceListId ?? (await defaults.DefaultPriceListAsync(cancellationToken)).Id;
        var list = await LockAsync(listId, cancellationToken);
        if (list is null || !list.IsActive)
        {
            return Error.Validation("validation", "Escolha uma tabela de preço ativa.", new Dictionary<string, string[]> { ["priceListId"] = ["Escolha uma tabela de preço ativa."] });
        }

        var productIds = pricesByProduct.Keys.ToList();
        var current = await db.PriceListItems.Where(i => i.PriceListId == list.Id && productIds.Contains(i.ProductId) && i.MinQuantity == 1m)
            .ToDictionaryAsync(i => i.ProductId, cancellationToken);
        var targets = productIds
            .Where(id => asException != false || !current.TryGetValue(id, out var own) || !own.IsException)
            .Where(id => !onlyIfChanged || !current.TryGetValue(id, out var row) || row.Price != pricesByProduct[id]).ToList();
        if (targets.Count == 0)
        {
            return Result<IReadOnlyList<PriceChange>>.Success([]);
        }

        // Na derivada sem linha, o preço anterior é o da regra.
        var derivedBefore = list.RuleKind == PriceRuleKind.BaseList ? await listPrices.ForAsync([list], targets, cancellationToken) : [];
        var exception = asException ?? list.RuleKind != PriceRuleKind.Fixed;
        var now = clock.GetUtcNow();
        var version = list.Bump();
        var changes = new List<PriceChange>();
        var previousRows = new Dictionary<Guid, decimal?>();
        foreach (var productId in targets)
        {
            var price = pricesByProduct[productId];
            decimal? previous;
            if (current.TryGetValue(productId, out var row))
            {
                previous = row.Price;
                previousRows[productId] = row.Price;
                row.Price = price;
                row.IsException = exception;
                row.UpdatedAt = now;
                row.UpdatedBy = currentUser.UserId;
            }
            else
            {
                previous = derivedBefore.TryGetValue((list.Id, productId), out var derived) ? derived : null;
                previousRows[productId] = null;
                db.PriceListItems.Add(new PriceListItem
                {
                    PriceListId = list.Id, ProductId = productId, Price = price, IsException = exception, UpdatedAt = now, UpdatedBy = currentUser.UserId,
                });
            }

            changes.Add(Record(list.Id, productId, previous, price, version, now, bulk)!);
        }

        if (bulk)
        {
            events.Publish(new PriceListRepriced(list.Id, version));
        }

        await CascadeAsync(list, targets, previousRows, p => pricesByProduct[p], now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Result<IReadOnlyList<PriceChange>>.Success(changes);
    }

    /// <summary>
    /// "Tirar da tabela" / "Voltar à regra" (CAT-03a CA 5): remove a linha do produto (na derivada, ele volta ao preço da base), sobe a versão e
    /// registra (histórico quando há preço novo; a remoção fica na auditoria). A padrão não perde produto. Dentro da transação de quem chama.
    /// </summary>
    public async Task<Result> RemoveAsync(Guid priceListId, Guid productId, CancellationToken cancellationToken = default)
    {
        var list = await LockAsync(priceListId, cancellationToken);
        if (list is null)
        {
            return Error.NotFound("price_list_not_found", "Tabela de preço não encontrada.");
        }

        if (list.IsDefault)
        {
            return Error.Validation("default_price_list", "A tabela padrão não perde produto: altere o preço no produto.");
        }

        var row = await db.PriceListItems.FirstOrDefaultAsync(i => i.PriceListId == list.Id && i.ProductId == productId && i.MinQuantity == 1m, cancellationToken);
        if (row is null)
        {
            return Error.NotFound("price_not_found", "O produto não tem preço próprio nesta tabela.");
        }

        var previous = row.Price;
        db.PriceListItems.Remove(row);
        decimal? after = null;
        if (list.RuleKind == PriceRuleKind.BaseList && list.BaseListId is { } baseId)
        {
            var basePrice = await db.PriceListItems.AsNoTracking().Where(i => i.PriceListId == baseId && i.ProductId == productId && i.MinQuantity == 1m)
                .Select(i => (decimal?)i.Price).FirstOrDefaultAsync(cancellationToken);
            after = basePrice is { } b ? PriceListRules.Derive(b, list) : null;
        }

        var now = clock.GetUtcNow();
        var version = list.Bump();
        Record(list.Id, productId, previous, after, version, now);
        await CascadeAsync(list, [productId], new Dictionary<Guid, decimal?> { [productId] = previous }, _ => null, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Mudou a regra da derivada (CAT-03a CA 3: %, valor, base ou arredondamento): uma versão nova e o histórico de cada produto sem exceção cujo
    /// preço mudou. <paramref name="list"/> é a tabela já travada e alterada; <paramref name="before"/> é o preço efetivo de antes, por produto.
    /// Sem preço mudado, nada muda (nem versão nem evento); com mudança, um <see cref="PriceListRepriced"/> só (A1).
    /// <paramref name="reactivated"/> (M5): a tabela voltou a valer; a versão sobe e o evento sai mesmo sem diferença, e o histórico só compara os
    /// produtos de <paramref name="before"/> (o último preço registrado de cada um).
    /// </summary>
    public async Task RepriceAsync(PriceList list, IReadOnlyDictionary<Guid, decimal> before, bool reactivated = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(before);
        var products = before.Keys.ToList();
        if (!reactivated && list.RuleKind == PriceRuleKind.BaseList && list.BaseListId is { } baseId)
        {
            products.AddRange(await db.PriceListItems.AsNoTracking().Where(i => i.PriceListId == baseId && i.MinQuantity == 1m).Select(i => i.ProductId).ToListAsync(cancellationToken));
        }

        products = products.Distinct().ToList();
        var after = await listPrices.ForAsync([list], products, cancellationToken);
        var now = clock.GetUtcNow();
        long? version = reactivated ? list.Bump() : null;
        foreach (var productId in products)
        {
            decimal? was = before.TryGetValue(productId, out var b) ? b : null;
            decimal? current = after.TryGetValue((list.Id, productId), out var a) ? a : null;
            if (was != current)
            {
                version ??= list.Bump();
                Record(list.Id, productId, was, current, version.Value, now, bulk: true);
            }
        }

        if (version is { } v)
        {
            events.Publish(new PriceListRepriced(list.Id, v));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// A tabela (já travada) mudou como um todo sem preço novo por produto (desativação, M5/M6): sobe a versão e publica um
    /// <see cref="PriceListRepriced"/>, para o caixa das lojas dela reler (e cair na "Balcão").
    /// </summary>
    public async Task PublishRepricedAsync(PriceList list, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        events.Publish(new PriceListRepriced(list.Id, list.Bump()));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Trava a linha da tabela (<c>FOR UPDATE</c>) e relê a versão depois da trava.</summary>
    internal async Task<PriceList?> LockAsync(Guid listId, CancellationToken ct)
    {
        var list = await db.PriceLists.FromSql($"SELECT * FROM catalog_products.price_lists WHERE id = {listId} FOR UPDATE").FirstOrDefaultAsync(ct);
        if (list is not null)
        {
            // A linha pode já estar no contexto (lida antes da trava): relê a versão depois de travar.
            await db.Entry(list).ReloadAsync(ct);
        }

        return list;
    }

    /// <summary>
    /// As derivadas ativas desta tabela acompanham (CAT-03a CA 3): para cada produto sem exceção nelas cujo preço derivado mudou, a derivada sobe a
    /// versão (uma vez), grava o histórico por produto e, quando a mudança é em massa (mais de um produto), publica um <see cref="PriceListRepriced"/>
    /// por derivada (A1; o caixa das lojas dela relê); com um produto só, o <see cref="PriceChanged"/> dele.
    /// O volume é limitado no cadastro: até <see cref="PriceListRules.MaxDerivedPerBase"/> derivadas ativas por base.
    /// </summary>
    private async Task CascadeAsync(PriceList baseList, List<Guid> productIds, IReadOnlyDictionary<Guid, decimal?> previousBase, Func<Guid, decimal?> newBase,
        DateTimeOffset now, CancellationToken ct)
    {
        if (baseList.RuleKind == PriceRuleKind.BaseList)
        {
            return;
        }

        // Um produto só (o "Alterar preço" do dia a dia) segue com o PriceChanged dele: o caixa relê um produto, não a tabela inteira.
        var bulk = productIds.Count > 1;
        var derivedIds = await db.PriceLists.AsNoTracking().Where(l => l.BaseListId == baseList.Id && l.RuleKind == PriceRuleKind.BaseList && l.IsActive)
            .OrderBy(l => l.Id).Select(l => l.Id).ToListAsync(ct);
        foreach (var derivedId in derivedIds)
        {
            var derived = await LockAsync(derivedId, ct);
            if (derived is null)
            {
                continue;
            }

            var exceptions = await db.PriceListItems.AsNoTracking().Where(i => i.PriceListId == derivedId && productIds.Contains(i.ProductId) && i.MinQuantity == 1m)
                .Select(i => i.ProductId).ToListAsync(ct);
            long? version = null;
            foreach (var productId in productIds.Except(exceptions))
            {
                var before = previousBase.GetValueOrDefault(productId) is { } b ? PriceListRules.Derive(b, derived) : null;
                var after = newBase(productId) is { } a ? PriceListRules.Derive(a, derived) : null;
                if (before != after)
                {
                    version ??= derived.Bump();
                    Record(derived.Id, productId, before, after, version.Value, now, bulk);
                }
            }

            if (bulk && version is { } v)
            {
                events.Publish(new PriceListRepriced(derived.Id, v));
            }
        }
    }

    /// <summary>
    /// Histórico e evento de um preço efetivo novo; sem preço novo (saiu da tabela), só o <see cref="ProductChanged"/> para o caixa reler da fonte
    /// (o histórico só guarda preço novo; a remoção fica na auditoria). Em massa (<paramref name="bulk"/>), só o histórico: quem chama publica um
    /// <see cref="PriceListRepriced"/> pela tabela.
    /// </summary>
    private PriceChange? Record(Guid listId, Guid productId, decimal? previous, decimal? price, long version, DateTimeOffset now, bool bulk = false)
    {
        if (price is not { } newPrice)
        {
            if (!bulk)
            {
                events.Publish(new ProductChanged(productId));
            }

            return null;
        }

        var change = new PriceChange
        {
            PriceListId = listId, ProductId = productId, PreviousPrice = previous, NewPrice = newPrice, ListVersion = version, ChangedAt = now, ChangedBy = currentUser.UserId,
        };
        db.PriceChanges.Add(change);
        if (!bulk)
        {
            events.Publish(new PriceChanged(listId, productId, previous, newPrice, version, now));
        }

        return change;
    }

    /// <summary>Preço vigente de um produto na tabela padrão; null = sem preço.</summary>
    public async Task<decimal?> CurrentAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var list = await defaults.DefaultPriceListAsync(cancellationToken);
        return await db.PriceListItems.AsNoTracking().Where(i => i.PriceListId == list.Id && i.ProductId == productId && i.MinQuantity == 1m)
            .Select(i => (decimal?)i.Price).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Histórico do preço do produto (CA 8), do mais novo para o mais antigo.</summary>
    public async Task<Result<IReadOnlyList<PriceChangeView>>> HistoryAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        if (!await db.Products.AnyAsync(p => p.Id == productId, cancellationToken))
        {
            return Error.NotFound("product_not_found", "Produto não encontrado.");
        }

        var changes = await db.PriceChanges.AsNoTracking().Where(c => c.ProductId == productId).OrderByDescending(c => c.ChangedAt).ThenByDescending(c => c.ListVersion)
            .Take(200).ToListAsync(cancellationToken);
        var views = new List<PriceChangeView>();
        foreach (var change in changes)
        {
            views.Add(await ViewAsync(change, cancellationToken));
        }

        return Result<IReadOnlyList<PriceChangeView>>.Success(views);
    }

    private async Task<PriceChangeView> ViewAsync(PriceChange change, CancellationToken ct)
    {
        var listName = await db.PriceLists.AsNoTracking().Where(l => l.Id == change.PriceListId).Select(l => l.Name).FirstOrDefaultAsync(ct) ?? string.Empty;
        var who = change.ChangedBy is { } user ? await users.DisplayNameAsync(user, ct) : null;
        return new PriceChangeView(change.Id, listName, change.PreviousPrice, change.NewPrice, change.ListVersion, change.ChangedAt, who);
    }
}
