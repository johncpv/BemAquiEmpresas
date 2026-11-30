using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// PRC-04: preço mínimo no orçamento. O mínimo é da Precificação (<see cref="Pricing.Contracts.IMinimumPrices"/>, pelo item da linha); a comparação é a
/// do <see cref="PriceFloor"/> (o orçamento não tem desconto: o preço da linha é o líquido). Abaixo do mínimo, enviar e aprovar exigem
/// <c>quotes.approve</c> de quem não pediu o preço (<see cref="SoleOwnerRule"/>: sem outro aprovador elegível, "Autoaprovado" e aviso ao Proprietário).
/// </summary>
public sealed partial class QuoteService
{
    public const string PriceFloorApprovalCode = "price_floor_approval_required";
    public const string PriceFloorSegregationCode = "price_floor_segregation";
    public const string PriceFloorNotificationType = "quotes.price_floor";
    public const string PriceFloorApprovalMessage = "Há itens abaixo do preço mínimo: peça a aprovação a quem aprova orçamentos.";
    public const string PriceFloorSegregationMessage = "Você pediu este preço: outra pessoa com aprovação de orçamentos aprova.";
    private const string ApprovePermission = "quotes.approve";

    public static string Link(Guid quoteId) => "/app/orcamentos/" + quoteId;

    /// <summary>Linhas abaixo do mínimo (CA 3): preço da linha menor que o mínimo gravado.</summary>
    internal static IReadOnlyList<int> BelowLines(IReadOnlyList<QuoteItem> lines) =>
        PriceFloor.BelowLines(lines.Select(l => new PriceFloorLine(l.Quantity, l.UnitPrice, 0m, l.MinimumPrice)).ToList());

    /// <summary>Grava o mínimo do momento nas linhas com item (CA 2); linha sem item não tem mínimo.</summary>
    private async Task ApplyMinimumsAsync(IReadOnlyList<QuoteItem> lines, CancellationToken ct)
    {
        var mins = await minimums.ForItemsAsync(lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList(), ct);
        foreach (var line in lines)
        {
            var min = line.ItemId is { } item && mins.TryGetValue(item, out var value) ? value : (decimal?)null;
            if (line.MinimumPrice != min)
            {
                line.MinimumPrice = min;
            }
        }
    }

    /// <summary>
    /// Depois de mexer nas linhas (pelo <c>RecalculateAsync</c>): relê o mínimo, marca se ficou abaixo e, se preço, quantidade, mínimo ou o conjunto de
    /// linhas mudou, apaga a aprovação (CA 9) e registra quem pediu o preço (CA 8).
    /// </summary>
    private async Task MarkPriceFloorAsync(Quote quote, IReadOnlyList<QuoteItem> lines, CancellationToken ct)
    {
        await ApplyMinimumsAsync(lines, ct);
        var changed = db.QuoteItems.Local.Any(i => i.QuoteId == quote.Id && (db.Entry(i).State is EntityState.Added or EntityState.Deleted
            || db.Entry(i).Property(x => x.UnitPrice).IsModified || db.Entry(i).Property(x => x.Quantity).IsModified || db.Entry(i).Property(x => x.MinimumPrice).IsModified));
        var below = BelowLines(lines).Count > 0;
        if (!changed && below == quote.BelowMinimum)
        {
            return;
        }

        quote.ClearPriceFloorApproval();
        quote.BelowMinimum = below;
        quote.PriceFloorRequestedBy = below ? currentUser.UserId : null;
    }

    /// <summary>
    /// No envio e na aprovação (CA 5, 8 e 9): relê o mínimo; abaixo e sem aprovação que cubra as linhas, precisa de <c>quotes.approve</c> de quem não
    /// pediu (salvo a <see cref="SoleOwnerRule"/>), e grava a aprovação de quem age. Quem chama grava (SaveChanges).
    /// </summary>
    internal async Task<Error?> PriceFloorGateAsync(Quote quote, CancellationToken ct)
    {
        var lines = await db.QuoteItems.Where(i => i.QuoteId == quote.Id).OrderBy(i => i.Sequence).ToListAsync(ct);
        var before = BelowLines(lines).ToHashSet();
        await ApplyMinimumsAsync(lines, ct);
        var below = BelowLines(lines);
        quote.BelowMinimum = below.Count > 0;
        if (below.Count == 0 || (quote.PriceFloorApprovedBy is not null && below.All(before.Contains)))
        {
            return null;
        }

        quote.ClearPriceFloorApproval();
        return await ApprovePriceFloorAsCurrentAsync(quote, ct);
    }

