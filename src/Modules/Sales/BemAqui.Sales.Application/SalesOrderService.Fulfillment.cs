using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// VND-02b-1: depois do pagamento. VND-02b-2: do separado, só pela nota (faturado) ou, com o parâmetro, "Enviar sem nota" (<see cref="WithoutInvoiceGuardAsync"/>). <c>Paid ──Separar──&gt; Picked ──Informar envio──&gt; Shipped ──Confirmar entrega──&gt; Delivered</c> e
/// <c>Picked ──Entregar no balcão──&gt; Delivered</c>. Separar <b>não mexe em estoque</b> (a baixa foi na venda). Toda transição trava o pedido, relê e
/// confere a máquina e o <c>xmin</c>: dois "Separar" ao mesmo tempo, só um passa e o outro recebe 409 <c>invalid_order_transition</c> (CA 4).
/// </summary>
public sealed partial class SalesOrderService
{
    public const string PickShortageCode = "pick_shortage";
    public const string PickAwaitingStockCode = "pick_awaiting_stock";
    public const string PickAwaitingStockMessage = "Aguarde a baixa de estoque da venda.";
    public const string PickLotRequiredCode = "pick_lot_required";
    public const string FulfilledByChannelCode = "order_fulfilled_by_channel";
    public const string FulfilledByChannelMessage = "Este pedido é entregue pelo canal: não há separação aqui.";
    public const int TrackingCodeMaxLength = 60;

    /// <summary>Parado há mais deste número de dias depois de pago (sem separar, enviar ou entregar): faixa âmbar; o dobro, vermelha.</summary>
    public const int StalledWarnDays = 2;

