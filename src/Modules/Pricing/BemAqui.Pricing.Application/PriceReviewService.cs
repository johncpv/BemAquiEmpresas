using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pricing.Application;

/// <summary>Uma revisão aberta como a lista mostra (CA 10): o preço da tabela é lido na hora; as margens saem da mesma conta do Catálogo.</summary>
public sealed record PriceReviewView(
    Guid Id, Guid ItemId, string ItemCode, string ItemName, PriceReviewReason Reason, Guid? ProductId, string? PriceListName, decimal? ListPrice,
    decimal? PreviousSuggestedPrice, decimal? SuggestedPrice, decimal? MinimumPrice, decimal? ReferenceCost, decimal? MarginAtListPrice,
    decimal? MarginAtSuggestedPrice, bool CanApply, DateTimeOffset OpenedAt, DateTimeOffset UpdatedAt);

/// <summary>Quantas abertas por motivo (os filtros da tela).</summary>
public sealed record PriceReviewCounts(int BelowMinimum, int BelowTarget, int SuggestedChanged)
{
    public int Total => BelowMinimum + BelowTarget + SuggestedChanged;
}

public sealed record PriceReviewPage(IReadOnlyList<PriceReviewView> Items, int Page, int PageSize, int Total, PriceReviewCounts Counts);

/// <summary>Uma revisão a aplicar com o que a pessoa viu: o sugerido e o preço da tabela (nulo = sem preço).</summary>
public sealed record PriceReviewApplyItem(Guid ReviewId, decimal ExpectedSuggestedPrice, decimal? ExpectedListPrice);

public sealed record PriceReviewApplyInput(IReadOnlyList<PriceReviewApplyItem> Items);

public sealed record PriceReviewKeepInput(IReadOnlyList<Guid> ReviewIds);

/// <summary>Resultado da decisão em lote: quantas revisões foram decididas.</summary>
public sealed record PriceReviewDecided(int Count);

