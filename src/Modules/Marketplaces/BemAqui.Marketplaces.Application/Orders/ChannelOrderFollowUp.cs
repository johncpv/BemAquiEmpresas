using System.Globalization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// O que acompanha os pedidos do canal depois da importação (MKT-00j2): a reserva do "Vendido sem saldo" completada sozinha quando entra saldo (CA 11) e o prazo de
/// despacho do pedido "Aguardando vínculo" (CA 10). Nada chama o canal. A varredura de 30 minutos chama os dois; o aviso de disponível do Estoque chama o primeiro.
/// </summary>
public sealed class ChannelOrderFollowUp(
    IMarketplacesDb db, IExternallyPaidOrders salesOrders, IChannelHealth health, ChannelOrderImporter importer, ISalesOrderLookup salesLookup, TimeProvider clock)
{
    private const int PerRun = 200;

    /// <summary>
    /// Revisão M4: a reserva do espelho que ficou presa é liberada: o pedido não aguarda mais vínculo (ou não está mais só no espelho), a importação foi desligada
    /// ou a conta saiu do ar. Com o módulo desligado a varredura não roda; a reserva vence sozinha (<see cref="ChannelOrderImporter.MirrorHold"/>).
    /// </summary>
    public async Task<int> ReleaseStrandedAsync(CancellationToken cancellationToken = default)
    {
        var ids = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.MirrorReservedAt != null && o.SalesOrderId == null
                && (o.ImportState != ChannelOrderImportState.MirrorOnly
                    || !o.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.AwaitingLink && p.ResolvedAt == null)
                    || db.ChannelAccounts.Any(a => a.Id == o.AccountId && (!a.ImportOrdersEnabled || a.Status != ChannelAccountStatus.Connected))))
            .OrderBy(o => o.MirrorReservedAt).Select(o => o.Id).Take(PerRun).ToListAsync(cancellationToken);
        foreach (var id in ids)
        {
            var order = await db.ChannelOrders.FirstAsync(o => o.Id == id, cancellationToken);
            await importer.ReleaseMirrorAsync(order, cancellationToken);
        }

        return ids.Count;
    }

    /// <summary>Revisão M3: "Carrinho mudou", "Diferente do pedido de venda" e "Cancelado no canal" fecham quando o pedido de venda foi cancelado.</summary>
    public async Task<int> SettleCancelledSalesAsync(CancellationToken cancellationToken = default)
    {
        var kinds = ChannelOrderPendingKinds.ClosedBySalesCancel.ToArray();
        var ids = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.SalesOrderId != null && o.Pendings.Any(p => p.ResolvedAt == null && kinds.Contains(p.Kind)))
            .OrderBy(o => o.Id).Select(o => new { o.Id, SalesOrderId = o.SalesOrderId!.Value }).Take(PerRun).ToListAsync(cancellationToken);
        var closed = 0;
        foreach (var item in ids)
        {
            if ((await salesLookup.FindAsync(item.SalesOrderId, cancellationToken))?.Status != SalesOrderStatus.Cancelled)
            {
                continue;
            }

            var order = await db.ChannelOrders.Include(o => o.Pendings).FirstAsync(o => o.Id == item.Id, cancellationToken);
            order.ResolvePendings(kind => !ChannelOrderPendingKinds.ClosedBySalesCancel.Contains(kind), clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            closed++;
        }

        return closed;
    }

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly TimeZoneInfo SaoPaulo = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>
    /// CA 11: para cada pedido importado com "Vendido sem saldo" aberto (do item e do local, quando informados), pede ao Vendas que complete a reserva. Completa: a
    /// pendência fecha (pelo sistema), as faltas saem e o alerta da saúde se resolve. Devolve quantas fecharam.
    /// </summary>
    public async Task<int> RecheckStockAsync(Guid? itemId = null, Guid? locationId = null, CancellationToken cancellationToken = default)
    {
        var query = db.ChannelOrders.Where(o => o.ImportState == ChannelOrderImportState.Imported
            && o.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.SoldWithoutStock && p.ResolvedAt == null));
        if (itemId is { } item)
        {
            query = query.Where(o => o.Shortages.Any(s => s.ItemId == item));
        }

        if (locationId is { } location)
        {
            query = query.Where(o => db.ChannelAccounts.Any(a => a.Id == o.AccountId && a.StockLocationId == location));
        }

        var ids = await query.OrderBy(o => o.ShipBy).ThenBy(o => o.Id).Select(o => o.Id).Take(200).ToListAsync(cancellationToken);
        var closed = 0;
        foreach (var id in ids)
        {
            var order = await db.ChannelOrders.Include(o => o.Pendings).Include(o => o.Shortages).AsSplitQuery().FirstAsync(o => o.Id == id, cancellationToken);
            var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == order.AccountId).Select(a => new { a.Channel, a.SellerId }).FirstAsync(cancellationToken);
            var key = ChannelOrderKey.Build(account.Channel, account.SellerId, order.ExternalId);
            var check = await salesOrders.CompleteReservationAsync(SalesOrderOrigin.Marketplace, key, account.Channel, order.AccountId, cancellationToken);
            if (!check.IsSuccess)
            {
                continue;
            }

            if (check.Value.Complete)
            {
                order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.SoldWithoutStock, clock.GetUtcNow());
                order.SetShortages([]);
                await db.SaveChangesAsync(cancellationToken);
                await health.ResolveAsync(order.AccountId, HealthKinds.SoldWithoutStock, order.ExternalId, cancellationToken);
                closed++;
            }
            else if (check.Value.Shortages.Count > 0)
            {
                var names = order.Shortages.ToDictionary(s => s.ItemId, s => s.Description);
                order.SetShortages(check.Value.Shortages.Select(s => (s.ItemId, names.GetValueOrDefault(s.ItemId) ?? "Produto", s.Requested, s.Reserved)));
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        return closed;
    }

    /// <summary>
    /// CA 10: pedido "Aguardando vínculo" a menos do aviso configurado do "Despachar até" vira alerta crítico (urgente: entra no aviso fora do sistema da MKT-00d2).
    /// Devolve quantos alertas foram gravados.
    /// </summary>
    public async Task<int> DeadlinesAsync(CancellationToken cancellationToken = default)
    {
        var hours = await db.ChannelOrderSettings.AsNoTracking().Select(s => (int?)s.DeadlineWarningHours).FirstOrDefaultAsync(cancellationToken)
            ?? ChannelOrderSettings.DefaultDeadlineWarningHours;
        var now = clock.GetUtcNow();
        var limit = now.AddHours(hours);
        var orders = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.ImportState == ChannelOrderImportState.MirrorOnly && o.ShipBy != null && o.ShipBy <= limit
                && o.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.AwaitingLink && p.ResolvedAt == null))
            .Select(o => new { o.AccountId, o.ExternalId, o.ShipBy }).Take(500).ToListAsync(cancellationToken);
        foreach (var order in orders)
        {
            await health.RecordAsync(order.AccountId, HealthKinds.ShippingDeadline, order.ExternalId, HealthSeverity.Critical,
                "Pedido " + order.ExternalId + " aguardando vínculo: " + ShipByText(order.ShipBy!.Value) + ". Vincule agora ou use o produto genérico.", cancellationToken);
        }

        return orders.Count;
    }

    /// <summary>"Despachar até 05/12 às 14h" no horário de Brasília (o minuto aparece só quando não é hora cheia).</summary>
    public static string ShipByText(DateTimeOffset shipBy)
    {
        var local = TimeZoneInfo.ConvertTime(shipBy, SaoPaulo);
        var hour = local.Minute == 0 ? local.ToString("H'h'", PtBr) : local.ToString("H'h'mm", PtBr);
        return "Despachar até " + local.ToString("dd/MM", PtBr) + " às " + hour;
    }
}