    /// <summary>"Separar" (CA 1, 2, 4 e 5, <c>sales.edit</c>): pago → separado, publica <see cref="OrderPicked"/>. Nenhum movimento de estoque.</summary>
    public async Task<Result<SalesOrderDetail>> PickAsync(Guid id, SalesOrderPickInput input, SalesOrderActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var loaded = await LoadForAsync(id, input.Version, SalesOrderAction.Pick, actor, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var order = loaded.Value;
        return await InTransactionAsync(order.Id, async () =>
        {
            // A trava do pedido já foi tomada: quem perdeu a corrida relê e cai na máquina (já separado: 409 invalid_order_transition).
            await db.Entry(order).ReloadAsync(cancellationToken);
            if (Guard(order, input.Version, SalesOrderAction.Pick) is { } error)
            {
                return error;
            }

            if (!SalesOrderRules.CanBePickedHere(order.Origin, FulfilledByChannel(order)))
            {
                return Error.Conflict(FulfilledByChannelCode, FulfilledByChannelMessage);
            }

            var lines = await db.SalesOrderLines.AsNoTracking().Where(l => l.OrderId == order.Id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
            if (await PickHoldAsync(order, cancellationToken) is { } hold)
            {
                return hold;
            }

            var shortages = await PickShortagesAsync(order, lines, cancellationToken);
            if (shortages.Values.Any(s => s > 0))
            {
                return Error.Conflict(PickShortageCode, ShortageReason(shortages.Count(s => s.Value > 0)));
            }

            var now = clock.GetUtcNow();
            order.Pick(now);
            Record(order, SalesOrderStatus.Paid, "pick", actor, null, now);
            events.Publish(new OrderPicked(order.Id, order.Number, order.Origin, order.SourceAppId, order.ExternalId, order.Status, order.Total, now));
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success(order.Id);
        }, cancellationToken);
    }

    /// <summary>"Informar envio" (CA 6, 8 e 9, <c>sales.edit</c>): separado → enviado, com a forma e o rastreio opcional; o rastreio fica fora do evento.</summary>
    public async Task<Result<SalesOrderDetail>> ShipAsync(Guid id, SalesOrderShipInput input, SalesOrderActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        if (input.ShippingMethod == SalesOrderShippingMethod.CounterPickup || !Enum.IsDefined(input.ShippingMethod))
        {
            return Field("shippingMethod", "Escolha entrega própria, transportadora ou correio. Para retirada do cliente, use \"Entregar no balcão\".");
        }

        var tracking = Clean(input.TrackingCode);
        if (tracking is { Length: > TrackingCodeMaxLength } || (tracking is not null && !tracking.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '/' or ' ')))
        {
            return Field("trackingCode", $"O código de rastreio tem até {TrackingCodeMaxLength} letras, números, hífen, ponto ou barra.");
        }

        if (ReasonError(input.WithoutInvoiceReason) is { } reasonError)
        {
            return reasonError;
        }

        var loaded = await LoadForAsync(id, input.Version, SalesOrderAction.Ship, actor, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var order = loaded.Value;
        return await InTransactionAsync(order.Id, async () =>
        {
            await db.Entry(order).ReloadAsync(cancellationToken);
            if (Guard(order, input.Version, SalesOrderAction.Ship) is { } error)
            {
                return error;
            }

            var from = order.Status;
            var reason = from == SalesOrderStatus.Picked ? Clean(input.WithoutInvoiceReason) : null;
            if (await WithoutInvoiceGuardAsync(order, actor, reason, cancellationToken) is { } refused)
            {
                return refused;
            }

            var now = clock.GetUtcNow();
            order.Ship(input.ShippingMethod, tracking, reason, now);
            Record(order, from, "ship", actor, WithoutInvoice(reason), now);
            events.Publish(new OrderShipped(order.Id, order.Number, order.Origin, order.SourceAppId, order.ExternalId, order.Status, order.Total, now, input.ShippingMethod));
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success(order.Id);
        }, cancellationToken);
    }

    /// <summary>
    /// "Confirmar entrega" (enviado → entregue, CA 6) ou "Entregar no balcão" (separado → entregue, CA 7), <c>sales.edit</c>; publica
    /// <see cref="OrderDelivered"/>.
    /// </summary>
    public async Task<Result<SalesOrderDetail>> DeliverAsync(Guid id, SalesOrderDeliverInput input, SalesOrderActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        if (ReasonError(input.WithoutInvoiceReason) is { } reasonError)
        {
            return reasonError;
        }

        var action = input.AtCounter ? SalesOrderAction.DeliverAtCounter : SalesOrderAction.Deliver;
        var loaded = await LoadForAsync(id, input.Version, action, actor, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var order = loaded.Value;
        return await InTransactionAsync(order.Id, async () =>
        {
            await db.Entry(order).ReloadAsync(cancellationToken);
            if (Guard(order, input.Version, action) is { } error)
            {
                return error;
            }

            var from = order.Status;
            var reason = from == SalesOrderStatus.Picked ? Clean(input.WithoutInvoiceReason) : null;
            if (await WithoutInvoiceGuardAsync(order, actor, reason, cancellationToken) is { } refused)
            {
                return refused;
            }

            var now = clock.GetUtcNow();
            order.Deliver(input.AtCounter, reason, now);
            Record(order, from, input.AtCounter ? "deliver_counter" : "deliver", actor, WithoutInvoice(reason), now);
            events.Publish(new OrderDelivered(order.Id, order.Number, order.Origin, order.SourceAppId, order.ExternalId, order.Status, order.Total, now,
                order.ShippingMethod ?? SalesOrderShippingMethod.CounterPickup));
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success(order.Id);
        }, cancellationToken);
    }

    /// <summary>
    /// Cancelamento vindo do canal (VND-02b-1 CA 12, MKT-00k1 CA 4), só por <b>caminho de sistema</b> (consumidor do canal, nunca rota HTTP): sem
    /// <c>sales.approve</c> e sem a caixa "Já devolvi" (o dinheiro é do canal), só para pedido de origem <c>Marketplace</c>; o autor na linha do tempo é o
    /// canal. Mesma regra de estorno do pago (venda estornada, devolução contra o título se houver). Enviado ou entregue: 409 (é devolução).
    /// </summary>
    internal async Task<Result<SalesOrderDetail>> CancelFromChannelAsync(Guid id, Guid? sourceAppId, string reason, string channelLabel, CancellationToken cancellationToken = default)
    {
        var why = reason?.Trim() ?? string.Empty;
        if (why.Length is < 3 or > 200)
        {
            return Field("reason", "Informe o motivo do cancelamento (de 3 a 200 caracteres).");
        }

        var order = await db.SalesOrders.FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null || order.SourceAppId != sourceAppId)
        {
            return NotFound();
        }

        if (order.Origin != SalesOrderOrigin.Marketplace)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Só o pedido de marketplace é cancelado pelo canal.");
        }

        var system = new SalesOrderActor(order.Origin, null);
        var label = Cut(string.IsNullOrWhiteSpace(channelLabel) ? "Canal" : channelLabel.Trim(), 120);
        var result = await CancelCoreAsync(order, why, order.Version, system, label, cancellationToken);
        if (result.IsFailure && result.Error!.Code == Stale().Code)
        {
            // O canal não tem tela para "Recarregar": relê o pedido e tenta uma vez de novo (a máquina decide se ainda cabe cancelar).
            await db.Entry(order).ReloadAsync(cancellationToken);
            result = await CancelCoreAsync(order, why, order.Version, system, label, cancellationToken);
        }

        return result;
    }

    /// <summary>Lê o pedido para uma transição: 404 (inclusive de outro tenant); fora da máquina, 409 da transição; versão velha, 409 "Recarregar".</summary>
    private async Task<Result<SalesOrder>> LoadForAsync(Guid id, uint version, SalesOrderAction action, SalesOrderActor actor, CancellationToken ct)
    {
        var order = await db.SalesOrders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null || (actor.IsApp && order.SourceAppId != actor.SourceAppId))
        {
            return NotFound();
        }

        return Guard(order, version, action) is { } error ? error : order;
    }

    /// <summary>Máquina primeiro (o perdedor da corrida vê "já está separado"), depois o <c>xmin</c>.</summary>
    private static Error? Guard(SalesOrder order, uint version, SalesOrderAction action) =>
        !SalesOrderRules.Can(order.Status, action) ? InvalidTransition(order, action) : order.Version != version ? Stale() : null;

