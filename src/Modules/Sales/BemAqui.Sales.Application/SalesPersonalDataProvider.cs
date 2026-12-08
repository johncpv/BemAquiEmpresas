using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// Vendas no arquivo do titular (LGPD, MKT-00i2): o endereço de entrega copiado nos pedidos pagos fora em que o titular é o cliente (<c>sales.orders.ship_to_*</c>).
/// Na anonimização, o pedido encerrado (entregue ou cancelado) perde o endereço (fica só cidade e UF, para a receita por região); o pedido em andamento o mantém
/// até a entrega, porque ainda precisa dele para despachar. O CPF/CNPJ do consumidor da venda tem o expurgo próprio (PP-26).
/// </summary>
[PersonalDataCovers(typeof(SalesOrder))]
public sealed class SalesPersonalDataProvider(ISalesDb db) : IPersonalDataProvider
{
    private const string Source = "sales.orders";

    public string Module => "sales";

    public string Title => "Vendas";

    public async Task<PersonalDataSection?> ExportAsync(PersonalDataExportContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.PartyId is not { } party)
        {
            return null;
        }

        var orders = await WithAddress(party).AsNoTracking().OrderBy(o => o.CreatedAt).ToListAsync(cancellationToken);
        return orders.Count == 0
            ? null
            : new PersonalDataSection(Module, Title,
            [
                new PersonalDataBlock("Endereço de entrega nos pedidos", Source, orders.Select(o => PersonalDataRecord.Of(o.CreatedAt,
                    ("Pedido", o.Number), ("Destinatário", o.ShipToName), ("CEP", o.ShipToZip), ("Endereço", Join(o.ShipToStreet, o.ShipToNumber, o.ShipToComplement)),
                    ("Bairro", o.ShipToDistrict), ("Cidade", o.ShipToCity), ("UF", o.ShipToState), ("Observação da entrega", o.ShipToNotes))).ToList()),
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

        var orders = await WithAddress(party).ToListAsync(ct);
        if (orders.Count == 0)
        {
            return null;
        }

        var closed = orders.Where(o => o.Status is SalesOrderStatus.Delivered or SalesOrderStatus.Cancelled).ToList();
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
            .Keep("Endereço de entrega dos pedidos em andamento: mantido até a entrega", Source, orders.Count - closed.Count)
            .Build();
    }

    private IQueryable<SalesOrder> WithAddress(Guid party) =>
        db.SalesOrders.Where(o => o.CustomerId == party && (o.ShipToName != null || o.ShipToZip != null || o.ShipToStreet != null || o.ShipToNumber != null
            || o.ShipToComplement != null || o.ShipToDistrict != null || o.ShipToNotes != null));

    private static string? Join(params string?[] parts)
    {
        var text = string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return text.Length == 0 ? null : text;
    }
}