    private async Task<Error?> ApprovePriceFloorAsCurrentAsync(Quote quote, CancellationToken ct)
    {
        if (currentUser.UserId is not { } me || !await permissions.HasPermissionAsync("quotes", "approve", ct))
        {
            return Error.Forbidden(PriceFloorApprovalCode, PriceFloorApprovalMessage);
        }

        var self = quote.PriceFloorRequestedBy == me;
        if (self && !await SoleOwnerRule.NoOtherEligibleAsync(users, ApprovePermission, me, [me], ct))
        {
            return Error.Forbidden(PriceFloorSegregationCode, PriceFloorSegregationMessage);
        }

        quote.PriceFloorApprovedBy = me;
        quote.PriceFloorApprovedAt = clock.GetUtcNow();
        quote.PriceFloorSelfApproved = self;
        var label = $"Orçamento {quote.Number} rev. {quote.Revision}";
        if (self)
        {
            foreach (var owner in (await users.OwnerIdsAsync(ct)).Where(o => o != me))
            {
                notifications.Notify(owner, PriceFloorNotificationType, $"{label}: preço abaixo do mínimo autoaprovado.", Link(quote.Id));
            }
        }
        else if (quote.PriceFloorRequestedBy is { } requester)
        {
            notifications.Notify(requester, PriceFloorNotificationType, $"{label}: preço abaixo do mínimo aprovado.", Link(quote.Id));
        }

        return null;
    }

    /// <summary>"Pedir aprovação" (CA 7): rascunho abaixo do mínimo e sem aprovação; notifica quem aprova orçamentos (menos quem pediu), uma vez.</summary>
    public async Task<Result<QuoteDetail>> RequestPriceFloorApprovalAsync(Guid id, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        if (!quote.BelowMinimum || quote.PriceFloorApprovedBy is not null || currentUser.UserId is not { } me)
        {
            return NotPending();
        }

        var first = quote.PriceFloorRequestedAt is null;
        quote.PriceFloorRequestedBy = me;
        quote.PriceFloorRequestedAt ??= clock.GetUtcNow();
        if (first)
        {
            foreach (var approver in (await users.UsersWithPermissionAsync(ApprovePermission, cancellationToken)).Where(u => u != me))
            {
                notifications.Notify(approver, PriceFloorNotificationType, $"Preço abaixo do mínimo para aprovar: orçamento {quote.Number} rev. {quote.Revision}.", Link(quote.Id));
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(quote, cancellationToken);
    }

    /// <summary>"Aprovar preço" (CA 7 e 8): <c>quotes.approve</c>, com a versão; quem pediu não aprova (salvo a <see cref="SoleOwnerRule"/>).</summary>
    public async Task<Result<QuoteDetail>> ApprovePriceFloorAsync(Guid id, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        if (quote.PriceFloorApprovedBy is not null)
        {
            return NotPending();
        }

        var lines = await db.QuoteItems.Where(i => i.QuoteId == quote.Id).OrderBy(i => i.Sequence).ToListAsync(cancellationToken);
        await ApplyMinimumsAsync(lines, cancellationToken);
        quote.BelowMinimum = BelowLines(lines).Count > 0;
        if (!quote.BelowMinimum)
        {
            return NotPending();
        }

        if (await ApprovePriceFloorAsCurrentAsync(quote, cancellationToken) is { } error)
        {
            return error;
        }

        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(quote, cancellationToken);
    }

    private static Error NotPending() => Error.Conflict("price_floor_not_pending", "Este orçamento não tem preço abaixo do mínimo para aprovar.");

    private async Task<QuotePriceFloor?> PriceFloorViewAsync(Quote quote, int belowCount, CancellationToken ct)
    {
        if (belowCount == 0 && quote.PriceFloorApprovedBy is null)
        {
            return null;
        }

        async Task<string?> Name(Guid? id) => id is { } u ? await users.DisplayNameAsync(u, ct) ?? "Usuário" : null;
        return new QuotePriceFloor(belowCount, quote.PriceFloorRequestedBy is { } r && r == currentUser.UserId, await Name(quote.PriceFloorRequestedBy), quote.PriceFloorRequestedAt,
            await Name(quote.PriceFloorApprovedBy), quote.PriceFloorApprovedAt, quote.PriceFloorSelfApproved);
    }
}