/// <summary>CA 11: disponível do item mudou no local; os pedidos "Vendido sem saldo" daquele item e local tentam completar a reserva.</summary>
public sealed class ChannelOrderStockConsumer(ChannelOrderFollowUp followUp, BemAqui.BuildingBlocks.Tenancy.TenantContextHolder tenant) : IIntegrationEventConsumer<StockAvailabilityChanged>
{
    public async Task HandleAsync(StockAvailabilityChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        await followUp.RecheckStockAsync(integrationEvent.ItemId, integrationEvent.LocationId, cancellationToken);
    }
}

/// <summary>
/// CA 17: pendência nova vira aviso <b>agrupado</b> no sino ("5 pedidos aguardando vínculo"), um por tipo e por dia, só para quem tem <c>marketplaces.edit</c> (a
/// permissão das saídas). O título só tem a contagem: nada do comprador nem do pedido.
/// </summary>
public sealed class ChannelOrderNeedsActionConsumer(IMarketplacesDb db, INotificationService notifications, IUserDirectory users, BemAqui.BuildingBlocks.Tenancy.TenantContextHolder tenant, TimeProvider clock)
    : IIntegrationEventConsumer<ChannelOrderNeedsAction>
{
    public const string NotificationType = "marketplaces.order_needs_action";
    public const string Link = "/app/canais/pendencias";

    /// <summary>MKT-00k1: ocorrências e tarefas levam à lista de Ocorrências.</summary>
    public const string IncidentsLink = "/app/canais/ocorrencias";

    public async Task HandleAsync(ChannelOrderNeedsAction integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var kind = integrationEvent.Kind;
        var incident = !ChannelOrderPendingKinds.IsKnown(kind) && ChannelIncidentKinds.IsKnown(kind);
        if ((!ChannelOrderPendingKinds.IsKnown(kind) && !incident) || tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        // MKT-00k1 CA 18: ocorrência conta as abertas (e a devolução por receber); a tarefa da nota vai só a quem tem fiscal.approve (revisão §7).
        var count = incident
            ? await db.ChannelOrderIncidents.AsNoTracking().CountAsync(i => i.Kind == kind
                && (i.Status == ChannelIncidentStatus.Open || (i.TaskKind == ChannelIncidentTask.ReceiveReturn && i.TaskDoneAt == null)), cancellationToken)
            : await db.ChannelOrderPendings.AsNoTracking().CountAsync(p => p.Kind == kind && p.ResolvedAt == null, cancellationToken);
        if (count == 0)
        {
            return;
        }

        var title = Title(integrationEvent.Kind, count);
        var key = "mkt-pending:" + integrationEvent.Kind + ":" + clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var link = incident || IncidentKinds.Contains(kind) ? IncidentsLink : Link;
        IEnumerable<Guid> targets = await users.UsersWithPermissionAsync("marketplaces.edit", cancellationToken);
        if (ChannelOrderPendingKinds.FiscalOnly.Contains(kind))
        {
            // Revisão B2: a tarefa da nota vai a quem cuida do fiscal e também abre a tela (fiscal.approve e marketplaces.view).
            var viewers = (await users.UsersWithPermissionAsync("marketplaces.view", cancellationToken)).ToHashSet();
            targets = (await users.UsersWithPermissionAsync("fiscal.approve", cancellationToken)).Where(viewers.Contains);
        }

        foreach (var user in targets)
        {
            await notifications.NotifyGroupedAsync(user, NotificationType, title, link, key, cancellationToken);
        }
    }

    /// <summary>Tarefas que ficam na lista de Ocorrências (MKT-00k1).</summary>
    public static readonly IReadOnlySet<string> IncidentKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        ChannelOrderPendingKinds.CancelOrReturnInvoice, ChannelOrderPendingKinds.PartialCancellation, ChannelOrderPendingKinds.ConfirmCancellation,
    };

    public static string Title(string kind, int count)
    {
        var one = count == 1;
        return kind switch
        {
            ChannelOrderPendingKinds.AwaitingLink => one ? "1 pedido aguardando vínculo" : count + " pedidos aguardando vínculo",
            ChannelOrderPendingKinds.SoldWithoutStock => one ? "1 pedido vendido sem saldo" : count + " pedidos vendidos sem saldo",
            ChannelOrderPendingKinds.SoldBelowMinimum => one ? "1 pedido vendido abaixo do mínimo" : count + " pedidos vendidos abaixo do mínimo",
            ChannelOrderPendingKinds.BuyerDataMissing => one ? "1 pedido com o comprador sem documento" : count + " pedidos com o comprador sem documento",
            ChannelOrderPendingKinds.CartChanged => one ? "1 carrinho mudou no canal" : count + " carrinhos mudaram no canal",
            ChannelOrderPendingKinds.CancelOrReturnInvoice => one ? "1 nota a cancelar ou devolver" : count + " notas a cancelar ou devolver",
            ChannelOrderPendingKinds.PartialCancellation => one ? "1 pedido com cancelamento parcial no canal" : count + " pedidos com cancelamento parcial no canal",
            ChannelOrderPendingKinds.ConfirmCancellation => one ? "1 cancelamento a confirmar" : count + " cancelamentos a confirmar",
            ChannelOrderPendingKinds.CancelInChannel => one ? "1 pedido a cancelar no canal" : count + " pedidos a cancelar no canal",
            ChannelIncidentKinds.Claim => one ? "1 reclamação aberta no canal" : count + " reclamações abertas no canal",
            ChannelIncidentKinds.Mediation => one ? "1 mediação aberta no canal" : count + " mediações abertas no canal",
            ChannelIncidentKinds.Return => one ? "1 devolução no canal" : count + " devoluções no canal",
            ChannelIncidentKinds.Chargeback => one ? "1 estorno no canal" : count + " estornos no canal",
            _ => one ? "1 pedido do canal com pendência" : count + " pedidos do canal com pendência",
        };
    }
}
