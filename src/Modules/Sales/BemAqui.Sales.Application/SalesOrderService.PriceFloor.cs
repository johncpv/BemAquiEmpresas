using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// PRC-04: preço mínimo no pedido. O mínimo é da Precificação (<see cref="Pricing.Contracts.IMinimumPrices"/>), a comparação é a do
/// <see cref="PriceFloor"/> (líquido de desconto, com o desconto do pedido rateado). Abaixo do mínimo, confirmar exige <c>sales.approve</c> de quem não
/// gravou o preço nem pediu a aprovação no ciclo (<see cref="SoleOwnerRule"/>: sem outro aprovador elegível, "Autoaprovado" e aviso ao Proprietário);
/// o aplicativo nunca confirma.
/// </summary>
public sealed partial class SalesOrderService
{
    public const string PriceFloorApprovalCode = "price_floor_approval_required";
    public const string PriceFloorSegregationCode = "price_floor_segregation";
    public const string PriceFloorNotificationType = "sales.price_floor";
    public const string PriceFloorApprovalMessage = "Há itens abaixo do preço mínimo: peça a aprovação a quem aprova em Vendas.";
    public const string PriceFloorSegregationMessage = "Você pediu este preço: outra pessoa com aprovação em Vendas aprova.";
    public const string PriceFloorAppMessage = "Há itens abaixo do preço mínimo: o pedido aguarda a aprovação no ERP.";

    /// <summary>Linha do tempo: uma pessoa gravou linhas abaixo do mínimo (entra no conjunto de quem não aprova, revisão de segurança A1).</summary>
    public const string PriceFloorBelowAction = "price_floor_below";
    public const string PriceFloorRequestAction = "price_floor_request";
    public const string PriceFloorApproveAction = "price_floor_approve";
    private const string ApprovePermission = "sales.approve";

    /// <summary>Avisos do preço mínimo que só saem depois de gravar o pedido (revisão de segurança B4).</summary>
    private readonly List<(Guid User, string Title, string Link, string Key)> _floorNotices = [];

    /// <summary>Grava o mínimo do momento em cada linha (nulo = sem mínimo; sem política, nada).</summary>
    private async Task ApplyMinimumsAsync(IReadOnlyList<SalesOrderLine> lines, CancellationToken ct)
    {
        var mins = await minimums.ForItemsAsync(lines.Select(l => l.ItemId).Distinct().ToList(), ct);
        foreach (var line in lines)
        {
            line.MinimumPrice = mins.TryGetValue(line.ItemId, out var min) ? min : null;
        }
    }

    private static List<PriceFloorLine> FloorLines(IReadOnlyList<SalesOrderLine> lines) =>
        lines.Select(l => new PriceFloorLine(l.Quantity, l.UnitPrice, l.Discount, l.MinimumPrice)).ToList();

    /// <summary>Índices das linhas abaixo do mínimo (CA 3), com o desconto do pedido rateado.</summary>
    internal static IReadOnlyList<int> BelowLines(IReadOnlyList<SalesOrderLine> lines, decimal orderDiscount) => PriceFloor.BelowLines(FloorLines(lines), orderDiscount);

    /// <summary>Líquido da unidade guardado na aprovação (6 casas, o mesmo arredondamento na comparação).</summary>
    private static decimal Net6(decimal net) => Math.Round(net, 6, MidpointRounding.AwayFromZero);

    /// <summary>Revisão de segurança A1/B2: produto, quantidade, preço e desconto iguais, na mesma ordem (o desconto do pedido o chamador compara).</summary>
    internal static bool SameTerms(IReadOnlyList<SalesOrderLine> before, IReadOnlyList<SalesOrderLine> after) =>
        before.Count == after.Count && before.Zip(after).All(p => p.First.ProductId == p.Second.ProductId && p.First.Quantity == p.Second.Quantity
            && p.First.UnitPrice == p.Second.UnitPrice && p.First.Discount == p.Second.Discount);

    private static void ClearApproval(SalesOrder order, IEnumerable<SalesOrderLine> lines)
    {
        order.ClearPriceFloorApproval();
        foreach (var line in lines)
        {
            line.ApprovedNetPrice = null;
        }
    }

    /// <summary>
    /// Depois de gravar linhas com mudança de preço, quantidade ou desconto (criar/editar): apaga a aprovação (CA 9), marca se ficou abaixo e registra
    /// quem gravou abaixo do mínimo (CA 8). Quem pediu primeiro continua sendo o pedinte do ciclo; o ciclo recomeça depois de uma aprovação.
    /// </summary>
    private void MarkPriceFloor(SalesOrder order, IReadOnlyList<SalesOrderLine> lines, SalesOrderActor actor, DateTimeOffset now)
    {
        var hadApproval = order.PriceFloorApprovedBy is not null;
        ClearApproval(order, lines);
        order.BelowMinimum = BelowLines(lines, order.OrderDiscount).Count > 0;
        if (!order.BelowMinimum)
        {
            order.PriceFloorRequestedBy = null;
            return;
        }

        if (hadApproval)
        {
            order.PriceFloorRequestedBy = null;
        }

        if (!actor.IsApp && actor.UserId is { } me)
        {
            order.PriceFloorRequestedBy ??= me;
            Record(order, order.Status, PriceFloorBelowAction, actor, "Preço abaixo do mínimo gravado", now);
        }
    }

