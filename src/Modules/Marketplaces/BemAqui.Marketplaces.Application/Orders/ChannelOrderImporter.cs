using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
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
    Guid Id, string Channel, string SellerId, bool ImportOrdersEnabled, DateTimeOffset? ImportOrdersEnabledAt, Guid? StoreId, Guid? StockLocationId,
    Guid? PriceListId = null);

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
/// Importação de um pedido relido (MKT-00j1 e MKT-00j2, fluxo 03 §8) em passos, cada um com a sua gravação e o seu desfazer no contexto:
/// <list type="number">
/// <item>espelho (upsert pelo único (conta, id); no carrinho, a chave é a do carrinho); mesmo hash e estado final: nada muda. Anterior à chave, cancelado, chave
/// longa e linha sem vínculo ficam só no espelho, com a pendência; a linha sem vínculo deixa as linhas vinculadas <b>reservadas em nome do espelho</b> (A-6);</item>
/// <item>comprador (S-8: terceiro existente só referenciado; criado com o mínimo; sem documento, o provisório com "Completar o cadastro do comprador") e pedido de
/// venda pelo <see cref="IExternallyPaidOrders"/> com a chave <c>&lt;canal&gt;:&lt;conta&gt;:&lt;id&gt;</c>. Na <b>mesma transação</b>, a reserva do espelho é
/// liberada e o pedido de venda reserva a dele (sem intervalo em que a unidade fique livre). Despachado pelo centro do canal: sem movimento de estoque (D-15);</item>
/// <item>espelho importado com as pendências de falta de saldo e preço abaixo do mínimo e o evento <see cref="ChannelOrderImported"/>.</item>
/// </list>
/// Pendência nova publica <see cref="ChannelOrderNeedsAction"/> (só ids e o código). Erro em qualquer passo desfaz aquele passo e sobe: a fila tenta de novo com
/// espera crescente e a execução seguinte retoma do ponto certo. Nada aqui emite nota, cria título, baixa recebível ou mexe no canal.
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
    ISalesReservations reservations,
    IKits kits,
    IItems items,
    TimeProvider clock)
{
    public const string ActorLabel = "Importação do canal";
    public const string MissingBuyerId = ChannelBuyerLabels.MissingBuyerKey;

    /// <summary>Tipo de origem da reserva em nome do espelho (A-6): até o pedido de venda nascer.</summary>
    public const string MirrorSourceType = "ChannelOrder";

    private static readonly TimeSpan UnpaidHold = TimeSpan.FromDays(29);
    private static readonly TimeSpan ShipByLimit = TimeSpan.FromDays(120);

    private enum MirrorStock
    {
        None,
        Reserve,
        Release,
    }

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

        // Passo 2: comprador (sempre conferido: o cadastro pode ter sido inativado, excluído ou anonimizado; revisão A1) e pedido de venda.
        await checkpoint.ReachedAsync(ChannelOrderImportSteps.Buyer, cancellationToken);
        // Sem o id do comprador, o dado fiscal não vai ao cadastro (o provisório "sem-id" é de todos os pedidos sem id; revisão M7).
        var fiscal = order.BuyerExternalId is null ? null : ToFiscal(order.BuyerFiscal());
        var buyer = await buyers.EnsureAsync(account.Channel, order.BuyerExternalId ?? MissingBuyerId, fiscal, cancellationToken);
        if (!buyer.IsSuccess)
        {
            if (buyer.Error!.Type == ErrorType.Validation)
            {
                await RejectBySalesAsync(account, order, buyer.Error, cancellationToken);
                return;
            }

            throw new ChannelOrderImportException("buyer");
        }

        var outcome = buyer.Value;
        await StepAsync(() =>
        {
            var at = clock.GetUtcNow();
            order.SetBuyer(outcome.PartyId);
            order.MarkBuyerDiffers(outcome.DiffersFromRegistry);
            if (outcome.Match == ChannelBuyerMatch.Provisional && order.BuyerExternalId is not null)
            {
                Open(order, ChannelOrderPendingKinds.BuyerDataMissing, "O canal não informou um documento válido do comprador.", null, at);
            }
            else
            {
                order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.BuyerDataMissing, at);
            }

            return Task.CompletedTask;
        }, cancellationToken);

        var lines = order.Lines.OrderBy(l => l.LineNumber).ToList();
        var productIds = lines.Select(l => l.ProductId!.Value).Distinct().ToList();
        var sellable = (await products.FindManyAsync(productIds, cancellationToken)).ToDictionary(p => p.ProductId);
        var listPrices = await prices.ResolveAsync(productIds, new PriceContext(SalesChannel.Marketplace, StoreId: account.StoreId, ChannelPriceListId: account.PriceListId), cancellationToken);
        var itemIds = sellable.Values.Select(p => p.ItemId).Distinct().ToList();
        var floor = itemIds.Count == 0 ? new Dictionary<Guid, decimal>() : await minimums.ForItemsAsync(itemIds, cancellationToken);

        var saleLines = new List<ExternallyPaidOrderLine>(lines.Count);
        var floorLines = new List<PriceFloorLine>(lines.Count);
        var copies = new List<(ChannelOrderLine Line, decimal? ListPrice, decimal? Minimum)>(lines.Count);
        foreach (var line in lines)
        {
            var (quantity, unit, discount) = ChannelOrderLineMath.Resolve(line.Quantity, line.UnitsPerSale!.Value, line.LineTotal);
            var product = sellable.GetValueOrDefault(line.ProductId!.Value);
            // CA 9: a linha do produto genérico não tem mínimo próprio (o preço é o do anúncio que não foi vinculado).
            decimal? minimum = !line.IsGeneric && product is not null && floor.TryGetValue(product.ItemId, out var min) ? min : null;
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
        var request = new ExternallyPaidOrderImport(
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
            ShipBy: shipBy,
            // CA 16 (A-6, D-15): despachado pelo centro do canal vira venda sem reservar nem baixar o estoque do local da conta.
            StockHandling: order.Fulfillment == ChannelOrderFulfillment.Channel ? ExternallyPaidStockHandling.NoMovement : ExternallyPaidStockHandling.Reserve);

        // CA 8: a reserva do espelho sai e a do pedido de venda entra na mesma transação; as travas por item seguram a unidade do começo ao commit.
        var imported = await ImportWithMirrorHandoffAsync(order, request, cancellationToken);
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
        var shortageNames = result.Shortages.Count == 0 ? new Dictionary<Guid, string>()
            : (await items.FindAsync(result.Shortages.Select(s => s.ItemId).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id, i => i.Name);
        var hadAwaiting = order.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.AwaitingLink);
        var below = PriceFloor.BelowLines(floorLines, order.OrderDiscount);
        await StepAsync(() =>
        {
            var at = clock.GetUtcNow();
            order.MarkImported(salesOrderId, result.SaleId, at, order.IsPaid && IsPaidStatus(result.Status));
            if (result.SoldWithoutStock)
            {
                order.SetShortages(result.Shortages.Select(s => (s.ItemId, shortageNames.GetValueOrDefault(s.ItemId) ?? "Produto", s.Requested, s.Reserved)));
                Open(order, ChannelOrderPendingKinds.SoldWithoutStock, ShortageDetail(result.Shortages, shortageNames), null, at);
            }

            if (result.Diverged)
            {
                // Revisão B3: o pedido de venda já existia com outros valores; ele não é editado, a pessoa confere.
                Open(order, ChannelOrderPendingKinds.SalesDiverged, "O pedido de venda já existia com outros valores: confira as linhas com o canal.", null, at);
            }

            if (order.Lines.Where(l => l.IsGeneric).Select(l => l.Title ?? l.ListingExternalId).ToList() is { Count: > 0 } generic)
            {
                // Revisão M5: o estoque do produto real não foi baixado e a nota fica bloqueada até a troca (MKT-00p); a pendência fica à vista com "Ajustar estoque".
                Open(order, ChannelOrderPendingKinds.GenericLine, string.Join("; ", generic), null, at);
            }

            if (below.Count > 0)
            {
                var nets = PriceFloor.NetUnitPrices(floorLines, order.OrderDiscount);
                var gap = below.Sum(i => (floorLines[i].MinimumPrice!.Value - nets[i]) * floorLines[i].Quantity);
                Open(order, ChannelOrderPendingKinds.SoldBelowMinimum, below.Count + " linha(s) abaixo do preço mínimo.", decimal.Round(gap, 2), at);
            }

            events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, salesOrderId, order.OpenPendingKinds()));
            return Task.CompletedTask;
        }, cancellationToken);

        if (result.SoldWithoutStock)
        {
            await health.RecordAsync(account.Id, HealthKinds.SoldWithoutStock, order.ExternalId, HealthSeverity.Critical,
                "Pedido " + order.ExternalId + " vendido sem saldo: ajuste o estoque ou resolva no canal antes do prazo.", cancellationToken);
        }

        if (below.Count > 0)
        {
            await health.RecordAsync(account.Id, HealthKinds.SoldBelowMinimum, order.ExternalId, HealthSeverity.Warning,
                "Pedido " + order.ExternalId + " vendido abaixo do preço mínimo.", cancellationToken);
        }

        if (hadAwaiting)
        {
            await health.ResolveAsync(account.Id, HealthKinds.UnlinkedOrderLine, order.ExternalId, cancellationToken);
            await health.ResolveAsync(account.Id, HealthKinds.ShippingDeadline, order.ExternalId, cancellationToken);
        }
    }

    /// <summary>Libera a reserva do espelho e importa o pedido de venda numa transação só; recusa ou erro desfazem as duas.</summary>
    private async Task<Result<ExternallyPaidOrderImported>> ImportWithMirrorHandoffAsync(ChannelOrder order, ExternallyPaidOrderImport request, CancellationToken cancellationToken)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await reservations.ReleaseAsync(MirrorSourceType, order.Id, "Pedido do canal " + order.ExternalId, cancellationToken);
            if (order.MirrorReservedAt is not null)
            {
                order.MarkMirrorReleased();
                await db.SaveChangesAsync(cancellationToken);
            }

            var imported = await salesOrders.ImportAsync(request, cancellationToken);
            if (!imported.IsSuccess)
            {
                await transaction.RollbackAsync(cancellationToken);
                await mark.UndoAsync(cancellationToken);
                return imported;
            }

            await transaction.CommitAsync(cancellationToken);
            return imported;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Pago no canal e o pedido de venda ainda aberto: falta marcar pago (cancelado ou devolvido no canal não é marcado pago).</summary>
    public static bool NeedsMarkPaid(ChannelOrder order) =>
        order.IsPaid && !order.SalesOrderPaid && order.Status is not ChannelOrderStatus.Returned;

    private static bool IsPaidStatus(SalesOrderStatus? status) =>
        status is not (null or SalesOrderStatus.Draft or SalesOrderStatus.Open or SalesOrderStatus.AwaitingPayment or SalesOrderStatus.Cancelled);

    /// <summary>O dado fiscal do espelho no tipo do cadastro (só em memória, a caminho do <see cref="IChannelBuyers"/>).</summary>
    public static ChannelBuyerFiscal? ToFiscal(ChannelBuyerSnapshot? buyer) => buyer is null ? null
        : new ChannelBuyerFiscal(buyer.Name, buyer.Document, buyer.Zip, buyer.Street, buyer.Number, buyer.Complement, buyer.District, buyer.City, buyer.State, buyer.IbgeCode);

    /// <summary>Abre a pendência (uma aberta por pedido e tipo) e, se for nova, publica <see cref="ChannelOrderNeedsAction"/> (CA 17).</summary>
    private bool Open(ChannelOrder order, string kind, string? detail, decimal? amount, DateTimeOffset at)
    {
        if (order.OpenPending(kind, detail, amount, at) is null)
        {
            return false;
        }

        events.Publish(new ChannelOrderNeedsAction(order.Id, order.SalesOrderId, kind));
        return true;
    }

    /// <summary>
    /// Revisão B5: outro espelho da conta que já tem um dos pedidos deste (como membro de carrinho ou como pedido avulso). O próprio espelho (mesma chave) não conta.
    /// </summary>
    private async Task<ChannelOrder?> OverlappingAsync(Guid accountId, ChannelOrderSnapshot snapshot, CancellationToken cancellationToken)
    {
        var ids = snapshot.CartMembers.Append(snapshot.ExternalId).Distinct(StringComparer.Ordinal).ToList();
        return await db.ChannelOrders.Include(o => o.Pendings)
            .Where(o => o.AccountId == accountId && o.ExternalId != snapshot.ExternalId
                && (ids.Contains(o.ExternalId) || o.Members.Any(m => ids.Contains(m.ExternalId))))
            .OrderBy(o => o.FirstFetchedAt).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Revisão A1/M4: o Vendas (ou o cadastro do comprador) recusou por validação. O espelho fica "Só no espelho" com "Recusado pelo pedido de venda: {motivo}",
    /// sem nova tentativa, e a saúde ganha o alerta crítico. "Tentar de novo" reabre depois de a pessoa resolver o motivo.
    /// </summary>
    private async Task RejectBySalesAsync(ChannelOrderAccount account, ChannelOrder order, Error error, CancellationToken cancellationToken)
    {
        var reason = error.Fields?.Values.SelectMany(v => v).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m)) ?? error.Message;
        // Revisão M4: a recusa libera a reserva do espelho na mesma transação (o pedido não vai seguir sozinho).
        await ReleasingAsync(order, () =>
        {
            Open(order, ChannelOrderPendingKinds.SalesRejected, reason, null, clock.GetUtcNow());
            order.MarkMirrorOnly();
            events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, null, order.OpenPendingKinds()));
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
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            var order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.AccountId == account.Id && o.ExternalId == externalId, cancellationToken);
            if (order is { SalesOrderId: null, MirrorReservedAt: not null })
            {
                // Revisão M4: a releitura recusada não deixa a reserva do espelho presa (mesma transação).
                await reservations.ReleaseAsync(MirrorSourceType, order.Id, "Pedido do canal " + order.ExternalId, cancellationToken);
                order.MarkMirrorReleased();
            }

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
            Open(order, ChannelOrderPendingKinds.InputRejected, rejection.Message, null, now);
            if (created || !before.SequenceEqual(order.OpenPendingKinds()))
            {
                events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, order.SalesOrderId, order.OpenPendingKinds()));
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Revisão M4: falha definitiva (tentativas esgotadas). O espelho fica "Não foi possível importar" e a reserva dele é liberada na mesma transação.</summary>
    public Task FailAsync(ChannelOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return ReleasingAsync(order, order.MarkFailed, cancellationToken);
    }

    /// <summary>
    /// Revisão M4: libera a reserva do espelho que ficou presa (a importação foi desligada, a conta saiu do ar ou o pedido deixou de aguardar vínculo). Usado pela
    /// varredura; idempotente.
    /// </summary>
    public Task ReleaseMirrorAsync(ChannelOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        return ReleasingAsync(order, () => { }, cancellationToken);
    }

    /// <summary>Aplica a mudança no espelho e libera a reserva dele (se houver) numa transação só.</summary>
    private async Task ReleasingAsync(ChannelOrder order, Action change, CancellationToken cancellationToken)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            change();
            if (order.SalesOrderId is null && order.MirrorReservedAt is not null)
            {
                await reservations.ReleaseAsync(MirrorSourceType, order.Id, "Pedido do canal " + order.ExternalId, cancellationToken);
                order.MarkMirrorReleased();
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Passo 1. Devolve <c>null</c> quando a execução para aqui (mesmo hash em estado final, ou espelho só).</summary>
    private async Task<ChannelOrder?> MirrorAsync(ChannelOrderAccount account, ChannelOrderSnapshot snapshot, string key, CancellationToken cancellationToken)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        // A reserva em nome do espelho (A-6) exige transação aberta: o espelho e a reserva gravam juntos.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            var order = await db.ChannelOrders
                .Include(o => o.Lines).Include(o => o.Pendings).Include(o => o.Members).Include(o => o.Shipment).Include(o => o.Shortages)
                .AsSplitQuery()
                .FirstOrDefaultAsync(o => o.AccountId == account.Id && o.ExternalId == snapshot.ExternalId, cancellationToken);
            var created = order is null;
            IReadOnlyList<string> before = [];
            if (order is null && await OverlappingAsync(account.Id, snapshot, cancellationToken) is { } overlapping)
            {
                // Revisão B5: um pedido deste carrinho já está noutro espelho (o carrinho mudou de forma no canal). Nada novo é criado e nenhum pedido de venda nasce
                // em dobro: o espelho que já existe ganha "Carrinho mudou".
                var opened = Open(overlapping, ChannelOrderPendingKinds.CartChanged,
                    "O pedido " + snapshot.ExternalId + " passou a outro carrinho no canal: confira os pedidos com o canal.", null, now);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                if (opened)
                {
                    await health.RecordAsync(account.Id, HealthKinds.CartChanged, overlapping.ExternalId, HealthSeverity.Warning,
                        "O carrinho " + overlapping.ExternalId + " mudou no canal.", cancellationToken);
                }

                return null;
            }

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
                var membersBefore = order.MemberIds();

                // MKT-00j2 CA 13: "Já fiz" fecha ou reabre conforme o que o canal mostra, mesmo quando nada mais mudou no pedido.
                var settledDone = order.SettleDone(snapshot.Status, now);
                if (!order.Apply(snapshot, now))
                {
                    if (settledDone)
                    {
                        await db.SaveChangesAsync(cancellationToken);
                    }

                    await transaction.CommitAsync(cancellationToken);

                    // Mesmo hash: em estado final, nada muda e nada é gravado (CA 7). Pendente ou importado com pagamento a aplicar segue (retomada).
                    var resume = order.ImportState == ChannelOrderImportState.Pending
                        || (order.ImportState == ChannelOrderImportState.Imported && NeedsMarkPaid(order));
                    return resume ? order : null;
                }

                // MKT-00j2 CA 15: o carrinho mudou depois de o pedido de venda existir; o pedido de venda não é editado, a pessoa é avisada.
                var membersNow = snapshot.IsCart ? snapshot.CartMembers.ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal) { snapshot.ExternalId };
                if (order.Members.Count > 0 && !membersBefore.SetEquals(membersNow))
                {
                    if (order.SalesOrderId is not null)
                    {
                        Open(order, ChannelOrderPendingKinds.CartChanged, "O carrinho mudou no canal depois do pedido de venda: confira os pedidos do carrinho.", null, now);
                    }

                    // A relação dos membros é Restrict: o que saiu do carrinho é apagado explicitamente.
                    db.ChannelOrderMembers.RemoveRange(order.Members.Where(m => !membersNow.Contains(m.ExternalId)).ToList());
                    order.SyncMembers(membersNow);
                }
            }

            // Revisão A1 e MKT-00k1 CA 11: o pedido do carrinho cancelado depois do pedido de venda não edita o pedido de venda; vira "Cancelamento parcial no canal"
            // (com a ocorrência e o valor de cada pedido cancelado) e o alerta, para a pessoa decidir.
            var cancelledMembers = order.ApplyMemberStates(snapshot.MemberStates);
            string? memberCancelAlert = null;
            // Revisão M1: nunca com o pedido de venda já cancelado, e a pendência que uma pessoa já resolveu não volta.
            if (!created && order.SalesOrderId is { } partialSalesId && cancelledMembers.Count > 0 && order.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
                && (await salesLookup.FindAsync(partialSalesId, cancellationToken))?.Status is { } partialSalesStatus && partialSalesStatus != SalesOrderStatus.Cancelled)
            {
                var list = string.Join(", ", cancelledMembers);
                var partialAmount = (snapshot.MemberStates ?? []).Where(m => cancelledMembers.Contains(m.ExternalId) && m.Total is not null).Sum(m => m.Total);
                if (order.OpenPendingUnlessDecided(ChannelOrderPendingKinds.PartialCancellation,
                    "Pedido " + list + " do carrinho cancelado no canal. O pedido de venda não foi alterado: confira com o cliente e com o canal o que ficou.",
                    partialAmount is > 0 ? partialAmount : null, now) is not null)
                {
                    events.Publish(new ChannelOrderNeedsAction(order.Id, order.SalesOrderId, ChannelOrderPendingKinds.PartialCancellation));
                }

                memberCancelAlert = "Pedido " + list + " do carrinho " + order.ExternalId + " cancelado no canal: o pedido de venda não foi alterado.";
                foreach (var member in snapshot.MemberStates ?? [])
                {
                    if (cancelledMembers.Contains(member.ExternalId)
                        && !await db.ChannelOrderIncidents.AnyAsync(i => i.ChannelOrderId == order.Id && i.Kind == ChannelIncidentKinds.PartialCancellation
                            && i.ExternalId == member.ExternalId, cancellationToken))
                    {
                        db.ChannelOrderIncidents.Add(ChannelOrderIncident.CartMember(order.Id, account.Id, member.ExternalId, member.Total, now));
                    }
                }
            }

            // Revisão M1: a falha entre o pedido de venda e o espelho importado deixa o pedido de venda gravado. A releitura o adota pela chave, antes de rotear.
            if (order.ImportState != ChannelOrderImportState.BeforeImport && order.SalesOrderId is null
                && await salesLookup.FindByExternalAsync(SalesOrderOrigin.Marketplace, null, key, cancellationToken) is { } existing)
            {
                order.MarkImported(existing.Id, existing.SaleId, now, IsPaidStatus(existing.Status));
            }

            // MKT-00k1: o cancelamento do pedido que já é pedido de venda é do ChannelOrderCancellation, depois desta gravação (CA 3 a 9).
            var stock = MirrorStock.None;
            if (order.ImportState is not (ChannelOrderImportState.Imported or ChannelOrderImportState.BeforeImport or ChannelOrderImportState.Cancelled))
            {
                stock = await RouteAsync(account, order, key, now, cancellationToken);
            }

            var settled = order.ImportState is ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.BeforeImport or ChannelOrderImportState.Imported
                or ChannelOrderImportState.Cancelled;
            var after = order.OpenPendingKinds();
            if (settled && (created || !before.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(after.OrderBy(k => k, StringComparer.Ordinal))))
            {
                // CA 15 e revisão B6: o evento sai quando o pedido assenta ou quando as pendências mudam, só com ids e códigos.
                events.Publish(new ChannelOrderImported(order.Id, account.Id, account.Channel, order.SalesOrderId, after));
            }

            await db.SaveChangesAsync(cancellationToken);
            if (stock == MirrorStock.Reserve)
            {
                await ReserveMirrorAsync(account, order, now, cancellationToken);
                order.MarkMirrorReserved(now);
                await db.SaveChangesAsync(cancellationToken);
            }
            else if (stock == MirrorStock.Release)
            {
                await reservations.ReleaseAsync(MirrorSourceType, order.Id, "Pedido do canal " + order.ExternalId, cancellationToken);
                if (order.MirrorReservedAt is not null)
                {
                    order.MarkMirrorReleased();
                    await db.SaveChangesAsync(cancellationToken);
                }
            }

            await transaction.CommitAsync(cancellationToken);
            if (memberCancelAlert is { } alert)
            {
                await health.RecordAsync(account.Id, HealthKinds.OrderCancelledInChannel, order.ExternalId, HealthSeverity.Critical, alert, cancellationToken);
            }

            if (after.Except(before, StringComparer.Ordinal).Contains(ChannelOrderPendingKinds.CartChanged))
            {
                await health.RecordAsync(account.Id, HealthKinds.CartChanged, order.ExternalId, HealthSeverity.Warning,
                    "O carrinho " + order.ExternalId + " mudou no canal depois do pedido de venda.", cancellationToken);
            }

            if (order.ImportState == ChannelOrderImportState.Cancelled)
            {
                // MKT-00k1 CA 2: cancelado antes de virar pedido de venda; nada a importar, os alertas do espelho saem.
                await health.ResolveAsync(account.Id, HealthKinds.UnlinkedOrderLine, order.ExternalId, cancellationToken);
                await health.ResolveAsync(account.Id, HealthKinds.ShippingDeadline, order.ExternalId, cancellationToken);
                return null;
            }

            if (order.ImportState is ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.BeforeImport)
            {
                if (after.Contains(ChannelOrderPendingKinds.ExternalKeyTooLong))
                {
                    await health.RecordAsync(account.Id, HealthKinds.OrderRejected, snapshot.ExternalId, HealthSeverity.Critical,
                        "O número do pedido do canal não cabe na chave do pedido de venda: pedido não importado.", cancellationToken);
                }

                if (after.Contains(ChannelOrderPendingKinds.AwaitingLink))
                {
                    await health.RecordAsync(account.Id, HealthKinds.UnlinkedOrderLine, order.ExternalId, HealthSeverity.Warning,
                        "Pedido " + order.ExternalId + " aguardando vínculo: vincule o anúncio para o pedido entrar.", cancellationToken);
                }
                else
                {
                    await health.ResolveAsync(account.Id, HealthKinds.UnlinkedOrderLine, order.ExternalId, cancellationToken);
                }

                return null;
            }

            await checkpoint.ReachedAsync(ChannelOrderImportSteps.Mirror, cancellationToken);
            return order;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// A-6 (CA 7): as linhas já vinculadas do pedido "Aguardando vínculo" reservam o que houver em nome do espelho (<see cref="MirrorSourceType"/>), com o kit
    /// pelos componentes e o serviço fora. Idempotente pelo documento; dentro da transação do espelho.
    /// </summary>
    private async Task ReserveMirrorAsync(ChannelOrderAccount account, ChannelOrder order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var linked = order.Lines.Where(l => l.ProductId is not null && !l.IsGeneric).ToList();
        var demand = new List<(Guid ItemId, decimal Quantity)>();
        if (linked.Count > 0)
        {
            var sellable = (await products.FindManyAsync(linked.Select(l => l.ProductId!.Value).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.ProductId);
            var perItem = linked.Where(l => sellable.ContainsKey(l.ProductId!.Value))
                .Select(l => (ItemId: sellable[l.ProductId!.Value].ItemId, Quantity: l.Quantity * (l.UnitsPerSale ?? 1))).ToList();
            var kitOf = await kits.ForItemsAsync(perItem.Select(p => p.ItemId).Distinct().ToList(), cancellationToken);
            demand = perItem.SelectMany(p => kitOf.TryGetValue(p.ItemId, out var kit) ? KitStock.Explode(p.Quantity, kit.Components) : [(p.ItemId, p.Quantity)]).ToList();
            var services = (await items.FindAsync(demand.Select(d => d.ItemId).Distinct().ToList(), cancellationToken)).Where(i => i.Type == ItemType.Service).Select(i => i.Id).ToHashSet();
            demand = demand.Where(d => !services.Contains(d.ItemId)).ToList();
        }

        await reservations.ReserveAvailableAsync(new SourceReservationRequest(MirrorSourceType, order.Id, account.StockLocationId!.Value,
            demand.GroupBy(d => d.ItemId).Select(g => new SourceReservationLine(g.Key, g.Sum(d => d.Quantity))).ToList(),
            MirrorHold(order, now), "Pedido do canal " + order.ExternalId), cancellationToken);
    }

    /// <summary>
    /// Revisão M4: a reserva do espelho sempre vence (o Estoque a solta sozinho, mesmo com o módulo desligado): um dia depois do prazo de despacho, ou em 3 dias
    /// sem prazo; nunca além do prazo do não pago. A releitura renova.
    /// </summary>
    public static DateTimeOffset MirrorHold(ChannelOrder order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(order);
        var hold = order.ShipBy is { } due && due > now ? due.AddDays(1) : now.AddDays(3);
        return hold > now + UnpaidHold ? now + UnpaidHold : hold;
    }

    /// <summary>
    /// Decide se o pedido vai ao Vendas ou fica só no espelho, com a pendência que diz o motivo. Desde a MKT-00j2, carrinho e centro do canal vão ao Vendas; só
    /// cancelado, chave longa e linha sem vínculo seguram. Devolve o que fazer com a reserva do espelho.
    /// </summary>
    private async Task<MirrorStock> RouteAsync(ChannelOrderAccount account, ChannelOrder order, string key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // MKT-00k1 CA 2: cancelado no canal antes de virar pedido de venda (só o espelho): as pendências fecham, a reserva do espelho sai e o espelho fica
        // "Cancelado", sem pedido de venda. O canal é a verdade do cancelamento; esta é a reconsulta com a credencial da conta dona.
        if (order.Status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
        {
            order.MarkCancelledBeforeImport(now);
            return MirrorStock.Release;
        }

        var reasons = new List<(string Kind, string? Detail)>();

        if (!ChannelOrderKey.Fits(key))
        {
            reasons.Add((ChannelOrderPendingKinds.ExternalKeyTooLong, null));
        }

        if (order.Fulfillment == ChannelOrderFulfillment.Mixed)
        {
            reasons.Add((ChannelOrderPendingKinds.MixedFulfillment,
                "Parte do carrinho sai do centro do canal e parte do seu estoque. Lance o pedido de venda à mão só com o que sai do seu estoque."));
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
            return MirrorStock.None;
        }

        foreach (var (kind, detail) in reasons)
        {
            Open(order, kind, detail, null, now);
        }

        order.MarkMirrorOnly();
        var onlyAwaiting = reasons.All(r => r.Kind == ChannelOrderPendingKinds.AwaitingLink);
        return onlyAwaiting && account.StockLocationId is not null && order.Fulfillment == ChannelOrderFulfillment.Seller ? MirrorStock.Reserve : MirrorStock.Release;
    }

    /// <summary>
    /// Resolve cada linha pelo vínculo confirmado e sem pendência do anúncio (ou da variação). A linha que uma pessoa pôs no produto genérico fica como está.
    /// Devolve quantas ficaram sem vínculo.
    /// </summary>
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
        foreach (var line in order.Lines.Where(l => !l.IsGeneric))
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

    private static string ShortageDetail(IReadOnlyList<ExternallyPaidStockShortage> shortages, IReadOnlyDictionary<Guid, string> names)
    {
        if (shortages.Count == 0)
        {
            return "Pedido entrou sem saldo para tudo.";
        }

        var parts = shortages.Select(s => (names.GetValueOrDefault(s.ItemId) ?? "Produto") + ": faltam " + s.Missing.ToString("0.####", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")));
        return "Faltou saldo. " + string.Join("; ", parts);
    }
}

/// <summary>Falha de um passo da importação (só o código do passo; nada do canal nem do comprador): a fila trata como falha passageira e tenta de novo.</summary>
public sealed class ChannelOrderImportException(string step) : Exception("Falha no passo da importação do pedido do canal: " + step)
{
    public string Step { get; } = step;
}
