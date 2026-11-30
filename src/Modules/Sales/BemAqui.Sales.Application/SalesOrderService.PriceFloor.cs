using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// PRC-04: preço mínimo no pedido. O mínimo é da Precificação (<see cref="Pricing.Contracts.IMinimumPrices"/>), a comparação é a do
/// <see cref="PriceFloor"/> (líquido de desconto, com o desconto do pedido rateado). Abaixo do mínimo, confirmar exige <c>sales.approve</c> de quem não
/// pediu o preço (<see cref="SoleOwnerRule"/>: sem outro aprovador elegível, "Autoaprovado" e aviso ao Proprietário); o aplicativo nunca confirma.
/// </summary>
public sealed partial class SalesOrderService
{
    public const string PriceFloorApprovalCode = "price_floor_approval_required";
    public const string PriceFloorSegregationCode = "price_floor_segregation";
    public const string PriceFloorNotificationType = "sales.price_floor";
    public const string PriceFloorApprovalMessage = "Há itens abaixo do preço mínimo: peça a aprovação a quem aprova em Vendas.";
    public const string PriceFloorSegregationMessage = "Você pediu este preço: outra pessoa com aprovação em Vendas aprova.";
    public const string PriceFloorAppMessage = "Há itens abaixo do preço mínimo: o pedido aguarda a aprovação no ERP.";
    private const string ApprovePermission = "sales.approve";

    /// <summary>Grava o mínimo do momento em cada linha (nulo = sem mínimo; sem política, nada).</summary>
    private async Task ApplyMinimumsAsync(IReadOnlyList<SalesOrderLine> lines, CancellationToken ct)
    {
        var mins = await minimums.ForItemsAsync(lines.Select(l => l.ItemId).Distinct().ToList(), ct);
        foreach (var line in lines)
        {
            line.MinimumPrice = mins.TryGetValue(line.ItemId, out var min) ? min : null;
        }
    }

    /// <summary>Índices das linhas abaixo do mínimo (CA 3), com o desconto do pedido rateado.</summary>
    internal static IReadOnlyList<int> BelowLines(IReadOnlyList<SalesOrderLine> lines, decimal orderDiscount) =>
        PriceFloor.BelowLines(lines.Select(l => new PriceFloorLine(l.Quantity, l.UnitPrice, l.Discount, l.MinimumPrice)).ToList(), orderDiscount);

    /// <summary>Depois de gravar linhas (criar/editar): marca se ficou abaixo, apaga a aprovação (CA 9) e registra quem pediu o preço (CA 8).</summary>
    private static void MarkPriceFloor(SalesOrder order, IReadOnlyList<SalesOrderLine> lines, SalesOrderActor actor)
    {
        order.ClearPriceFloorApproval();
        order.BelowMinimum = BelowLines(lines, order.OrderDiscount).Count > 0;
        order.PriceFloorRequestedBy = order.BelowMinimum && !actor.IsApp ? actor.UserId : null;
    }

    /// <summary>
    /// Na confirmação (CA 6, 9 e 10): relê o mínimo; abaixo e sem aprovação que cubra as linhas, o aplicativo recebe 403 e a pessoa precisa de
    /// <c>sales.approve</c> e de não ter pedido o preço (salvo a <see cref="SoleOwnerRule"/>); passando, grava a aprovação de quem confirma.
    /// </summary>
    private async Task<Error?> PriceFloorGateAsync(SalesOrder order, IReadOnlyList<SalesOrderLine> lines, SalesOrderActor actor, CancellationToken ct)
    {
        var before = BelowLines(lines, order.OrderDiscount).ToHashSet();
        await ApplyMinimumsAsync(lines, ct);
        var below = BelowLines(lines, order.OrderDiscount);
        order.BelowMinimum = below.Count > 0;
        if (below.Count == 0)
        {
            return null;
        }

        // CA 9: o mínimo subiu e deixou outra linha abaixo: a aprovação não cobre mais.
        if (order.PriceFloorApprovedBy is not null && below.All(before.Contains))
        {
            return null;
        }

        order.ClearPriceFloorApproval();
        return await ApproveAsActorAsync(order, actor, ct);
    }