    /// <summary>
    /// Revisão de segurança A1: quem não aprova é todo mundo que gravou linhas abaixo do mínimo ou pediu a aprovação desde a última aprovação (pela linha
    /// do tempo), mais o pedinte do ciclo.
    /// </summary>
    public static HashSet<Guid> Involved(IEnumerable<(string Action, Guid? ActorId, DateTimeOffset At)> timeline, Guid? requestedBy)
    {
        var rows = timeline.Where(t => t.Action is PriceFloorBelowAction or PriceFloorRequestAction or PriceFloorApproveAction).ToList();
        var lastApproval = rows.Where(t => t.Action == PriceFloorApproveAction).Select(t => t.At).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        var set = rows.Where(t => t.Action != PriceFloorApproveAction && t.At > lastApproval).Select(t => t.ActorId).OfType<Guid>().ToHashSet();
        if (requestedBy is { } r)
        {
            set.Add(r);
        }

        return set;
    }

    private async Task<HashSet<Guid>> InvolvedAsync(SalesOrder order, CancellationToken ct)
    {
        var saved = await db.SalesOrderTransitions.AsNoTracking()
            .Where(t => t.OrderId == order.Id && (t.Action == PriceFloorBelowAction || t.Action == PriceFloorRequestAction || t.Action == PriceFloorApproveAction))
            .Select(t => new { t.Action, t.ActorId, t.At }).ToListAsync(ct);
        var pending = db.SalesOrderTransitions.Local.Where(t => t.OrderId == order.Id).Select(t => new { t.Action, t.ActorId, t.At });
        return Involved(saved.Concat(pending).Select(t => (t.Action, t.ActorId, t.At)), order.PriceFloorRequestedBy);
    }

    /// <summary>
    /// Na confirmação (CA 6, 9 e 10; revisão M1): relê o mínimo; a aprovação só cobre se nada foi reprecificado e cada linha abaixo tem líquido igual ou
    /// maior que o aprovado. Sem cobertura, o aplicativo recebe 403 e a pessoa precisa de <c>sales.approve</c> e de não estar entre os envolvidos (salvo a
    /// <see cref="SoleOwnerRule"/>); passando, grava a aprovação de quem confirma.
    /// </summary>
    private async Task<Error?> PriceFloorGateAsync(SalesOrder order, List<SalesOrderLine> lines, SalesOrderActor actor, bool repriced, CancellationToken ct)
    {
        await ApplyMinimumsAsync(lines, ct);
        var below = BelowLines(lines, order.OrderDiscount);
        order.BelowMinimum = below.Count > 0;
        if (below.Count == 0)
        {
            return null;
        }

        var nets = PriceFloor.NetUnitPrices(FloorLines(lines), order.OrderDiscount);
        var covered = order.PriceFloorApprovedBy is not null && !repriced
            && below.All(i => lines[i].ApprovedNetPrice is { } approved && Net6(nets[i]) >= approved);
        if (covered)
        {
            return null;
        }

        ClearApproval(order, lines);
        return await ApproveAsActorAsync(order, lines, actor, ct);
    }

    /// <summary>Grava a aprovação de quem age (com a ação e a segregação conferidas) e o líquido aprovado por linha; erro 403 quando não pode.</summary>
    private async Task<Error?> ApproveAsActorAsync(SalesOrder order, List<SalesOrderLine> lines, SalesOrderActor actor, CancellationToken ct)
    {
        if (actor.IsApp)
        {
            return Error.Forbidden(PriceFloorApprovalCode, PriceFloorAppMessage);
        }

        if (actor.UserId is not { } me || !await permissions.HasPermissionAsync(SaleService.Module, "approve", ct))
        {
            return Error.Forbidden(PriceFloorApprovalCode, PriceFloorApprovalMessage);
        }

        var involved = await InvolvedAsync(order, ct);
        var self = involved.Contains(me);
        if (self && !await SoleOwnerRule.NoOtherEligibleAsync(users, ApprovePermission, me, involved, ct))
        {
            return Error.Forbidden(PriceFloorSegregationCode, PriceFloorSegregationMessage);
        }

        var now = clock.GetUtcNow();
        order.PriceFloorApprovedBy = me;
        order.PriceFloorApprovedAt = now;
        order.PriceFloorSelfApproved = self;
        var nets = PriceFloor.NetUnitPrices(FloorLines(lines), order.OrderDiscount);
        var below = BelowLines(lines, order.OrderDiscount).ToHashSet();
        for (var i = 0; i < lines.Count; i++)
        {
            lines[i].ApprovedNetPrice = below.Contains(i) ? Net6(nets[i]) : null;
        }

        Record(order, order.Status, PriceFloorApproveAction, actor, self ? SoleOwnerRule.SelfApprovedLabel + ": preço abaixo do mínimo" : "Preço abaixo do mínimo aprovado", now);
        var key = $"sales.price_floor:{order.Id:N}:{now.UtcTicks}";
        if (self)
        {
            foreach (var owner in (await users.OwnerIdsAsync(ct)).Where(o => o != me))
            {
                _floorNotices.Add((owner, $"Pedido {order.Number}: preço abaixo do mínimo autoaprovado.", Link(order.Id), key));
            }
        }
        else if (order.PriceFloorRequestedBy is { } requester)
        {
            _floorNotices.Add((requester, $"Pedido {order.Number}: preço abaixo do mínimo aprovado.", Link(order.Id), key));
        }

        return null;
    }

