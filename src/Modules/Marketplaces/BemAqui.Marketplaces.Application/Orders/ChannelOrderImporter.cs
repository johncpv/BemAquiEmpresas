using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Conta dona do pedido, como a importação a lê (sem rastreamento).</summary>
public sealed record ChannelOrderAccount(
    Guid Id, string Channel, string SellerId, bool ImportOrdersEnabled, DateTimeOffset? ImportOrdersEnabledAt, Guid? StoreId, Guid? StockLocationId);

/// <summary>Ponto de falha injetável entre os passos da importação (só os testes de retomada o usam; em produção não faz nada).</summary>
public interface IChannelOrderImportCheckpoint
{
    Task ReachedAsync(string step, CancellationToken cancellationToken);
}

public sealed class NoChannelOrderImportCheckpoint : IChannelOrderImportCheckpoint
{
    public Task ReachedAsync(string step, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Nomes dos passos da importação (falha injetada nos testes).</summary>
public static class ChannelOrderImportSteps
{
    public const string Mirror = "mirror";
    public const string Buyer = "buyer";
    public const string SalesOrder = "sales_order";
    public const string Finish = "finish";
}

/// <summary>
/// Importação de um pedido relido (MKT-00j1, fluxo 03 §8) em passos, cada um com a sua gravação e o seu desfazer no contexto:
/// <list type="number">
/// <item>espelho (upsert pelo único (conta, id)); mesmo hash e estado final: nada muda (CA 7). Anterior à chave, carrinho, centro do canal, cancelado, linha sem
/// vínculo e chave longa ficam só no espelho, com a pendência (CA 3, 8 e 14);</item>
/// <item>comprador provisório (Parties) e pedido de venda pelo <see cref="IExternallyPaidOrders"/> com a chave <c>&lt;canal&gt;:&lt;conta&gt;:&lt;id&gt;</c>: a reserva vai
/// na mesma transação do pedido (CA 8, 11 e 12); o Vendas devolve o já existente na retomada;</item>
/// <item>espelho importado com as pendências de falta de saldo e preço abaixo do mínimo e o evento <see cref="ChannelOrderImported"/> (CA 13 e 15).</item>
/// </list>
/// Erro em qualquer passo desfaz aquele passo e sobe: a fila tenta de novo com espera crescente e a execução seguinte retoma do ponto certo (CA 16). Nada aqui
/// emite nota, cria título, baixa recebível ou mexe no canal (CA 19).
/// </summary>
public sealed class ChannelOrderImporter(
    IMarketplacesDb db,
    IChannelBuyers buyers,
    IExternallyPaidOrders salesOrders,
    ISellableProducts products,
    IPriceResolver prices,
    IMinimumPrices minimums,
    IChannelHealth health,
    IEventPublisher events,
    IChannelOrderImportCheckpoint checkpoint,
    ISalesOrderLookup salesLookup,
    TimeProvider clock)
{
    public const string ActorLabel = "Importação do canal";
    public const string MissingBuyerId = "sem-id";
    private static readonly TimeSpan UnpaidHold = TimeSpan.FromDays(29);
    private static readonly TimeSpan ShipByLimit = TimeSpan.FromDays(120);

    public async Task ImportAsync(ChannelOrderAccount account, ChannelOrderSnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(snapshot);
        var key = ChannelOrderKey.Build(account.Channel, account.SellerId, snapshot.ExternalId);

        // Passo 1: espelho (e a adoção do pedido de venda que já existe pela chave, revisão M1).
        var order = await MirrorAsync(account, snapshot, key, cancellationToken);
        if (order is null)
        {
            return;
        }

        if (order.ImportState == ChannelOrderImportState.Imported)
        {
            // Já é pedido de venda: só a transição que falta (pago no canal depois de importado aberto). O pedido de venda nunca é editado (CA 12).
            if (NeedsMarkPaid(order))
            {
                var paid = await salesOrders.MarkPaidAsync(SalesOrderOrigin.Marketplace, key, ActorLabel, cancellationToken);
                if (!paid.IsSuccess)
                {
                    throw new ChannelOrderImportException("mark_paid");
                }

                await StepAsync(() => { order.MarkSalesOrderPaid(); return Task.CompletedTask; }, cancellationToken);
            }

            return;
        }

        if (order.ImportState != ChannelOrderImportState.Pending)
        {
            return;
        }

        // Passo 2: comprador provisório (sempre conferido: o cadastro pode ter sido inativado, excluído ou anonimizado; revisão A1) e pedido de venda.
        await checkpoint.ReachedAsync(ChannelOrderImportSteps.Buyer, cancellationToken);
        var buyer = await buyers.EnsureProvisionalAsync(account.Channel, order.BuyerExternalId ?? MissingBuyerId, cancellationToken);
        if (!buyer.IsSuccess)
        {
            if (buyer.Error!.Type == ErrorType.Validation)
            {
                await RejectBySalesAsync(account, order, buyer.Error, cancellationToken);
                return;
            }

            throw new ChannelOrderImportException("buyer");
        }

        if (order.BuyerPartyId != buyer.Value)
        {
            await StepAsync(() => { order.SetBuyer(buyer.Value); return Task.CompletedTask; }, cancellationToken);
        }

        var lines = order.Lines.OrderBy(l => l.LineNumber).ToList();
        var productIds = lines.Select(l => l.ProductId!.Value).Distinct().ToList();
        var sellable = (await products.FindManyAsync(productIds, cancellationToken)).ToDictionary(p => p.ProductId);
        var listPrices = await prices.ResolveAsync(productIds, new PriceContext(SalesChannel.Marketplace, StoreId: account.StoreId), cancellationToken);
        var itemIds = sellable.Values.Select(p => p.ItemId).Distinct().ToList();
        var floor = itemIds.Count == 0 ? new Dictionary<Guid, decimal>() : await minimums.ForItemsAsync(itemIds, cancellationToken);

        var saleLines = new List<ExternallyPaidOrderLine>(lines.Count);
        var floorLines = new List<PriceFloorLine>(lines.Count);
        var copies = new List<(ChannelOrderLine Line, decimal? ListPrice, decimal? Minimum)>(lines.Count);
        foreach (var line in lines)
        {
            var (quantity, unit, discount) = ChannelOrderLineMath.Resolve(line.Quantity, line.UnitsPerSale!.Value, line.LineTotal);
            var product = sellable.GetValueOrDefault(line.ProductId!.Value);
            decimal? minimum = product is not null && floor.TryGetValue(product.ItemId, out var min) ? min : null;
            var listedPrice = listPrices.TryGetValue(line.ProductId.Value, out var listed) ? listed.Price : (decimal?)null;
            copies.Add((line, listedPrice, minimum));
            saleLines.Add(new ExternallyPaidOrderLine(line.ProductId.Value, quantity, unit, discount));
            floorLines.Add(new PriceFloorLine(quantity, unit, discount, minimum));
        }

        // As cópias do preço de tabela e do mínimo são gravadas antes do pedido de venda (o contrato do Vendas exige o contexto sem alteração pendente).
        await StepAsync(() =>
        {
            foreach (var (line, listPrice, minimum) in copies)
            {
                line.Resolve(line.ProductId!.Value, line.UnitsPerSale!.Value, listPrice, minimum);
            }

            return Task.CompletedTask;
        }, cancellationToken);
        await checkpoint.ReachedAsync(ChannelOrderImportSteps.SalesOrder, cancellationToken);

        var now = clock.GetUtcNow();
        var shipBy = order.ShipBy is { } due && due > now && due - now <= ShipByLimit ? due : (DateTimeOffset?)null;
        var imported = await salesOrders.ImportAsync(
            new ExternallyPaidOrderImport(
                SalesOrderOrigin.Marketplace,
                key,
                account.Channel,
                account.Id,
                order.ExternalId,
                SaleChannel.Marketplace,
                order.BuyerPartyId!.Value,
                account.StockLocationId,
                saleLines,
                order.OrderDiscount,
                order.IsPaid,
                order.IsPaid ? null : now + UnpaidHold,
                ActorLabel,
                StoreId: account.StoreId,
                ShippingAmount: order.ShippingAmount,
                ShipBy: shipBy),
            cancellationToken);
        if (!imported.IsSuccess)
        {
            // Revisão A1/M4: recusa de validação do Vendas não muda com nova tentativa; o espelho fica em estado final, com o motivo e o alerta.
            if (imported.Error!.Type == ErrorType.Validation)
            {
                await RejectBySalesAsync(account, order, imported.Error, cancellationToken);
                return;
            }

            throw new ChannelOrderImportException("sales_order");
        }

        if (imported.Value.OrderId is not { } salesOrderId)
        {
            throw new ChannelOrderImportException("sales_order");
        }

        // Passo 3: espelho importado, pendências das marcas do Vendas e evento.
        await checkpoint.ReachedAsync(ChannelOrderImportSteps.Finish, cancellationToken);
        var result = imported.Value;
        await StepAsync(() =>
        {
            var at = clock.GetUtcNow();
            order.MarkImported(salesOrderId, result.SaleId, at, order.IsPaid && IsPaidStatus(result.Status));
            if (result.SoldWithoutStock)
            {
                order.OpenPending(ChannelOrderPendingKinds.SoldWithoutStock, ShortageDetail(result.Shortages, sellable.Values), null, at);
            }

            if (result.Diverged)
            {
                // Revisão B3: o pedido de venda já existia com outros valores; ele não é editado, a pessoa confere.
                order.OpenPending(ChannelOrderPendingKinds.SalesDiverged, "O pedido de venda já existia com outros valores: confira as linhas com o canal.", null, at);
            }

            var below = PriceFloor.BelowLines(floorLines, order.OrderDiscount);
            if (below.Count > 0)
            {
                var nets = PriceFloor.NetUnitPrices(floorLines, order.OrderDiscount);
                var gap = below.Sum(i => (floorLines[i].MinimumPrice!.Value - nets[i]) * floorLines[i].Quantity);
                order.OpenPending(ChannelOrderPendingKinds.SoldBelowMinimum, below.Count + " linha(s) abaixo do preço mínimo.", decimal.Round(gap, 2), at);
            }

            events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, salesOrderId, order.OpenPendingKinds()));
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Pago no canal e o pedido de venda ainda aberto: falta marcar pago (cancelado ou devolvido no canal não é marcado pago).</summary>
    public static bool NeedsMarkPaid(ChannelOrder order) =>
        order.IsPaid && !order.SalesOrderPaid && order.Status is not ChannelOrderStatus.Returned;

    private static bool IsPaidStatus(SalesOrderStatus? status) =>
        status is not (null or SalesOrderStatus.Draft or SalesOrderStatus.Open or SalesOrderStatus.AwaitingPayment or SalesOrderStatus.Cancelled);

    /// <summary>
    /// Revisão A1/M4: o Vendas (ou o cadastro do comprador) recusou por validação. O espelho fica "Só no espelho" com "Recusado pelo pedido de venda: {motivo}",
    /// sem nova tentativa, e a saúde ganha o alerta crítico. "Tentar de novo" reabre depois de a pessoa resolver o motivo.
    /// </summary>
    private async Task RejectBySalesAsync(ChannelOrderAccount account, ChannelOrder order, Error error, CancellationToken cancellationToken)
    {
        var reason = error.Fields?.Values.SelectMany(v => v).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? error.Message;
        await StepAsync(() =>
        {
            order.OpenPending(ChannelOrderPendingKinds.SalesRejected, reason, null, clock.GetUtcNow());
            order.MarkMirrorOnly();
            events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, null, order.OpenPendingKinds()));
            return Task.CompletedTask;
        }, cancellationToken);
        await health.RecordAsync(account.Id, HealthKinds.OrderRejected, order.ExternalId, HealthSeverity.Critical,
            ChannelOrderMessages.SalesRejected(order.ExternalId, reason), cancellationToken);
    }

    /// <summary>
    /// Revisão M5: o pedido relido não passou no saneamento. Nenhum pedido some: fica um espelho mínimo (número, situação e total, sem linhas e sem comprador) com
    /// "Recusado: {motivo}". Espelho que já existe ganha a pendência; o que já é pedido de venda não muda de situação.
    /// </summary>
    public async Task RejectInputAsync(ChannelOrderAccount account, string externalId, ChannelOrderRaw raw, ChannelOrderRejection rejection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(rejection);
        var mark = TrackerMark.Take(db.ChangeTracker);
        try
        {
            var now = clock.GetUtcNow();
            var order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.AccountId == account.Id && o.ExternalId == externalId, cancellationToken);
            var created = order is null;
            if (order is null)
            {
                var total = raw.Total >= 0 && raw.Total <= ChannelOrderInput.MaxAmount ? decimal.Round(raw.Total, 2) : 0m;
                order = ChannelOrder.CreateRejected(account.Id, account.Channel, externalId, raw.Status, total, raw.OrderedAt, now);
                db.ChannelOrders.Add(order);
                if (account.ImportOrdersEnabledAt is not { } enabledAt || raw.OrderedAt < enabledAt)
                {
                    order.MarkBeforeImport();
                }
            }
            else
            {
                order.MarkInputRejected(now);
            }

            var before = order.OpenPendingKinds();
            order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.InputRejected, now);
            order.OpenPending(ChannelOrderPendingKinds.InputRejected, rejection.Message, null, now);
            if (created || !before.SequenceEqual(order.OpenPendingKinds()))
            {
                events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, order.SalesOrderId, order.OpenPendingKinds()));
            }

            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Passo 1. Devolve <c>null</c> quando a execução para aqui (mesmo hash em estado final, ou espelho só).</summary>
    private async Task<ChannelOrder?> MirrorAsync(ChannelOrderAccount account, ChannelOrderSnapshot snapshot, string key, CancellationToken cancellationToken)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        try
        {
            var now = clock.GetUtcNow();
            var order = await db.ChannelOrders
                .Include(o => o.Lines).Include(o => o.Pendings).Include(o => o.Members).Include(o => o.Shipment)
                .AsSplitQuery()
                .FirstOrDefaultAsync(o => o.AccountId == account.Id && o.ExternalId == snapshot.ExternalId, cancellationToken);
            var created = order is null;
            IReadOnlyList<string> before = [];
            if (order is null)
            {
                order = ChannelOrder.Create(account.Id, account.Channel, snapshot, now);
                db.ChannelOrders.Add(order);

                // CA 3 e revisão M3: "Anterior à importação" só na criação do espelho. Religar a chave não esconde os pedidos que já estavam aqui.
                if (account.ImportOrdersEnabledAt is not { } enabledAt || order.OrderedAt < enabledAt)
                {
                    order.MarkBeforeImport();
                }
            }
            else
            {
                before = order.OpenPendingKinds();
                if (!order.Apply(snapshot, now))
                {
                    // Mesmo hash: em estado final, nada muda e nada é gravado (CA 7). Pendente ou importado com pagamento a aplicar segue (retomada).
                    var resume = order.ImportState == ChannelOrderImportState.Pending
                        || (order.ImportState == ChannelOrderImportState.Imported && NeedsMarkPaid(order));
                    return resume ? order : null;
                }
            }

            // Revisão M1: a falha entre o pedido de venda e o espelho importado deixa o pedido de venda gravado. A releitura o adota pela chave, antes de rotear.
            if (order.ImportState != ChannelOrderImportState.BeforeImport && order.SalesOrderId is null
                && await salesLookup.FindByExternalAsync(SalesOrderOrigin.Marketplace, null, key, cancellationToken) is { } existing)
            {
                order.MarkImported(existing.Id, existing.SaleId, now, IsPaidStatus(existing.Status));
            }

            string? cancelAlert = null;
            if (order.ImportState == ChannelOrderImportState.Imported)
            {
                cancelAlert = await CancelledAfterImportAsync(order, now, cancellationToken);
            }
            else if (order.ImportState != ChannelOrderImportState.BeforeImport)
            {
                await RouteAsync(account, order, key, now, cancellationToken);
            }

            var settled = order.ImportState is ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.BeforeImport or ChannelOrderImportState.Imported;
            var after = order.OpenPendingKinds();
            if (settled && (created || !before.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(after.OrderBy(k => k, StringComparer.Ordinal))))
            {
                // CA 15 e revisão B6: o evento sai quando o pedido assenta ou quando as pendências mudam, só com ids e códigos.
                events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, order.SalesOrderId, after));
            }

            await db.SaveChangesAsync(cancellationToken);
            if (cancelAlert is not null)
            {
                await health.RecordAsync(account.Id, HealthKinds.OrderCancelledInChannel, order.ExternalId, HealthSeverity.Critical, cancelAlert, cancellationToken);
            }

            if (order.ImportState is ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.BeforeImport)
            {
                if (after.Contains(ChannelOrderPendingKinds.ExternalKeyTooLong))
                {
                    await health.RecordAsync(account.Id, HealthKinds.OrderRejected, snapshot.ExternalId, HealthSeverity.Critical,
                        "O número do pedido do canal não cabe na chave do pedido de venda: pedido não importado.", cancellationToken);
                }

                return null;
            }

            await checkpoint.ReachedAsync(ChannelOrderImportSteps.Mirror, cancellationToken);
            return order;
        }
        catch
        {
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Revisão M2: o pedido já é pedido de venda e foi cancelado ou devolvido no canal. O sistema não cancela sozinho (efeito de estoque exige confirmação): abre a
    /// pendência "cancelado no canal" com o que fazer e devolve o texto do alerta. Pedido de venda já cancelado não pede nada.
    /// </summary>
    private async Task<string?> CancelledAfterImportAsync(ChannelOrder order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (order.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
            || order.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.CancelledInChannel && p.ResolvedAt is null))
        {
            return null;
        }

        var sales = await salesLookup.FindAsync(order.SalesOrderId!.Value, cancellationToken);
        if (sales is null || sales.Status == SalesOrderStatus.Cancelled)
        {
            return null;
        }

        var detail = order.SalesOrderPaid
            ? "Cancelado ou devolvido no canal depois de pago. Cancele o pedido de venda e estorne a venda."
            : "Cancelado no canal. Cancele o pedido de venda para liberar a reserva do estoque.";
        order.OpenPending(ChannelOrderPendingKinds.CancelledInChannel, detail, null, now);
        return ChannelOrderMessages.CancelledInChannel(order.ExternalId);
    }

    /// <summary>Decide se o pedido vai ao Vendas ou fica só no espelho, com a pendência que diz o motivo (CA 8 e 14).</summary>
    private async Task<ChannelOrderImportState> RouteAsync(ChannelOrderAccount account, ChannelOrder order, string key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var reasons = new List<(string Kind, string? Detail)>();
        if (order.Status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
        {
            reasons.Add((ChannelOrderPendingKinds.CancelledInChannel, null));
        }

        if (order.CartId is not null || order.Members.Count > 0)
        {
            reasons.Add((ChannelOrderPendingKinds.Cart, null));
        }

        if (order.Fulfillment == ChannelOrderFulfillment.Channel)
        {
            reasons.Add((ChannelOrderPendingKinds.ChannelFulfillment, null));
        }

        if (!ChannelOrderKey.Fits(key))
        {
            reasons.Add((ChannelOrderPendingKinds.ExternalKeyTooLong, null));
        }

        var unlinked = await ResolveLinesAsync(account.Id, order, cancellationToken);
        if (unlinked > 0)
        {
            reasons.Add((ChannelOrderPendingKinds.AwaitingLink, unlinked + " linha(s) sem vínculo confirmado."));
        }

        var open = reasons.Select(r => r.Kind).ToHashSet(StringComparer.Ordinal);
        order.ResolvePendings(kind => !ChannelOrderPendingKinds.MirrorOnly.Contains(kind) || open.Contains(kind), now);
        if (reasons.Count == 0)
        {
            order.ResetToPending();
            return ChannelOrderImportState.Pending;
        }

        foreach (var (kind, detail) in reasons)
        {
            order.OpenPending(kind, detail, null, now);
        }

        order.MarkMirrorOnly();
        return ChannelOrderImportState.MirrorOnly;
    }

    /// <summary>Resolve cada linha pelo vínculo confirmado e sem pendência do anúncio (ou da variação). Devolve quantas ficaram sem vínculo.</summary>
    private async Task<int> ResolveLinesAsync(Guid accountId, ChannelOrder order, CancellationToken cancellationToken)
    {
        var listingIds = order.Lines.Select(l => l.ListingExternalId).Distinct().ToList();
        var listings = await db.Listings.AsNoTracking()
            .Where(l => l.AccountId == accountId && listingIds.Contains(l.ExternalId))
            .Select(l => new { l.Id, l.ExternalId, l.HasVariations })
            .ToListAsync(cancellationToken);
        var listingByExternal = listings.ToDictionary(l => l.ExternalId, StringComparer.Ordinal);
        var ids = listings.Select(l => l.Id).ToList();
        var variations = await db.ListingVariations.AsNoTracking()
            .Where(v => ids.Contains(v.ListingId))
            .Select(v => new { v.Id, v.ListingId, v.ExternalId })
            .ToListAsync(cancellationToken);
        var links = await db.ListingLinks.AsNoTracking()
            .Where(l => l.AccountId == accountId && ids.Contains(l.ListingId) && l.Status == ListingLinkStatus.Confirmed && !l.IsDeleted
                && !db.ListingLinkIssues.Any(i => i.LinkId == l.Id && i.ResolvedAt == null))
            .Select(l => new { l.ListingId, l.VariationId, l.ProductId, l.UnitsPerSale })
            .ToListAsync(cancellationToken);

        var unlinked = 0;
        foreach (var line in order.Lines)
        {
            if (!listingByExternal.TryGetValue(line.ListingExternalId, out var listing))
            {
                unlinked++;
                continue;
            }

            Guid? variationId = null;
            if (line.VariationExternalId is not null)
            {
                variationId = variations.FirstOrDefault(v => v.ListingId == listing.Id && v.ExternalId == line.VariationExternalId)?.Id;
                if (variationId is null)
                {
                    unlinked++;
                    continue;
                }
            }

            var link = links.FirstOrDefault(l => l.ListingId == listing.Id && l.VariationId == variationId);
            if (link is null)
            {
                unlinked++;
                continue;
            }

            line.Resolve(link.ProductId, link.UnitsPerSale, null, null);
        }

        return unlinked;
    }

    private async Task StepAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        try
        {
            await change();
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    private static string ShortageDetail(IReadOnlyList<ExternallyPaidStockShortage> shortages, IEnumerable<SellableProduct> sellable)
    {
        if (shortages.Count == 0)
        {
            return "Pedido entrou sem saldo para tudo.";
        }

        var byItem = sellable.GroupBy(p => p.ItemId).ToDictionary(g => g.Key, g => g.First().Description);
        var parts = shortages.Select(s => (byItem.GetValueOrDefault(s.ItemId) ?? "Produto") + ": faltam " + s.Missing.ToString("0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")));
        return "Faltou saldo. " + string.Join("; ", parts);
    }
}

/// <summary>Falha de um passo da importação (só o código do passo; nada do canal nem do comprador): a fila trata como falha passageira e tenta de novo.</summary>
public sealed class ChannelOrderImportException(string step) : Exception("Falha no passo da importação do pedido do canal: " + step)
{
    public string Step { get; } = step;
}