/// <summary>
/// "Preços a revisar" (PRC-05 CA 10 a 16): listar com <c>pricing.view</c>; aplicar e manter exigem <c>catalog.edit_price</c> (conferida aqui, antes de
/// ler qualquer revisão). Aplicar grava pelo Catálogo (<see cref="IItemListPrices"/>), numa transação com a decisão; o que a pessoa viu é
/// conferido sob a trava da tabela e a revisão pelo <c>xmin</c> (409 <c>price_review_changed</c>, nada gravado). Custo de referência e margens
/// só saem com <c>catalog.view_cost</c> ou <c>quotes.view_cost</c> (M6); <c>CanApply</c> considera o <c>catalog.edit_price</c> de quem pede (B5).
/// </summary>
public sealed class PriceReviewService(
    IPricingDb db, IItems items, IItemListPrices listPrices, IPermissionChecker permissions, ICurrentUser currentUser, TimeProvider clock)
{
    public const string ChangedCode = "price_review_changed";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public async Task<Result<PriceReviewPage>> ListAsync(PriceReviewReason? reason, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        if (!await db.PricingPolicies.AsNoTracking().AnyAsync(cancellationToken))
        {
            return NotConfigured();
        }

        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize <= 0 ? 50 : pageSize, 1, PriceReviewRules.MaxPageSize);
        var open = db.PriceReviews.AsNoTracking().Where(r => r.Status == PriceReviewStatus.Open);
        var byReason = await open.GroupBy(r => r.Reason).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var counts = new PriceReviewCounts(
            byReason.FirstOrDefault(c => c.Key == PriceReviewReason.BelowMinimum)?.Count ?? 0,
            byReason.FirstOrDefault(c => c.Key == PriceReviewReason.BelowTarget)?.Count ?? 0,
            byReason.FirstOrDefault(c => c.Key == PriceReviewReason.SuggestedChanged)?.Count ?? 0);
        var filtered = reason is { } r ? open.Where(x => x.Reason == r) : open;
        var total = await filtered.CountAsync(cancellationToken);
        // O nome do motivo em ordem alfabética é a ordem de gravidade (BelowMinimum, BelowTarget, SuggestedChanged).
        var rows = await filtered.OrderBy(x => x.Reason).ThenByDescending(x => x.UpdatedAt).ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var itemIds = rows.Select(x => x.ItemId).Distinct().ToList();
        var names = (await items.FindAsync(itemIds, cancellationToken)).ToDictionary(i => i.Id);
        var prices = await listPrices.DefaultListPricesAsync(itemIds, cancellationToken);
        var canEdit = await permissions.HasPermissionAsync("catalog", "edit_price", cancellationToken);
        var seesCost = await permissions.HasPermissionAsync("catalog", "view_cost", cancellationToken)
            || await permissions.HasPermissionAsync("quotes", "view_cost", cancellationToken);
        var views = rows.Select(x =>
        {
            names.TryGetValue(x.ItemId, out var item);
            prices.TryGetValue(x.ItemId, out var listed);
            var current = listed?.Price;
            return new PriceReviewView(
                x.Id, x.ItemId, item?.Code ?? "—", item?.Name ?? "Item não encontrado", x.Reason, listed?.ProductId, listed?.PriceListName, current,
                x.PreviousSuggestedPrice, x.SuggestedPrice, x.MinimumPrice, seesCost ? x.ReferenceCost : null,
                seesCost ? MarginOf(current, x) : null, seesCost ? MarginOf(x.SuggestedPrice, x) : null,
                canEdit && listed is not null && x.SuggestedPrice is > 0m, x.OpenedAt, x.UpdatedAt);
        }).ToList();
        return new PriceReviewPage(views, page, pageSize, total, counts);
    }

    /// <summary>"Aplicar sugerido" (CA 11, 12 e 14): todos ou nenhum.</summary>
    public async Task<Result<PriceReviewDecided>> ApplyAsync(PriceReviewApplyInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!await permissions.HasPermissionAsync("catalog", "edit_price", cancellationToken))
        {
            return Forbidden();
        }

        // B2: elemento nulo ou valor negativo no lote é 422, não 500.
        if (input.Items is { } given && given.Any(i => i is null || i.ExpectedSuggestedPrice < 0m || i.ExpectedListPrice < 0m))
        {
            return InvalidBatch("Cada preço do lote precisa da revisão e de valores não negativos.");
        }

        if (await GuardAsync(input.Items?.Select(i => i.ReviewId).ToList(), cancellationToken) is { } denied)
        {
            return denied;
        }

        var requested = input.Items!.ToDictionary(i => i.ReviewId);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var requestedIds = requested.Keys.ToList();
        var reviews = await db.PriceReviews.Where(r => requestedIds.Contains(r.Id)).ToListAsync(cancellationToken);
        var stale = reviews.Where(r => r.Status != PriceReviewStatus.Open || r.SuggestedPrice != requested[r.Id].ExpectedSuggestedPrice).Count()
            + (requested.Count - reviews.Count);
        if (stale > 0)
        {
            return Changed(stale);
        }

        var prices = await listPrices.DefaultListPricesAsync(reviews.Select(r => r.ItemId).Distinct().ToList(), cancellationToken);
        var withoutPrice = reviews.Where(r => !prices.ContainsKey(r.ItemId) || r.SuggestedPrice is not > 0m).ToList();
        if (withoutPrice.Count > 0)
        {
            const string message = "Há item sem produto na tabela de preço padrão ou sem preço sugerido: use \"Manter preço\" nele.";
            return Error.Validation("no_list_price", message, new Dictionary<string, string[]> { ["items"] = [message] });
        }

        var byProduct = reviews.ToDictionary(r => prices[r.ItemId].ProductId);
        if (byProduct.Count != reviews.Count)
        {
            return Error.Validation("validation", "Duas revisões do mesmo produto no lote.");
        }

        var updates = reviews.Select(r => new ListPriceUpdate(prices[r.ItemId].ProductId, requested[r.Id].ExpectedListPrice, r.SuggestedPrice!.Value)).ToList();
        var applied = await listPrices.ApplyToDefaultAsync(updates, cancellationToken);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        if (applied.Value!.Count > 0)
        {
            return Changed(applied.Value.Count);
        }

        var now = clock.GetUtcNow();
        foreach (var review in reviews)
        {
            review.Status = PriceReviewStatus.Applied;
            review.AppliedPrice = review.SuggestedPrice;
            Decide(review, now);
        }

        return await CommitAsync(transaction, reviews.Count, cancellationToken);
    }

    /// <summary>"Manter preço" (CA 13): a tabela não muda.</summary>
    public async Task<Result<PriceReviewDecided>> KeepAsync(PriceReviewKeepInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await GuardAsync(input.ReviewIds?.ToList(), cancellationToken) is { } denied)
        {
            return denied;
        }

        var ids = input.ReviewIds!.ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var reviews = await db.PriceReviews.Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken);
        var stale = reviews.Count(r => r.Status != PriceReviewStatus.Open) + (ids.Count - reviews.Count);
        if (stale > 0)
        {
            return Changed(stale);
        }

        var now = clock.GetUtcNow();
        foreach (var review in reviews)
        {
            review.Status = PriceReviewStatus.Kept;
            Decide(review, now);
        }

        return await CommitAsync(transaction, reviews.Count, cancellationToken);
    }

    /// <summary>Permissão primeiro (nada é lido sem ela), depois o lote (1 a 500 ids distintos) e a política.</summary>
    private async Task<Error?> GuardAsync(List<Guid>? ids, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync("catalog", "edit_price", ct))
        {
            return Forbidden();
        }

        if (ids is null || ids.Count == 0 || ids.Count > PriceReviewRules.MaxBatch || ids.Distinct().Count() != ids.Count || ids.Contains(Guid.Empty))
        {
            return InvalidBatch($"Escolha de 1 a {PriceReviewRules.MaxBatch} preços, sem repetir.");
        }

        return await db.PricingPolicies.AsNoTracking().AnyAsync(ct) ? null : NotConfigured();
    }

    private static Error Forbidden() =>
        Error.Forbidden(Error.Codes.Forbidden, "Aplicar ou manter preço exige a permissão de alterar preço no Catálogo. Fale com o administrador.");

    private static Error InvalidBatch(string message) =>
        Error.Validation("validation", message, new Dictionary<string, string[]> { ["items"] = [message] });

    private void Decide(PriceReview review, DateTimeOffset now)
    {
        review.DecidedAt = now;
        review.DecidedBy = currentUser.UserId;
        review.UpdatedAt = now;
    }

    private async Task<Result<PriceReviewDecided>> CommitAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, int count, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Changed(count);
        }

        await transaction.CommitAsync(ct);
        return new PriceReviewDecided(count);
    }

    private static decimal? MarginOf(decimal? price, PriceReview review) =>
        price is { } p && review.ReferenceCost is { } cost ? PriceFormation.ContributionMargin(p, cost, review.VariablePct) : null;

    private static Error Changed(int count) => Error.Conflict(ChangedCode, count == 1
        ? "1 preço mudou depois que a lista foi aberta (custo, tabela ou outra pessoa decidiu). Confira e tente de novo."
        : $"{count.ToString(PtBr)} preços mudaram depois que a lista foi aberta (custo, tabela ou outra pessoa decidiu). Confira e tente de novo.");

    private static Error NotConfigured() => Error.Conflict("pricing_not_configured", "Configure a política de preço antes.");
}
