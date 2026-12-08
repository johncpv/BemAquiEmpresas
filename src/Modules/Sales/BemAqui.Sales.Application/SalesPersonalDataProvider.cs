using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// Vendas no arquivo do titular (LGPD, MKT-00i2): o endereço de entrega copiado nos pedidos pagos fora em que o titular é o cliente (<c>sales.orders.ship_to_*</c>).
/// Na anonimização, o pedido encerrado perde o endereço (fica só cidade e UF, para a receita por região); o pedido em andamento o mantém, porque ainda
/// precisa dele para despachar. Encerrado (<see cref="AddressRetentionEnded"/>): entregue ou cancelado; enviado há mais de <see cref="ShippedRetentionDays"/>
/// dias; parado em pago, separado ou faturado há mais de <see cref="StalledRetentionDays"/> dias; enviado pelo canal (sem movimento de estoque, que fica
/// em pago até a MKT-00k) há mais de <see cref="ChannelRetentionDays"/> dias do pagamento. O CPF/CNPJ do consumidor da venda tem o expurgo próprio (PP-26).
/// </summary>
[PersonalDataCovers(typeof(SalesOrder))]
public sealed class SalesPersonalDataProvider(ISalesDb db, TimeProvider clock) : IPersonalDataProvider
{
    private const string Source = "sales.orders";

    /// <summary>Revisão M2 (premissa para o PO): enviado há mais deste número de dias conta como encerrado.</summary>
    public const int ShippedRetentionDays = 90;

    /// <summary>Revisão M2 (premissa para o PO): parado em pago, separado ou faturado há mais deste número de dias conta como encerrado.</summary>
    public const int StalledRetentionDays = 180;

    /// <summary>Revisão M1 (premissa para o PO): o pedido enviado pelo canal conta como encerrado este número de dias depois do pagamento.</summary>
    public const int ChannelRetentionDays = 90;

    /// <summary>O pedido já não precisa do endereço completo (pode ser anonimizado).</summary>
    public static bool AddressRetentionEnded(SalesOrder order, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Status is SalesOrderStatus.Delivered or SalesOrderStatus.Cancelled)
        {
            return true;
        }

        if (order.WithoutStockMovement && order.PaidAt is { } paid && paid.AddDays(ChannelRetentionDays) < now)
        {
            return true;
        }

        if (order.Status == SalesOrderStatus.Shipped)
        {
            return (order.ShippedAt ?? order.UpdatedAt).AddDays(ShippedRetentionDays) < now;
        }

        if (order.Status is SalesOrderStatus.Paid or SalesOrderStatus.Picked or SalesOrderStatus.Invoiced)
        {
            var last = new[] { order.PaidAt, order.PickedAt, order.InvoicedAt }.Max() ?? order.UpdatedAt;
            return last.AddDays(StalledRetentionDays) < now;
        }

        return false;
    }

    public string Module => "sales";

    public string Title => "Vendas";

    public async Task<PersonalDataSection?> ExportAsync(PersonalDataExportContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.PartyId is not { } party)
        {
            return null;
        }

        // Revisão B3: o arquivo traz também cidade, UF e IBGE (o que fica depois da anonimização também é do titular).
        var orders = await WithAddress(party, withCity: true).AsNoTracking().OrderBy(o => o.CreatedAt).ToListAsync(cancellationToken);
        return orders.Count == 0
            ? null
            : new PersonalDataSection(Module, Title,
            [
                new PersonalDataBlock("Endereço de entrega nos pedidos", Source, orders.Select(o => PersonalDataRecord.Of(o.CreatedAt,
                    ("Pedido", o.Number), ("Destinatário", o.ShipToName), ("CEP", o.ShipToZip), ("Endereço", Join(o.ShipToStreet, o.ShipToNumber, o.ShipToComplement)),
                    ("Bairro", o.ShipToDistrict), ("Cidade", o.ShipToCity), ("UF", o.ShipToState), ("Município (IBGE)", o.ShipToIbge),
                    ("Observação da entrega", o.ShipToNotes))).ToList()),
            ]);
    }

    public Task<PersonalDataAnonymizationPlan?> PlanAnonymizationAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, false, cancellationToken);

    public Task<PersonalDataAnonymizationPlan?> AnonymizeAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, true, cancellationToken);

    private async Task<PersonalDataAnonymizationPlan?> RunAsync(PersonalDataAnonymizationContext context, bool apply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.PartyId is not { } party)
        {
            return null;
        }

        var orders = await WithAddress(party, withCity: false).ToListAsync(ct);
        if (orders.Count == 0)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var closed = orders.Where(o => AddressRetentionEnded(o, now)).ToList();
        if (apply && closed.Count > 0)
        {
            foreach (var order in closed)
            {
                order.ClearShipToAddress();
            }

            await db.SaveChangesAsync(ct);
        }

        return new PersonalDataPlanBuilder(Module, Title)
            .Anonymize("Endereço de entrega dos pedidos encerrados (fica só cidade e UF)", Source, closed.Count)
            .Keep("Endereço de entrega dos pedidos em andamento: mantido até a entrega (ou o prazo de guarda)", Source, orders.Count - closed.Count)
            .Build();
    }

    /// <summary>Pedidos do titular com algum dado de entrega: o que a anonimização apaga e, no arquivo (<paramref name="withCity"/>), também cidade, UF e IBGE.</summary>
    private IQueryable<SalesOrder> WithAddress(Guid party, bool withCity) =>
        db.SalesOrders.Where(o => o.CustomerId == party && (o.ShipToName != null || o.ShipToZip != null || o.ShipToStreet != null || o.ShipToNumber != null
            || o.ShipToComplement != null || o.ShipToDistrict != null || o.ShipToNotes != null || o.ShipToIbge != null
            || (withCity && (o.ShipToCity != null || o.ShipToState != null))));

    private static string? Join(params string?[] parts)
    {
        var text = string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return text.Length == 0 ? null : text;
    }
}
