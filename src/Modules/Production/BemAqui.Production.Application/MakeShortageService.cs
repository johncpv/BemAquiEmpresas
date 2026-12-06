using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Production.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Production.Application;

/// <summary>
/// OS que precisa do item em falta: número, quantidade faltando e quando começa (início previsto, ou o fim se só ele existe). CFG-05b: a OS do conjunto
/// aberta já ligada a esta OS para o item, quando houver (o "Gerar OS do conjunto" vira "Abrir").
/// </summary>
public sealed record MakeShortageOrder(Guid OrderId, string OrderNumber, decimal ShortQty, DateOnly? NeededBy, Guid? ComponentOrderId = null, string? ComponentOrderNumber = null);

/// <summary>OS de fabricação aberta do item (já tem quem fabrique).</summary>
public sealed record MakeShortageOpenOrder(Guid OrderId, string OrderNumber);

/// <summary>Item Fabricado em falta (CFG-05a CA 7), sem custo.</summary>
public sealed record MakeShortageRow(
    Guid ItemId, string ItemCode, string ItemName, string UnitCode, decimal ShortQty, DateOnly? NearestDate, bool HasOpenFabricationOrder,
    IReadOnlyList<MakeShortageOpenOrder> OpenFabricationOrders, IReadOnlyList<MakeShortageOrder> Orders);

public sealed record MakeShortageView(IReadOnlyList<MakeShortageRow> Rows, int WithoutOpenOrder);

/// <summary>
/// Lista "Fabricados em falta" do PCP (CFG-05a CA 7): a falta aberta das OS (mesma fonte da recomposição da Compras,
/// <see cref="IStockReservations.OpenShortagesAsync"/>) dos itens marcados Fabricado, com as OS que precisam deles, a data mais próxima e se já
/// existe OS de fabricação aberta do item. Só leitura e sem custo. Sem o módulo Produção liberado, a regra não se aplica e a lista vem vazia.
/// </summary>
public sealed class MakeShortageService(IProductionDb db, IStockReservations reservations, IItems items, TenantContextHolder tenant)
{
    public async Task<MakeShortageView> ListAsync(CancellationToken cancellationToken = default)
    {
        var rows = await RowsAsync(null, cancellationToken);
        return new MakeShortageView(rows, rows.Count(r => !r.HasOpenFabricationOrder));
    }

    /// <summary>Faltas de Fabricados de uma OS (só dela) que ainda não têm OS aberta, para o aviso do PCP (CA 9).</summary>
    public async Task<IReadOnlyList<MakeShortageRow>> WithoutOpenOrderForAsync(Guid productionOrderId, CancellationToken cancellationToken = default) =>
        (await RowsAsync(productionOrderId, cancellationToken)).Where(r => !r.HasOpenFabricationOrder).ToList();

    private async Task<IReadOnlyList<MakeShortageRow>> RowsAsync(Guid? onlyOrder, CancellationToken ct)
    {
        if (tenant.Resolved?.IsReleased("production") != true)
        {
            return [];
        }

        var shortages = (await reservations.OpenShortagesAsync(ct)).Where(s => s.ShortQty > 0).ToList();
        if (shortages.Count == 0)
        {
            return [];
        }

        var itemIds = shortages.Select(s => s.ItemId).Distinct().ToList();
        var make = (await items.FindAsync(itemIds, ct)).Where(i => i.SupplyMode == SupplyMode.Make && !i.IsDeleted).ToDictionary(i => i.Id);
        if (make.Count == 0)
        {
            return [];
        }

        var mine = shortages.Where(s => make.ContainsKey(s.ItemId) && (onlyOrder is null || s.ProductionOrderId == onlyOrder)).ToList();
        var itemsWithRows = mine.Select(s => s.ItemId).Distinct().ToList();
        var orderIds = mine.Select(s => s.ProductionOrderId).Distinct().ToList();
        var needing = await db.ProductionOrders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).Select(o => new { o.Id, o.Number, o.PlannedStart, o.PlannedEnd }).ToDictionaryAsync(o => o.Id, ct);
        var openMakers = (await db.ProductionOrders.AsNoTracking()
                .Where(o => o.Type == ProductionOrderType.Fabrication && o.ProductId != null && itemsWithRows.Contains(o.ProductId.Value)
                    && o.Status != ProductionOrderStatus.Completed && o.Status != ProductionOrderStatus.Cancelled)
                .Select(o => new { ItemId = o.ProductId!.Value, o.Id, o.Number, o.ParentOrderId }).ToListAsync(ct))
            .ToLookup(o => o.ItemId);
        return mine.GroupBy(s => s.ItemId).Select(g =>
            {
                var item = make[g.Key];
                var orders = g.GroupBy(s => s.ProductionOrderId).Select(o =>
                    {
                        var info = needing.GetValueOrDefault(o.Key);
                        var component = openMakers[g.Key].Where(m => m.ParentOrderId == o.Key).OrderBy(m => m.Number, StringComparer.Ordinal).FirstOrDefault();
                        return new MakeShortageOrder(o.Key, info?.Number ?? "OS", o.Sum(s => s.ShortQty), info?.PlannedStart ?? info?.PlannedEnd, component?.Id, component?.Number);
                    })
                    .OrderBy(o => o.NeededBy ?? DateOnly.MaxValue).ThenBy(o => o.OrderNumber, StringComparer.Ordinal).ToList();
                var open = openMakers[g.Key].OrderBy(o => o.Number, StringComparer.Ordinal).Select(o => new MakeShortageOpenOrder(o.Id, o.Number)).ToList();
                return new MakeShortageRow(item.Id, item.Code, item.Name, item.UnitCode, orders.Sum(o => o.ShortQty), orders.Select(o => o.NeededBy).Where(d => d is not null).Min(), open.Count > 0, open, orders);
            })
            .OrderBy(r => r.NearestDate ?? DateOnly.MaxValue).ThenBy(r => r.ItemCode, StringComparer.Ordinal).ToList();
    }
}

/// <summary>
/// Aviso ao PCP (CFG-05a CA 9): quando a falta de uma OS inclui Fabricado sem OS de fabricação aberta, quem tem <c>production.edit</c> recebe
/// "N itens fabricados em falta", uma vez por OS de origem. Só aviso: não grava nada além da notificação.
/// </summary>
public sealed class MakeShortageNoticeHandler(MakeShortageService shortages, IUserDirectory users, INotificationService notifications, IProductionDb db)
    : IIntegrationEventConsumer<StockShortageChanged>
{
    public const string NoticeType = "production.make_shortage";
    public const string Link = "/app/producao/fabricados-em-falta";

    public static string Text(int count, string orderNumber) =>
        count == 1 ? $"1 item fabricado em falta na {orderNumber}." : $"{count} itens fabricados em falta na {orderNumber}.";

    public async Task HandleAsync(StockShortageChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.ShortQty <= 0)
        {
            return;
        }

        var rows = await shortages.WithoutOpenOrderForAsync(integrationEvent.ProductionOrderId, cancellationToken);
        if (rows.Count == 0)
        {
            return;
        }

        var number = await db.ProductionOrders.AsNoTracking().Where(o => o.Id == integrationEvent.ProductionOrderId).Select(o => o.Number).FirstOrDefaultAsync(cancellationToken) ?? "OS";
        var text = Text(rows.Count, number);
        var key = "production-make-shortage:" + integrationEvent.ProductionOrderId.ToString("N");
        foreach (var user in await users.UsersWithPermissionAsync("production.edit", cancellationToken))
        {
            await notifications.NotifyOnceAsync(user, NoticeType, text, Link, key, cancellationToken);
        }
    }
}
