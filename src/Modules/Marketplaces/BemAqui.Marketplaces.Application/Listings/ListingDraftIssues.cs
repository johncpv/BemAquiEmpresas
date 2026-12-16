using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Pricing.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Recalcula as pendências do núcleo das fichas em Rascunho ou Pronta (MKT-06a CA 7 e 8), só pelos contratos públicos (ADR 0006): o produto pelo Catálogo, o preço
/// pela tabela da conta (<see cref="IPriceResolver"/>, canal Marketplace), o mínimo pela Precificação e o estoque publicado pelo disponível do local da conta menos a
/// reserva de segurança. Nunca chama o canal. As linhas de <c>listing_draft_issues</c> só são trocadas quando a lista muda.
/// </summary>
public sealed class ListingDraftIssueCalculator(
    IMarketplacesDb db, PublishedPriceCalculator prices, IPriceResolver resolver, IMinimumPrices minimums, PublishedStockCalculator stock,
    ISellableProducts sellable, IKits kits, ListingSpecReader specs, ListingMediaReader media, ListingDraftProducts draftProducts, ListingVariationReader variations,
    TimeProvider clock)
{
    /// <summary>Teto de fichas por recálculo vindo de evento: o resto fica para a conferência de hora em hora.</summary>
    public const int MaxPerRun = 500;

    /// <summary>Recalcula e grava as pendências das fichas dadas (rastreadas). Fichas fora de Rascunho e Pronta ficam como estão.</summary>
    public async Task RecalculateAsync(IReadOnlyCollection<ListingDraft> drafts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drafts);
        var editable = drafts.Where(d => d.IsEditable && !d.IsDeleted).ToArray();
        if (editable.Length == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var draftIds = editable.Select(d => d.Id).ToArray();
        var current = (await db.ListingDraftIssues.Where(i => draftIds.Contains(i.DraftId)).ToListAsync(cancellationToken)).GroupBy(i => i.DraftId)
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var group in editable.GroupBy(d => d.AccountId))
        {
            var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == group.Key, cancellationToken);
            if (account is null)
            {
                continue;
            }

            var computed = await ComputeAsync(account, group.ToArray(), cancellationToken);
            foreach (var draft in group)
            {
                var issues = computed[draft.Id];
                var existing = current.GetValueOrDefault(draft.Id) ?? [];
                var changed = !Same(existing, issues);
                if (changed)
                {
                    foreach (var old in existing)
                    {
                        db.ListingDraftIssues.Remove(old);
                    }

                    foreach (var issue in issues)
                    {
                        db.ListingDraftIssues.Add(ListingDraftIssue.From(draft.Id, issue, now));
                    }
                }

                draft.ApplyIssues(issues.Count, changed, now);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// As pendências de uma ficha calculadas em memória, sem gravar nada (a leitura da ficha, com <c>marketplaces.view</c>, não escreve no banco). Fora de Rascunho e
    /// Pronta, lista vazia.
    /// </summary>
    public async Task<IReadOnlyList<DraftIssue>> PreviewAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        if (!draft.IsEditable || draft.IsDeleted)
        {
            return [];
        }

        var computed = await ComputeAsync(account, [draft], cancellationToken);
        return computed[draft.Id];
    }

    /// <summary>
    /// As pendências de uma ficha em qualquer situação, sem gravar (MKT-06d: a prévia e a execução de publicar releem tudo antes de chamar o canal).
    /// </summary>
    public async Task<IReadOnlyList<DraftIssue>> CurrentAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        return (await ComputeAsync(account, [draft], cancellationToken))[draft.Id];
    }

    /// <summary>
    /// O disponível de um item mudou (chamado pelo consumidor do aviso de estoque, o único do aviso): as fichas do produto do item e, quando ele é componente,
    /// as dos kits que o usam (o kit não tem estoque próprio).
    /// </summary>
    public async Task RecalculateForItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var products = await sellable.ItemLinksAsync(null, [itemId], cancellationToken);
        var usedBy = await kits.UsingComponentsAsync([itemId], cancellationToken);
        await RecalculateForProductsAsync(products.Select(p => p.ProductId).Concat(usedBy.Select(k => k.ProductId)).Distinct().ToArray(), cancellationToken);
    }

    /// <summary>As fichas abertas (Rascunho ou Pronta) dos produtos, recalculadas (CA 8): produto, preço ou estoque mudou.</summary>
    public async Task RecalculateForProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        // MKT-06e: a variação mudou (preço, estoque, ativa): as fichas do pai de grade dela também.
        var parents = (await sellable.FindManyAsync(ids, cancellationToken)).Where(p => p.ParentProductId is not null).Select(p => p.ParentProductId!.Value);
        ids = [.. ids.Concat(parents).Distinct()];

        var drafts = await db.ListingDrafts
            .Where(d => ids.Contains(d.ProductId) && !d.IsDeleted && (d.Status == ListingDraftStatus.Draft || d.Status == ListingDraftStatus.Ready))
            .OrderBy(d => d.Id).Take(MaxPerRun).ToListAsync(cancellationToken);
        await RecalculateAsync(drafts, cancellationToken);
    }

    /// <summary>As fichas abertas das contas (a tabela da conta mudou, ou a conferência de hora em hora, que vê o mínimo mudar sem evento).</summary>
    public async Task RecalculateForAccountsAsync(IReadOnlyCollection<Guid>? accountIds, CancellationToken cancellationToken = default)
    {
        var query = db.ListingDrafts.Where(d => !d.IsDeleted && (d.Status == ListingDraftStatus.Draft || d.Status == ListingDraftStatus.Ready));
        if (accountIds is not null)
        {
            var ids = accountIds.Distinct().ToArray();
            query = query.Where(d => ids.Contains(d.AccountId));
        }

        // A conferência de hora em hora (sem conta) anda pela lista: começa pelas nunca conferidas e pelas de mudança mais antiga e, a cada hora, pula para o
        // próximo bloco de 500, para não reler sempre as mesmas.
        var ordered = query.OrderBy(d => d.IssuesAt != null).ThenBy(d => d.IssuesAt).ThenBy(d => d.Id);
        var skip = 0;
        if (accountIds is null)
        {
            var total = await query.CountAsync(cancellationToken);
            var hour = clock.GetUtcNow().ToUnixTimeSeconds() / 3600;
            skip = total <= MaxPerRun ? 0 : (int)(hour * MaxPerRun % total);
        }

        var drafts = await ordered.Skip(skip).Take(MaxPerRun).ToListAsync(cancellationToken);
        await RecalculateAsync(drafts, cancellationToken);
    }

    private async Task<Dictionary<Guid, IReadOnlyList<DraftIssue>>> ComputeAsync(ChannelAccount account, ListingDraft[] drafts, CancellationToken cancellationToken)
    {
        var facts = await FactsAsync(account, drafts, cancellationToken);
        // MKT-06b: categoria, ficha técnica, tipo de anúncio e condições, quando o conector declara categorias (pelo mesmo mecanismo, CA 7 da 06a).
        var specIssues = await specs.LoadAsync(account, drafts, cancellationToken);
        // MKT-06c: fotos e descrição, com o teto de fotos da categoria já lida pela ficha técnica.
        var categories = specIssues.ToDictionary(p => p.Key, p => p.Value.Category);
        var mediaIssues = await media.LoadAsync(account, drafts, categories, cancellationToken);
        // MKT-06e: as variações da ficha de pai de grade (marcadas, ligadas ao canal, tetos e mesmo preço).
        var variationIssues = await variations.LoadAsync(account, drafts, categories, cancellationToken);
        return drafts.ToDictionary(d => d.Id,
            d => (IReadOnlyList<DraftIssue>)ListingDraftRules.Core(facts[d.Id]).Concat(specIssues.TryGetValue(d.Id, out var s) ? s.Issues : [])
                .Concat(mediaIssues.TryGetValue(d.Id, out var m) ? m.Issues : [])
                .Concat(variationIssues.TryGetValue(d.Id, out var v) ? v.Issues : d.HasGrade ? [MissingGrade] : [])
                // MKT-06g CA 4: a categoria "Sugerida: confira" segura o "Pronta" até alguém aceitar ou trocar.
                .Concat(ListingBatchRules.Issues(d.CategorySuggested)).ToList());
    }

    /// <summary>O que as regras do núcleo sabem de cada ficha (preço da tabela da conta, mínimo e estoque publicado), sem gravar nada (MKT-06b: a conferência com o canal usa).</summary>
    public async Task<Dictionary<Guid, DraftFacts>> FactsAsync(ChannelAccount account, ListingDraft[] drafts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(drafts);
        var productIds = drafts.Select(d => d.ProductId).Distinct().ToArray();
        var products = await draftProducts.DescribeAsync(productIds, cancellationToken);
        var listAvailable = await prices.IsListAvailableAsync(account.PriceListId, cancellationToken);
        var resolved = listAvailable
            ? await resolver.ResolveAsync(productIds, new PriceContext(SalesChannel.Marketplace, StoreId: account.StoreId, ChannelPriceListId: account.PriceListId), cancellationToken)
            : new Dictionary<Guid, ResolvedPrice>();
        var itemIds = products.Values.Select(p => p.ItemId).Distinct().ToArray();
        var floor = itemIds.Length == 0 ? new Dictionary<Guid, decimal>() : await minimums.ForItemsAsync(itemIds, cancellationToken);
        var figures = account.StockLocationId is { } location ? await stock.FiguresAsync(productIds, location, cancellationToken) : new Dictionary<Guid, StockFigures>();
        var overrides = await db.SafetyStockOverrides.AsNoTracking().Where(o => o.AccountId == account.Id && productIds.Contains(o.ProductId))
            .ToDictionaryAsync(o => o.ProductId, o => o.Units, cancellationToken);
        var assignsTitle = account.ReadPublishProfile()?.ChannelAssignsTitle == true;

        var result = new Dictionary<Guid, DraftFacts>();
        foreach (var draft in drafts)
        {
            var product = products.GetValueOrDefault(draft.ProductId);
            decimal? published = figures.TryGetValue(draft.ProductId, out var figure) && figure.Active
                ? PublishedStockMath.Target(figure.Available, overrides.TryGetValue(draft.ProductId, out var own) ? own : account.SafetyStockUnits, 1)
                : account.StockLocationId is null ? null : 0m;
            var facts = new DraftFacts(
                draft.Title, draft.GroupName, assignsTitle, product?.IsActive == true, account.PriceListId is not null, listAvailable,
                resolved.GetValueOrDefault(draft.ProductId)?.Price, product is not null && floor.TryGetValue(product.ItemId, out var min) ? min : null,
                account.StockLocationId is not null, published, account.ImportOrdersEnabled, account.PublishStockEnabled,
                figures.TryGetValue(draft.ProductId, out var shown) && shown.Active ? shown.Available : null, draft.HasGrade);
            result[draft.Id] = facts;
        }

        return result;
    }

    /// <summary>Ficha de pai de grade cujo produto deixou de ter grade (ou foi excluído): nada publica.</summary>
    private static readonly DraftIssue MissingGrade = new(ListingVariationRules.Field, "variations_empty", "Este produto não tem variações ativas.",
        ListingDraftRules.Actions.OpenProduct, "Abrir o produto");

    private static bool Same(List<ListingDraftIssue> existing, IReadOnlyList<DraftIssue> computed) =>
        existing.Count == computed.Count
        && existing.OrderBy(i => i.Field, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal)
            .Select(i => new DraftIssue(i.Field, i.Code, i.Message, i.Action, i.ActionLabel))
            .SequenceEqual(computed.OrderBy(i => i.Field, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal));
}