    /// <summary>Grava a aprovação de quem age (com a ação e a segregação conferidas); erro 403 quando não pode.</summary>
    private async Task<Error?> ApproveAsActorAsync(SalesOrder order, SalesOrderActor actor, CancellationToken ct)
    {
        if (actor.IsApp)
        {
            return Error.Forbidden(PriceFloorApprovalCode, PriceFloorAppMessage);
        }

        if (actor.UserId is not { } me || !await permissions.HasPermissionAsync(SaleService.Module, "approve", ct))
        {
            return Error.Forbidden(PriceFloorApprovalCode, PriceFloorApprovalMessage);
        }

        var self = order.PriceFloorRequestedBy == me;
        if (self && !await SoleOwnerRule.NoOtherEligibleAsync(users, ApprovePermission, me, [me], ct))
        {
            return Error.Forbidden(PriceFloorSegregationCode, PriceFloorSegregationMessage);
        }

        var now = clock.GetUtcNow();
        order.PriceFloorApprovedBy = me;
        order.PriceFloorApprovedAt = now;
        order.PriceFloorSelfApproved = self;
        Record(order, order.Status, "price_floor_approve", actor, self ? SoleOwnerRule.SelfApprovedLabel + ": preço abaixo do mínimo" : "Preço abaixo do mínimo aprovado", now);
        if (self)
        {
            foreach (var owner in (await users.OwnerIdsAsync(ct)).Where(o => o != me))
            {
                notifications.Notify(owner, PriceFloorNotificationType, $"Pedido {order.Number}: preço abaixo do mínimo autoaprovado.", Link(order.Id));
            }
        }
        else if (order.PriceFloorRequestedBy is { } requester)
        {
            notifications.Notify(requester, PriceFloorNotificationType, $"Pedido {order.Number}: preço abaixo do mínimo aprovado.", Link(order.Id));
        }

        return null;
    }

    /// <summary>
    /// "Pedir aprovação" (CA 7): rascunho com linha abaixo do mínimo e sem aprovação; grava quem pediu e quando e notifica quem aprova em Vendas (menos
    /// quem pediu). Pedir de novo sem mudança não duplica a notificação.
    /// </summary>
    public async Task<Result<SalesOrderDetail>> RequestPriceFloorApprovalAsync(Guid id, SalesOrderVersionInput input, SalesOrderActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var loaded = await LoadAsync(id, input.Version, actor, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var order = loaded.Value;
        if (order.Status != SalesOrderStatus.Draft || !order.BelowMinimum || order.PriceFloorApprovedBy is not null || actor.UserId is not { } me)
        {
            return Error.Conflict("price_floor_not_pending", "Este pedido não tem preço abaixo do mínimo para aprovar.");
        }

        var now = clock.GetUtcNow();
        var first = order.PriceFloorRequestedAt is null;
        order.PriceFloorRequestedBy = me;
        order.PriceFloorRequestedAt ??= now;
        order.UpdatedAt = now;
        if (first)
        {
            Record(order, order.Status, "price_floor_request", actor, "Aprovação do preço abaixo do mínimo pedida", now);
            foreach (var approver in (await users.UsersWithPermissionAsync(ApprovePermission, cancellationToken)).Where(u => u != me))
            {
                notifications.Notify(approver, PriceFloorNotificationType, $"Preço abaixo do mínimo para aprovar: pedido {order.Number}.", Link(order.Id));
            }
        }

        return await SaveAsync(order, cancellationToken);
    }

    /// <summary>"Aprovar preço" (CA 7 e 8): <c>sales.approve</c>, com a versão; quem pediu não aprova (salvo a <see cref="SoleOwnerRule"/>).</summary>
    public async Task<Result<SalesOrderDetail>> ApprovePriceFloorAsync(Guid id, SalesOrderVersionInput input, SalesOrderActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.IsApp)
        {
            return Error.Forbidden(PriceFloorApprovalCode, PriceFloorAppMessage);
        }

        var loaded = await LoadAsync(id, input.Version, actor, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var order = loaded.Value;
        if (order.Status != SalesOrderStatus.Draft || order.PriceFloorApprovedBy is not null)
        {
            return Error.Conflict("price_floor_not_pending", "Este pedido não tem preço abaixo do mínimo para aprovar.");
        }

        var lines = await db.SalesOrderLines.Where(l => l.OrderId == order.Id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        await ApplyMinimumsAsync(lines, cancellationToken);
        order.BelowMinimum = BelowLines(lines, order.OrderDiscount).Count > 0;
        if (!order.BelowMinimum)
        {
            return Error.Conflict("price_floor_not_pending", "Este pedido não tem preço abaixo do mínimo para aprovar.");
        }

        if (await ApproveAsActorAsync(order, actor, cancellationToken) is { } error)
        {
            return error;
        }

        order.UpdatedAt = clock.GetUtcNow();
        return await SaveAsync(order, cancellationToken);
    }

    private async Task<Result<SalesOrderDetail>> SaveAsync(SalesOrder order, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Stale();
        }

        return await DetailAsync(order.Id, ct) is { } detail ? detail : NotFound();
    }

    private SalesOrderPriceFloor? PriceFloorView(SalesOrder order, IReadOnlyList<SalesOrderLineView> lines, IReadOnlyDictionary<Guid, string> names)
    {
        var count = lines.Count(l => l.BelowMinimum);
        if (count == 0 && order.PriceFloorApprovedBy is null)
        {
            return null;
        }

        return new SalesOrderPriceFloor(count, order.PriceFloorRequestedBy is { } mine && mine == currentUser.UserId, order.PriceFloorRequestedBy is { } r ? names.GetValueOrDefault(r) : null, order.PriceFloorRequestedAt,
            order.PriceFloorApprovedBy is { } a ? names.GetValueOrDefault(a) : null, order.PriceFloorApprovedAt, order.PriceFloorSelfApproved);
    }
}