    /// <summary>Gancho do CA 5: o pedido sem movimento de estoque (MKT-00i2, despachado pelo centro de quem vendeu) não é separado aqui.</summary>
    private static bool FulfilledByChannel(SalesOrder order) => order.WithoutStockMovement;

    private static Error? ReasonError(string? reason) =>
        Clean(reason) is { } text && (text.Length is < 3 or > 200 || SaleRules.LooksLikeCardNumber(text))
            ? Field("withoutInvoiceReason", "O motivo de seguir sem nota tem de 3 a 200 caracteres.")
            : null;

    private static string? WithoutInvoice(string? reason) => reason is null ? null : "Sem nota: " + reason;

    private static string ShortageReason(int lines) =>
        $"Falta saldo de {lines} {(lines == 1 ? "item" : "itens")} no local do pedido. O pedido pago tem prioridade na próxima entrada: dê entrada no estoque para separar.";

    /// <summary>
    /// Falta por linha (CA 2): a parte da baixa da venda que não saiu por falta de saldo (PDV-05), distribuída pelas linhas na ordem; a linha de kit
    /// leva os kits que a falta dos componentes impede. Sem venda ou sem baixa ainda, nenhuma falta.
    /// </summary>
    private async Task<Dictionary<Guid, decimal>> PickShortagesAsync(SalesOrder order, IReadOnlyList<SalesOrderLine> lines, CancellationToken ct)
    {
        var result = lines.ToDictionary(l => l.Id, _ => 0m);
        if (order.SaleId is not { } saleId)
        {
            return result;
        }

        var missing = (await db.SaleStockPostings.AsNoTracking()
                .Where(p => p.SaleId == saleId && (p.Status == SaleStockPostingStatus.Shortfall || (p.Status == SaleStockPostingStatus.Posted && p.ShortfallQuantity > 0)))
                // A falta estacionada inteira (canal sem caixa) não tem quantidade de falta: falta tudo; a parcial (caixa, pedido pago fora) diz quanto.
                .Select(p => new { p.ItemId, Missing = p.Status == SaleStockPostingStatus.Shortfall && p.ShortfallQuantity == 0 ? p.Quantity : p.ShortfallQuantity })
                .ToListAsync(ct))
            .GroupBy(p => p.ItemId).ToDictionary(g => g.Key, g => g.Sum(p => p.Missing));
        if (missing.Count == 0)
        {
            return result;
        }

        var kitOf = await kits.ForItemsAsync(lines.Select(l => l.ItemId).Distinct().ToList(), ct);
        foreach (var line in lines)
        {
            decimal shortage;
            if (kitOf.TryGetValue(line.ItemId, out var kit))
            {
                shortage = kit.Components.Where(c => c.Quantity > 0 && missing.GetValueOrDefault(c.ItemId) > 0)
                    .Select(c => Math.Ceiling(missing[c.ItemId] / c.Quantity)).DefaultIfEmpty(0m).Max();
            }
            else
            {
                shortage = missing.GetValueOrDefault(line.ItemId);
                missing[line.ItemId] = Math.Max(0m, shortage - line.Quantity);
            }

            result[line.Id] = Math.Min(line.Quantity, shortage);
        }

        return result;
    }

    /// <summary>
    /// Impedimento de separar que não é falta de saldo: a venda ainda não tem linha de baixa (o outbox não rodou) ou há baixa <c>Blocked</c> (item com lote ou
    /// série, que pede o lote/série na baixa da venda). Pedido sem venda não tem impedimento aqui.
    /// </summary>
    private async Task<Error?> PickHoldAsync(SalesOrder order, CancellationToken ct)
    {
        if (order.SaleId is not { } saleId)
        {
            return null;
        }

        var statuses = await db.SaleStockPostings.AsNoTracking().Where(p => p.SaleId == saleId).Select(p => p.Status).Distinct().ToListAsync(ct);
        if (statuses.Count == 0)
        {
            return Error.Conflict(PickAwaitingStockCode, PickAwaitingStockMessage);
        }

        return statuses.Contains(SaleStockPostingStatus.Blocked)
            ? Error.Conflict(PickLotRequiredCode, $"Informe o lote ou a série na baixa da venda {order.Number}.")
            : null;
    }

    /// <summary>Aba Entrega: forma, rastreio, motivo, datas e se "Separar" vale agora (com o motivo quando não vale).</summary>
    private static SalesOrderFulfillment Fulfillment(SalesOrder order, Dictionary<Guid, decimal> shortages, Error? hold)
    {
        string? blocked = null;
        if (order.Status == SalesOrderStatus.Paid)
        {
            var shortLines = shortages.Count(s => s.Value > 0);
            blocked = !SalesOrderRules.CanBePickedHere(order.Origin, FulfilledByChannel(order)) ? FulfilledByChannelMessage : hold is not null ? hold.Message : shortLines > 0 ? ShortageReason(shortLines) : null;
        }

        return new SalesOrderFulfillment(order.ShippingMethod, order.TrackingCode, order.ShippedWithoutInvoiceReason, order.PickedAt, order.ShippedAt, order.DeliveredAt,
            order.Status == SalesOrderStatus.Paid && blocked is null, blocked);
    }
}
