using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Inventory.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.Sales.Application;

/// <summary>Linha da lista de separação: produto (a descrição do produto vendável, que já identifica a variação), quantidade e unidade.</summary>
public sealed record PickingListLine(int Sequence, string Product, decimal Quantity, string Unit);

/// <summary>
/// O que a lista de separação mostra (VND-02b-1 CA 3, LGPD): <b>só</b> o número do pedido, o local (o da venda, um por pedido) e as linhas. Sem cliente:
/// nem nome, nem CPF/CNPJ, nem telefone, nem endereço (quem separa não precisa). Sem preço nem custo.
/// </summary>
public sealed record PickingListModel(string OrderNumber, string Location, DateOnly IssuedOn, IReadOnlyList<PickingListLine> Lines);

/// <summary>"Imprimir lista" (CA 1 e 3): a lista de separação do pedido pago em diante, em PDF no modelo único (ADR 0045).</summary>
public sealed class SalesOrderPickingListService(ISalesDb db, ILocations locations, PdfFrameFactory frames, IPdfRenderer renderer, IAuditWriter audit, TimeProvider clock)
{
    public const string UnavailableCode = "picking_list_unavailable";

    /// <summary>Pedido inexistente ou de outro tenant: 404 igual (o banco é do tenant). Antes do pagamento ou cancelado: 409.</summary>
    public async Task<Result<(byte[] Content, string FileName)>> PdfAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var model = await ModelAsync(orderId, cancellationToken);
        if (model.IsFailure)
        {
            return model.Error!;
        }

        var bytes = await renderer.RenderAsync(new PickingListPdfDocument(await frames.CreateAsync(cancellationToken), model.Value), cancellationToken);
        await audit.RecordExportAsync(nameof(SalesOrder), orderId.ToString(), "picking-list", model.Value.Lines.Count, cancellationToken);
        return (bytes, "separacao-" + model.Value.OrderNumber + ".pdf");
    }

    public async Task<Result<PickingListModel>> ModelAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await db.SalesOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return SalesOrderService.NotFound();
        }

        if (order.Status is not (SalesOrderStatus.Paid or SalesOrderStatus.Picked or SalesOrderStatus.Invoiced or SalesOrderStatus.Shipped or SalesOrderStatus.Delivered))
        {
            return Error.Conflict(UnavailableCode, "A lista de separação sai depois do pagamento do pedido.");
        }

        // O local é o da venda (a baixa saiu dele); um por pedido.
        var locationId = order.SaleId is { } saleId
            ? await db.Sales.AsNoTracking().Where(s => s.Id == saleId).Select(s => s.StockLocationId).FirstOrDefaultAsync(cancellationToken) ?? order.StockLocationId
            : order.StockLocationId;
        var location = (await locations.FindAsync([locationId], cancellationToken)) is [var first, ..] ? first.Name : "Local do pedido";
        var lines = await db.SalesOrderLines.AsNoTracking().Where(l => l.OrderId == orderId).OrderBy(l => l.LineNumber)
            .Select(l => new PickingListLine(l.LineNumber, l.Description, l.Quantity, l.UnitCode)).ToListAsync(cancellationToken);
        return new PickingListModel(order.Number, location, BusinessTime.Today(clock), lines);
    }
}

/// <summary>Layout da lista de separação: local, a tabela de linhas com a caixa "Separado" e as assinaturas. "Não é documento fiscal" fecha o corpo.</summary>
public sealed class PickingListPdfDocument : PdfDocumentFrame
{
    public const string Title = "Lista de separação";
    public const string NotFiscal = "Lista de separação: não é documento fiscal. Separar não baixa o estoque (a baixa foi na venda).";

    private static readonly CultureInfo PtBr = PdfTheme.PtBr;
    private static readonly string[] Columns = ["#", "Produto", "Qtd.", "Un.", "Separado"];
    private readonly PickingListModel _model;

    public PickingListPdfDocument(PdfFrame frame, PickingListModel model)
        : base(frame, new PdfDocumentHeader(Title, model?.OrderNumber, model?.IssuedOn)) => _model = model ?? throw new ArgumentNullException(nameof(model));

    protected override void ComposeContent(IContainer container) => container.Column(col =>
    {
        col.Spacing(10);
        col.Item().Text("Local: " + _model.Location).SemiBold();
        col.Item().Element(Lines);
        col.Item().PaddingTop(28).Row(row =>
        {
            row.RelativeItem().Element(e => Signature(e, "Separado por (nome e assinatura)"));
            row.ConstantItem(24);
            row.RelativeItem().Element(e => Signature(e, "Conferido por (nome e assinatura)"));
        });
        col.Item().PaddingTop(6).Text(NotFiscal).FontSize(PdfTheme.SmallFontSize).FontColor(PdfTheme.Muted);
    });

    private void Lines(IContainer c) => c.Table(table =>
    {
        table.ColumnsDefinition(cols =>
        {
            cols.ConstantColumn(24);
            cols.RelativeColumn(6);
            cols.ConstantColumn(60);
            cols.ConstantColumn(34);
            cols.ConstantColumn(56);
        });
        table.Header(h =>
        {
            foreach (var title in Columns)
            {
                HeaderCell(h.Cell()).Text(title).SemiBold();
            }
        });
        foreach (var line in _model.Lines)
        {
            BodyCell(table.Cell()).Text(line.Sequence.ToString(PtBr));
            BodyCell(table.Cell()).Text(line.Product);
            BodyCell(table.Cell()).AlignRight().Text(line.Quantity.ToString("0.####", PtBr));
            BodyCell(table.Cell()).PaddingLeft(4).Text(line.Unit);
            BodyCell(table.Cell()).AlignCenter().Width(12).Height(12).Border(1).BorderColor(PdfTheme.Line);
        }
    });
}