    /// <summary>Revisão B4: os avisos da aprovação saem só depois do pedido gravado (falhou, nada sai).</summary>
    private async Task FlushFloorNoticesAsync(bool saved, CancellationToken ct)
    {
        var notices = _floorNotices.ToList();
        _floorNotices.Clear();
        if (!saved)
        {
            return;
        }

        foreach (var (user, title, link, key) in notices)
        {
            await notifications.NotifyOnceAsync(user, PriceFloorNotificationType, title, link, key, ct);
        }
    }

    /// <summary>
    /// "Pedir aprovação" (CA 7): rascunho com linha abaixo do mínimo e sem aprovação; grava quem pediu (o primeiro do ciclo fica) e quando e notifica quem
    /// aprova em Vendas (menos quem pediu). Pedir de novo sem mudança não duplica a notificação; outra pessoa pedindo entra no conjunto de quem não aprova.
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
        var known = (await InvolvedAsync(order, cancellationToken)).Contains(me);
        order.PriceFloorRequestedBy ??= me;
        order.PriceFloorRequestedAt ??= now;
        order.UpdatedAt = now;
        if (first || !known)
        {
            Record(order, order.Status, PriceFloorRequestAction, actor, "Aprovação do preço abaixo do mínimo pedida", now);
        }

        if (first)
        {
            foreach (var approver in (await users.UsersWithPermissionAsync(ApprovePermission, cancellationToken)).Where(u => u != me))
            {
                notifications.Notify(approver, PriceFloorNotificationType, $"Preço abaixo do mínimo para aprovar: pedido {order.Number}.", Link(order.Id));
            }
        }

        return await SaveAsync(order, cancellationToken);
    }

    /// <summary>"Aprovar preço" (CA 7 e 8): <c>sales.approve</c>, com a versão; quem gravou ou pediu no ciclo não aprova (salvo a <see cref="SoleOwnerRule"/>).</summary>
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

        if (await ApproveAsActorAsync(order, lines, actor, cancellationToken) is { } error)
        {
            _floorNotices.Clear();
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
            await FlushFloorNoticesAsync(saved: false, ct);
            return Stale();
        }

        await FlushFloorNoticesAsync(saved: true, ct);
        return await DetailAsync(order.Id, ct) is { } detail ? detail : NotFound();
    }

    /// <summary>
    /// Revisão M6 (oráculo do mínimo pela API de integração): o <c>UnitPrice</c> do aplicativo é ignorado (o preço é sempre o da tabela), e o
    /// <c>priceNeedsApproval</c> só aparece com o desconto dentro do limite do aplicativo; acima dele o pedido já aguarda a aprovação do desconto e o
    /// aplicativo não fica sabendo se também passou do mínimo. Assim a sondagem do mínimo fica presa à faixa de desconto que o aplicativo já pode dar.
    /// </summary>
    public static bool AppSeesPriceFloor(IReadOnlyCollection<SalesOrderProblem> problems) =>
        problems.Contains(SalesOrderProblem.BelowMinimum) && !problems.Contains(SalesOrderProblem.DiscountNeedsApproval);

    /// <summary>Revisão M2: o valor do mínimo só para quem vê a Precificação ou o custo das vendas; os demais recebem só o booleano.</summary>
    private async Task<bool> CanSeeMinimumAsync(CancellationToken ct) =>
        await permissions.HasPermissionAsync("pricing", "view", ct) || await permissions.HasPermissionAsync(SaleService.Module, "view_cost", ct);

    private SalesOrderPriceFloor? PriceFloorView(SalesOrder order, IReadOnlyList<SalesOrderLineView> lines, IReadOnlyDictionary<Guid, string> names, HashSet<Guid> involved)
    {
        var count = lines.Count(l => l.BelowMinimum);
        if (count == 0 && order.PriceFloorApprovedBy is null)
        {
            return null;
        }

        return new SalesOrderPriceFloor(count, currentUser.UserId is { } me && involved.Contains(me), order.PriceFloorRequestedBy is { } r ? names.GetValueOrDefault(r) : null,
            order.PriceFloorRequestedAt, order.PriceFloorApprovedBy is { } a ? names.GetValueOrDefault(a) : null, order.PriceFloorApprovedAt, order.PriceFloorSelfApproved);
    }
}
