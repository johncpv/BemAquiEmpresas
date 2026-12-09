using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Links;

/// <summary>
/// Vincular anúncios (MKT-00e2): à mão, trocar, desvincular, a prévia e o lote das sugestões e o "Desfazer". Tudo pela conta da URL, no banco do tenant: conta de outra
/// empresa ou inexistente, anúncio, variação ou vínculo de outra conta são 404 (IDOR). Produto inexistente, inativo ou pai de grade é 422, com a mesma mensagem para não
/// revelar nada. A conta tem de estar conectada e o canal liberado; senão tudo fica em leitura (409 com o motivo, ou 403 <c>module_not_released</c>). Nada aqui chama o
/// canal nem publica: só o vínculo confirmado e sem pendência valerá para estoque, preço e pedido, nas próximas histórias.
/// </summary>
public sealed class ListingLinkService(
    IMarketplacesDb db, ConnectorResolver connectors, LinkCatalog catalog, LinkSuggester suggester, IListingSalesSource sales, ICurrentUser currentUser, IOptions<ListingLinkOptions> options,
    TimeProvider clock, Stock.StockSignals stockSignals)
{
    public const string AccountReadOnlyCode = "account_read_only";
    public const string AlreadyLinkedCode = "listing_already_linked";
    public const string UndoExpiredCode = "link_undo_expired";
    public const string HasVariationsMessage = "Este anúncio tem variações: vincule cada variação.";
    public const string ProductUnavailableMessage = "Produto não encontrado ou não pode ser vendido. Escolha um produto ativo.";
    public const string ProductInactiveMessage = "Produto inativo. Escolha um produto ativo.";
    public const string ListingChangedCode = "listing_changed_in_channel";
    public const string ListingChangedMessage = "O anúncio mudou no canal e este vínculo não vale mais. Desvincule e vincule de novo.";

    private ListingLinkOptions Settings => options.Value;

    /// <summary>
    /// Passo 2 do Primeiros passos (CA 22): as contagens das abas de todas as contas, o peso dos sem vínculo (só com dado de venda) e a conta para "Ver sugestões" e
    /// "Ver anúncios sem vínculo".
    /// </summary>
    public async Task<LinkSummaryDto> SummaryAsync(CancellationToken cancellationToken = default)
    {
        var counts = await ListingLinkQueries.CountsAsync(db, null, cancellationToken);
        var accounts = await db.ChannelAccounts.AsNoTracking().OrderBy(a => a.Status == ChannelAccountStatus.Connected ? 0 : 1).ThenBy(a => a.Id).Select(a => a.Id).ToListAsync(cancellationToken);
        decimal total = 0m;
        decimal part = 0m;
        foreach (var id in accounts)
        {
            var sold = await sales.Last30DaysAsync(id, cancellationToken);
            if (sold.Count == 0)
            {
                continue;
            }

            var active = db.Listings.AsNoTracking().Where(l => l.AccountId == id && l.RemovedAt == null);
            var activeIds = await active.Select(l => l.Id).ToListAsync(cancellationToken);
            var unlinked = await active.InTab(db, LinkTabs.Unlinked).Select(l => l.Id).ToListAsync(cancellationToken);
            total += activeIds.Sum(x => sold.TryGetValue(x, out var s) ? Math.Max(0m, s.Units) : 0m);
            part += unlinked.Sum(x => sold.TryGetValue(x, out var s) ? Math.Max(0m, s.Units) : 0m);
        }

        var weight = total > 0m ? new UnlinkedWeight(counts.Unlinked, (int)Math.Round(part * 100m / total, MidpointRounding.AwayFromZero)) : null;
        var listings = db.Listings.AsNoTracking().Where(l => l.RemovedAt == null);
        var suggestionsAccount = counts.Suggested > 0 ? await listings.InTab(db, LinkTabs.Suggested).OrderBy(l => l.AccountId).Select(l => (Guid?)l.AccountId).FirstOrDefaultAsync(cancellationToken) : null;
        var unlinkedAccount = counts.Unlinked > 0 ? await listings.InTab(db, LinkTabs.Unlinked).OrderBy(l => l.AccountId).Select(l => (Guid?)l.AccountId).FirstOrDefaultAsync(cancellationToken) : null;
        return new LinkSummaryDto(counts, weight, suggestionsAccount, unlinkedAccount);
    }

    /// <summary>Por que os vínculos da conta estão só para leitura (CA 21); nulo = pode vincular.</summary>
    public static string? ReadOnlyReason(ChannelAccount account, bool released) => !released
        ? BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage
        : account.Status switch
        {
            ChannelAccountStatus.Connected => null,
            ChannelAccountStatus.Paused => "A conta está pausada. Retome a conta para vincular os anúncios.",
            ChannelAccountStatus.AccessExpired => "O acesso da conta venceu. Reautorize a conta para vincular os anúncios.",
            _ => "A conta está desconectada. Os vínculos ficam guardados, só para consulta.",
        };

    /// <summary>"Vincular" (CA 10 a 12): nasce <c>Confirmed</c>, origem <c>Manual</c>. Um segundo vínculo para o mesmo anúncio ou variação é 409.</summary>
    public async Task<Result<ListingLinkDto>> LinkAsync(Guid accountId, LinkItemInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var outcome = await ApplyItemsAsync(accountId, [input], ListingLinkSource.Manual, batchId: null, replaceConfirmed: false, cancellationToken);
        if (outcome.IsFailure)
        {
            return outcome.Error!;
        }

        if (outcome.Value.Errors.Count > 0)
        {
            return outcome.Value.Errors[0].Error;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ListingLink.TargetIndex))
        {
            return AlreadyLinked();
        }

        await LinksChangedAsync(accountId, cancellationToken);
        return await ToDtoAsync(outcome.Value.Links[0], cancellationToken);
    }

    /// <summary>"Trocar vínculo" (CA 13): outro produto ou outra quantidade, com a versão da tela (duas trocas juntas: uma aceita e a outra 409). Auditado com antes e depois.</summary>
    public async Task<Result<ListingLinkDto>> ChangeAsync(Guid accountId, Guid linkId, Guid productId, string? unitsPerSale, uint version, CancellationToken cancellationToken = default)
    {
        var account = await WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var link = await db.ListingLinks.FirstOrDefaultAsync(k => k.Id == linkId && k.AccountId == accountId, cancellationToken);
        if (link is null)
        {
            return LinkNotFound();
        }

        if (link.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O vínculo mudou desde que você abriu. Recarregue.");
        }

        // MKT-01c CA 9 e 11: o vínculo que não bate mais com o anúncio nunca é reaproveitado (trocar o produto fecharia a pendência sem resolver nada).
        if (await db.ListingLinkIssues.AnyAsync(i => i.LinkId == link.Id && i.Kind == ListingLinkIssueKinds.ListingChanged && i.ResolvedAt == null, cancellationToken))
        {
            return Error.Conflict(ListingChangedCode, ListingChangedMessage);
        }

        // Corrida com a importação: a pendência pode ainda não ter sido gravada. Confere o vínculo contra o estado atual do anúncio e da variação; se não bate, recusa.
        var linkVariationId = link.VariationId;
        var target = await db.Listings.AsNoTracking().Where(l => l.Id == link.ListingId && l.AccountId == accountId)
            .Select(l => new
            {
                l.HasVariations,
                l.RemovedAt,
                VariationRemoved = linkVariationId != null && !l.Variations.Any(v => v.Id == linkVariationId && v.RemovedAt == null),
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (target is null || target.RemovedAt is not null || !ListingLinkIssueKinds.Matches(target.HasVariations, linkVariationId, target.VariationRemoved))
        {
            return Error.Conflict(ListingChangedCode, ListingChangedMessage);
        }

        var units = ListingLinkRules.ParseUnits(unitsPerSale, Settings.MaxUnitsPerSale);
        if (units.IsFailure)
        {
            return units.Error!;
        }

        var product = await ProductAsync(productId, cancellationToken);
        if (product.IsFailure)
        {
            return product.Error!;
        }

        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para vincular anúncios.");
        }

        var now = clock.GetUtcNow();
        link.SetConfirmed(productId, units.Value, ListingLinkSource.Manual, me, now);
        // Trocar o produto só resolve "produto inativo". "O anúncio mudou no canal" (inclusive a aberta pela importação depois da conferência acima) só sai desvinculando.
        await ResolveIssuesAsync([link.Id], now, cancellationToken, ListingLinkIssueKinds.ProductInactive);
        db.Entry(link).Property(k => k.Version).OriginalValue = version;
        await db.SaveChangesAsync(cancellationToken);
        await LinksChangedAsync(accountId, cancellationToken);
        return await ToDtoAsync(link, cancellationToken);
    }

    /// <summary>"Desvincular" (CA 13): exclusão lógica, auditada com o antes; o anúncio volta para "Sem vínculo" (a próxima importação pode sugerir de novo).</summary>
    public async Task<Result> UnlinkAsync(Guid accountId, Guid linkId, uint version, CancellationToken cancellationToken = default)
    {
        var account = await WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var link = await db.ListingLinks.FirstOrDefaultAsync(k => k.Id == linkId && k.AccountId == accountId, cancellationToken);
        if (link is null)
        {
            return LinkNotFound();
        }

        if (link.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O vínculo mudou desde que você abriu. Recarregue.");
        }

        await ResolveIssuesAsync([link.Id], clock.GetUtcNow(), cancellationToken);
        db.Entry(link).Property(k => k.Version).OriginalValue = version;
        db.ListingLinks.Remove(link);
        await db.SaveChangesAsync(cancellationToken);
        // MKT-00g1 (revisão, achado 5): o alvo gravado não fica velho; sem vínculo, não há o que publicar.
        await Stock.PublishedStockService.ForgetLinksAsync(db, [link.Id], clock.GetUtcNow(), cancellationToken);
        await LinksChangedAsync(accountId, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// "Vincular sugestões" (CA 7): refaz as sugestões da conta e devolve a prévia. As exatas vêm marcadas; "Quase igual: confira" desmarcada; conflito sem caixa e
    /// com o motivo. Grava só as sugestões (que não valem para nada); nenhum vínculo é confirmado aqui.
    /// </summary>
    public async Task<Result<SuggestionPreviewDto>> PreviewSuggestionsAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var outcomes = await suggester.RefreshAsync(accountId, null, cancellationToken);
        var suggestions = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && k.Status == ListingLinkStatus.Suggested).ToListAsync(cancellationToken);
        var byTarget = suggestions.ToDictionary(k => (k.ListingId, k.VariationId));
        var products = await catalog.FindAsync(suggestions.Select(k => k.ProductId).ToList(), cancellationToken);
        var rows = new List<SuggestionPreviewRow>();
        foreach (var outcome in outcomes)
        {
            var t = outcome.Target;
            if (byTarget.TryGetValue((t.ListingId, t.VariationId), out var link) && products.TryGetValue(link.ProductId, out var product))
            {
                var conflict = product.IsActive ? null : LinkSuggester.InactiveProduct;
                rows.Add(new SuggestionPreviewRow(link.Id, t.ListingId, t.VariationId, t.Title, t.VariationLabel, t.Sku, product.ProductId, product.Code, product.Name,
                    link.Source.ToString(), ReasonOf(link.Source), conflict is null && ListingLinkRules.IsExactSuggestion(link.Source), conflict, link.Version));
            }
            else if (outcome.Conflict is { } reason)
            {
                rows.Add(new SuggestionPreviewRow(null, t.ListingId, t.VariationId, t.Title, t.VariationLabel, t.Sku, null, null, null, null, null, false, reason));
            }
        }

        rows = rows.OrderBy(r => r.Conflict is null ? 0 : 1).ThenBy(r => r.Preselected ? 0 : 1).ThenBy(r => r.Title, StringComparer.CurrentCulture).ThenBy(r => r.VariationLabel, StringComparer.CurrentCulture).ToList();
        return new SuggestionPreviewDto(rows, rows.Count(r => r.Preselected), rows.Count(r => r.Conflict is null && !r.Preselected), rows.Count(r => r.Conflict is not null), Settings.MaxBatchItems);
    }

    /// <summary>
    /// "Vincular N anúncios" (CA 8): as sugestões marcadas viram <c>Confirmed</c>, com quem e quando, num lote só (para o "Desfazer"). As que não puderam (o produto
    /// mudou no meio do caminho, a sugestão sumiu) voltam com o motivo. Teto de itens por chamada.
    /// </summary>
    public async Task<Result<LinkBatchResult>> ApplySuggestionsAsync(
        Guid accountId, IReadOnlyList<Guid> linkIds, IReadOnlyList<uint>? versions = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(linkIds);
        var account = await WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var ids = linkIds.Distinct().ToList();
        if (ids.Count == 0 || ids.Count > Settings.MaxBatchItems)
        {
            return Error.Validation(Error.Codes.Validation, $"Escolha de 1 a {Settings.MaxBatchItems} anúncios por vez.");
        }

        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para vincular anúncios.");
        }

        var links = await db.ListingLinks.Where(k => k.AccountId == accountId && ids.Contains(k.Id)).ToListAsync(cancellationToken);

        // Versão da sugestão lida na prévia (B1): se ela foi refeita ou mudou depois, nada é gravado e a tela refaz a prévia.
        if (versions is not null)
        {
            if (versions.Count != linkIds.Count)
            {
                return Error.Validation(Error.Codes.Validation, "Refaça a prévia das sugestões.");
            }

            var expected = new Dictionary<Guid, uint>();
            for (var i = 0; i < linkIds.Count; i++)
            {
                expected[linkIds[i]] = versions[i];
            }

            if (links.Any(k => expected.TryGetValue(k.Id, out var v) && v != k.Version))
            {
                return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "As sugestões mudaram depois da prévia. Recarregue a prévia e confira de novo.");
            }
        }

        var titles = await TitlesAsync(accountId, links.Select(k => k.ListingId).Distinct().ToList(), cancellationToken);
        var products = await catalog.FindAsync(links.Select(k => k.ProductId).ToList(), cancellationToken);
        var batchId = Guid.CreateVersion7();
        var now = clock.GetUtcNow();
        var failed = new List<LinkBatchFailure>();
        var linked = 0;
        foreach (var link in links)
        {
            var title = titles.GetValueOrDefault(link.ListingId) ?? string.Empty;
            if (link.IsConfirmed)
            {
                failed.Add(new LinkBatchFailure(link.ListingId, link.VariationId, title, "Já estava vinculado."));
                continue;
            }

            if (!products.TryGetValue(link.ProductId, out var product) || !product.IsActive)
            {
                failed.Add(new LinkBatchFailure(link.ListingId, link.VariationId, title, "O produto sugerido ficou inativo ou foi excluído."));
                continue;
            }

            var before = link.Snapshot();
            link.SetConfirmed(link.ProductId, link.UnitsPerSale, link.Source, me, now);
            link.MarkBatch(batchId, now, before);
            linked++;
        }

        // Id pedido que não é desta conta (ou sumiu): não revela nada, só "não encontrado".
        failed.AddRange(ids.Except(links.Select(k => k.Id)).Select(_ => new LinkBatchFailure(Guid.Empty, null, string.Empty, "Sugestão não encontrada. Recarregue a prévia.")));
        await db.SaveChangesAsync(cancellationToken);
        if (linked > 0)
        {
            await LinksChangedAsync(accountId, cancellationToken);
        }

        return new LinkBatchResult(linked > 0 ? batchId : null, linked, failed, linked > 0 ? now.AddMinutes(Settings.UndoMinutes) : null);
    }

    /// <summary>"Desfazer" (CA 9): o lote inteiro volta ao estado de antes (a sugestão volta a <c>Suggested</c>; o que nasceu no lote sai), com auditoria. Depois do prazo, 409.</summary>
    public async Task<Result<LinkUndoResult>> UndoBatchAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken = default)
    {
        var account = await WritableAccountAsync(accountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var links = await db.ListingLinks.Where(k => k.AccountId == accountId && k.BatchId == batchId).ToListAsync(cancellationToken);
        if (links.Count == 0)
        {
            return Error.NotFound(Error.Codes.NotFound, "Lote não encontrado. Ele pode já ter sido desfeito.");
        }

        var now = clock.GetUtcNow();
        if (links.Any(k => k.BatchAt is not { } at || now - at > TimeSpan.FromMinutes(Settings.UndoMinutes)))
        {
            return Error.Conflict(UndoExpiredCode, "O prazo para desfazer este lote acabou. Troque ou desvincule cada anúncio.");
        }

        var removed = new HashSet<Guid>();
        foreach (var link in links)
        {
            if (!link.Undo())
            {
                db.ListingLinks.Remove(link);
                removed.Add(link.Id);
            }
        }

        await ResolveIssuesAsync(links.Where(k => !k.IsConfirmed).Select(k => k.Id).ToList(), now, cancellationToken);

        // O vínculo confirmado que volta ao produto antigo pode apontar para um produto que ficou inativo ou foi excluído depois da troca: a pendência que a troca
        // fechou é reaberta, e o vínculo não vale (revisão de segurança M1).
        var restored = links.Where(k => k.IsConfirmed && !removed.Contains(k.Id)).ToList();
        if (restored.Count > 0)
        {
            var products = await catalog.FindAsync(restored.Select(k => k.ProductId).Distinct().ToList(), cancellationToken);
            var inactive = restored.Where(k => !products.TryGetValue(k.ProductId, out var p) || !p.IsActive).Select(k => k.Id).ToList();
            if (inactive.Count > 0)
            {
                var open = (await db.ListingLinkIssues.Where(i => inactive.Contains(i.LinkId) && i.Kind == ListingLinkIssueKinds.ProductInactive && i.ResolvedAt == null)
                    .Select(i => i.LinkId).ToListAsync(cancellationToken)).ToHashSet();
                foreach (var id in inactive.Where(id => !open.Contains(id)))
                {
                    db.ListingLinkIssues.Add(ListingLinkIssue.Open(id, ListingLinkIssueKinds.ProductInactive, now));
                }
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ListingLinkIssue.OpenIndex))
        {
            // Corrida com o consumidor de ProductChanged: ele abriu a mesma pendência entre a leitura e a gravação. A pendência já está aberta;
            // grava o resto do "Desfazer" sem as pendências repetidas.
            foreach (var entry in db.ChangeTracker.Entries<ListingLinkIssue>().Where(e => e.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        await LinksChangedAsync(accountId, cancellationToken);
        return new LinkUndoResult(links.Count);
    }

    /// <summary>Busca de produto do painel "Vincular" (CA 10): código, nome ou código de barras; só ativos e vendáveis.</summary>
    public async Task<IReadOnlyList<LinkProductOption>> SearchProductsAsync(string? term, CancellationToken cancellationToken = default)
    {
        var text = ListingText.Clean(term, 80);
        if (text is null || text.Length < 2)
        {
            return [];
        }

        var found = await catalog.SearchAsync(text, cancellationToken);
        var ids = found.Select(p => p.ProductId).ToList();
        var counts = await db.ListingLinks.AsNoTracking().Where(k => ids.Contains(k.ProductId) && k.Status == ListingLinkStatus.Confirmed)
            .GroupBy(k => k.ProductId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var components = await catalog.KitComponentsAsync(found, cancellationToken);
        return found.Select(p => new LinkProductOption(p.ProductId, p.Code, p.Name, p.IsKit, counts.GetValueOrDefault(p.ProductId), components.GetValueOrDefault(p.ProductId) ?? [])).ToList();
    }

    /// <summary>Quantos anúncios têm vínculo confirmado com o produto (CA 19: a tela do produto mostra "Copiar o código para o SKU do anúncio" quando é zero).</summary>
    public async Task<ProductLinksDto> ProductLinksAsync(Guid productId, CancellationToken cancellationToken = default) =>
        new(await db.ListingLinks.AsNoTracking().CountAsync(k => k.ProductId == productId && k.Status == ListingLinkStatus.Confirmed, cancellationToken));

    internal sealed record ItemError(int Index, LinkItemInput Item, Error Error);

    internal sealed record ApplyOutcome(List<ListingLink> Links, List<ItemError> Errors, int Same, List<(ListingLink Link, Guid PreviousProductId)> Swapped);

    /// <summary>
    /// Confere e aplica itens (à mão ou pela planilha), sem gravar: anúncio da conta (senão 404), variação do anúncio (senão 404), anúncio com variações só por variação
    /// (422), produto ativo e vendável (422) e quantidade inteira de 1 ao teto (422). Item igual ao vínculo confirmado não muda nada. Com <paramref name="batchId"/>, o
    /// estado anterior fica guardado para o "Desfazer".
    /// </summary>
    internal async Task<Result<ApplyOutcome>> ApplyItemsAsync(
        Guid accountId, IReadOnlyList<LinkItemInput> items, ListingLinkSource source, Guid? batchId, bool replaceConfirmed, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para vincular anúncios.");
        }

        var listingIds = items.Select(i => i.ListingId).Distinct().ToList();
        var listings = await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && listingIds.Contains(l.Id))
            .Select(l => new { l.Id, l.HasVariations, l.RemovedAt, Variations = l.Variations.Select(v => new { v.Id, v.RemovedAt }).ToList() })
            .ToDictionaryAsync(l => l.Id, cancellationToken);
        var products = await catalog.FindAsync(items.Select(i => i.ProductId).ToList(), cancellationToken);
        var existing = await db.ListingLinks.Where(k => k.AccountId == accountId && listingIds.Contains(k.ListingId)).ToListAsync(cancellationToken);
        var byTarget = existing.GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => g.First());
        var now = clock.GetUtcNow();
        var outcome = new ApplyOutcome([], [], 0, []);
        var same = 0;
        var seen = new HashSet<(Guid, Guid?)>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (!listings.TryGetValue(item.ListingId, out var listing))
            {
                outcome.Errors.Add(new ItemError(index, item, Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado nesta conta.")));
                continue;
            }

            if (listing.RemovedAt is not null)
            {
                outcome.Errors.Add(new ItemError(index, item, Error.Validation(Error.Codes.Validation, "O anúncio não existe mais no canal.")));
                continue;
            }

            if (item.VariationId is null && listing.HasVariations)
            {
                outcome.Errors.Add(new ItemError(index, item, Error.Validation("listing_has_variations", HasVariationsMessage)));
                continue;
            }

            if (item.VariationId is { } variationId)
            {
                var variation = listing.Variations.FirstOrDefault(v => v.Id == variationId);
                if (variation is null)
                {
                    outcome.Errors.Add(new ItemError(index, item, Error.NotFound(Error.Codes.NotFound, "Variação não encontrada neste anúncio.")));
                    continue;
                }

                if (variation.RemovedAt is not null)
                {
                    outcome.Errors.Add(new ItemError(index, item, Error.Validation(Error.Codes.Validation, "A variação não existe mais no canal.")));
                    continue;
                }
            }

            var units = ListingLinkRules.ParseUnits(item.UnitsPerSale, Settings.MaxUnitsPerSale);
            if (units.IsFailure)
            {
                outcome.Errors.Add(new ItemError(index, item, units.Error!));
                continue;
            }

            if (!products.TryGetValue(item.ProductId, out var product))
            {
                outcome.Errors.Add(new ItemError(index, item, Error.Validation("product_unavailable", ProductUnavailableMessage)));
                continue;
            }

            if (!product.IsActive)
            {
                outcome.Errors.Add(new ItemError(index, item, Error.Validation("product_inactive", ProductInactiveMessage)));
                continue;
            }

            var key = (item.ListingId, item.VariationId);
            if (!seen.Add(key))
            {
                outcome.Errors.Add(new ItemError(index, item, Error.Validation(Error.Codes.Validation, "Anúncio repetido no mesmo envio.")));
                continue;
            }

            if (byTarget.TryGetValue(key, out var link))
            {
                if (link.IsConfirmed && !replaceConfirmed)
                {
                    outcome.Errors.Add(new ItemError(index, item, AlreadyLinked()));
                    continue;
                }

                if (link.IsConfirmed && link.ProductId == item.ProductId && link.UnitsPerSale == units.Value)
                {
                    same++;
                    continue;
                }

                var before = link.Snapshot();
                var wasConfirmed = link.IsConfirmed;
                var previousProduct = link.ProductId;
                link.SetConfirmed(item.ProductId, units.Value, source, me, now);
                if (batchId is { } id)
                {
                    link.MarkBatch(id, now, before);
                }

                if (wasConfirmed)
                {
                    outcome.Swapped.Add((link, previousProduct));
                }

                outcome.Links.Add(link);
                continue;
            }

            var created = ListingLink.Confirm(accountId, item.ListingId, item.VariationId, item.ProductId, units.Value, source, me, now);
            if (batchId is { } batch)
            {
                created.MarkBatch(batch, now, null);
            }

            db.ListingLinks.Add(created);
            outcome.Links.Add(created);
        }

        await ResolveIssuesAsync(outcome.Swapped.Select(s => s.Link.Id).ToList(), now, cancellationToken, ListingLinkIssueKinds.ProductInactive);
        return outcome with { Same = same };
    }

    /// <summary>Conta para mudar vínculo: 404 se não existe; 403 se o canal não está liberado; 409 com o motivo se não está conectada (CA 21).</summary>
    internal async Task<Result<ChannelAccount>> WritableAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        var released = connectors.IsChannelReleased(account.Channel);
        if (!released)
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        return ReadOnlyReason(account, released) is { } reason ? Error.Conflict(AccountReadOnlyCode, reason) : account;
    }

    /// <summary>O vínculo como a tela mostra, com o produto, a pendência aberta e os componentes do kit.</summary>
    /// <summary>
    /// Vínculos da conta mudaram (MKT-00g2 CA 3 e 16): o índice de item para vínculo é recomposto, o interesse do Estoque invalidado e, com "Enviar estoque" ligada,
    /// a conferência leva a mudança ao canal pelo disjuntor de lote (planilha e lote de sugestões são uma causa só).
    /// </summary>
    public Task LinksChangedAsync(Guid accountId, CancellationToken cancellationToken) =>
        stockSignals.AccountChangedAsync(accountId, Domain.StockCauses.Links, cancellationToken: cancellationToken);

    public async Task<ListingLinkDto> ToDtoAsync(ListingLink link, CancellationToken cancellationToken)
    {
        var map = await DescribeAsync(db, catalog, [link], cancellationToken);
        return map[link.Id];
    }

    /// <summary>Monta os DTOs de vários vínculos com duas leituras do Catálogo e uma das pendências.</summary>
    public static async Task<IReadOnlyDictionary<Guid, ListingLinkDto>> DescribeAsync(IMarketplacesDb db, LinkCatalog catalog, IReadOnlyCollection<ListingLink> links, CancellationToken cancellationToken)
    {
        if (links.Count == 0)
        {
            return new Dictionary<Guid, ListingLinkDto>();
        }

        var ids = links.Select(k => k.Id).ToList();
        var issues = (await db.ListingLinkIssues.AsNoTracking().Where(i => ids.Contains(i.LinkId) && i.ResolvedAt == null).Select(i => new { i.LinkId, i.Kind }).ToListAsync(cancellationToken))
            .GroupBy(i => i.LinkId).ToDictionary(g => g.Key, g => g.First().Kind);
        var products = await catalog.FindAsync(links.Select(k => k.ProductId).ToList(), cancellationToken);
        var components = await catalog.KitComponentsAsync(products.Values.ToList(), cancellationToken);
        return links.ToDictionary(k => k.Id, k =>
        {
            products.TryGetValue(k.ProductId, out var product);
            var issue = issues.GetValueOrDefault(k.Id);
            return new ListingLinkDto(
                k.Id, k.ProductId, product?.Code ?? "—", product?.Name ?? "Produto excluído", product?.IsActive == true, product?.IsKit == true, k.UnitsPerSale, k.Status.ToString(),
                k.Source.ToString(), k.Status == ListingLinkStatus.Suggested ? ReasonOf(k.Source) : null, issue, issue is null ? null : ListingLinkIssueKinds.Describe(issue), k.Version,
                product is null ? [] : components.GetValueOrDefault(product.ProductId) ?? []);
        });
    }

    public static string? ReasonOf(ListingLinkSource source) => source switch
    {
        ListingLinkSource.SkuMatch => "SKU igual",
        ListingLinkSource.BarcodeMatch => "Código de barras igual",
        ListingLinkSource.SkuNormalized => "Quase igual: confira",
        _ => null,
    };

    internal static Error AlreadyLinked() => Error.Conflict(AlreadyLinkedCode, "Este anúncio já tem vínculo. Use \"Trocar vínculo\".");

    private async Task<Result<LinkProduct>> ProductAsync(Guid productId, CancellationToken cancellationToken)
    {
        var found = await catalog.FindAsync([productId], cancellationToken);
        if (!found.TryGetValue(productId, out var product))
        {
            return Error.Validation("product_unavailable", ProductUnavailableMessage);
        }

        return product.IsActive ? product : Error.Validation("product_inactive", ProductInactiveMessage);
    }

    private async Task<Dictionary<Guid, string>> TitlesAsync(Guid accountId, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken) =>
        await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && listingIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Title, cancellationToken);

    /// <summary>
    /// Fecha as pendências abertas dos vínculos: todas quando o vínculo saiu ou voltou a ser sugestão; só as do tipo <paramref name="onlyKind"/> quando o produto foi
    /// trocado (trocar o produto não resolve "O anúncio mudou no canal", que só sai desvinculando).
    /// </summary>
    private async Task ResolveIssuesAsync(List<Guid> linkIds, DateTimeOffset now, CancellationToken cancellationToken, string? onlyKind = null)
    {
        if (linkIds.Count == 0)
        {
            return;
        }

        var open = db.ListingLinkIssues.Where(i => linkIds.Contains(i.LinkId) && i.ResolvedAt == null);
        if (onlyKind is not null)
        {
            open = open.Where(i => i.Kind == onlyKind);
        }

        foreach (var issue in await open.ToListAsync(cancellationToken))
        {
            issue.Resolve(now);
        }
    }

    private static Error LinkNotFound() => Error.NotFound(Error.Codes.NotFound, "Vínculo não encontrado.");
}
