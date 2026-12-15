using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.Fiscal.Application.Emitter;

/// <summary>Linha do documento simulado: código, descrição, quantidade e total.</summary>
public sealed record SimulatedFiscalPdfLine(string Code, string Description, decimal Quantity, decimal Total);

/// <summary>O que o DANFE ou o PDF da NFS-e simulados mostram.</summary>
public sealed record SimulatedFiscalPdfModel(
    string Title, string? Number, int? Series, string? AccessKey, string? Protocol, string? VerificationCode, string? RecipientName, decimal Total,
    IReadOnlyList<SimulatedFiscalPdfLine> Lines, bool Cancelled);

/// <summary>
/// DANFE e PDF de NFS-e do emissor simulado (INT-12b CA 7): documento do modelo único, fiscal (<see cref="IFiscalPdfDocument"/>, então o
/// <see cref="IPdfRenderer"/> aplica a marca "SEM VALOR FISCAL — AMBIENTE DE TESTE" da empresa de teste) e, por defesa, o mesmo texto na faixa, no
/// corpo e na marca "Simulação". Sem código de barras e sem QR Code.
/// </summary>
public sealed class SimulatedFiscalPdfDocument(PdfFrame frame, SimulatedFiscalPdfModel model)
    : PdfDocumentFrame(frame, Header(model)), IFiscalPdfDocument
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly string[] Columns = ["Código", "Descrição", "Qtde.", "Total"];

    private static PdfDocumentHeader Header(SimulatedFiscalPdfModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new PdfDocumentHeader(model.Title, model.Number, null, model.Cancelled ? PdfMark.Cancelled : PdfMark.Simulation, Notice: SimulatedFiscalRules.NoFiscalValue);
    }

    protected override void ComposeContent(IContainer container) => container.Column(col =>
    {
        col.Spacing(6);
        col.Item().Background(PdfTheme.WarnSurface).Padding(6).Text(SimulatedFiscalRules.NoFiscalValue + ". " + SimulatedFiscalRules.Marker + ": não foi à SEFAZ nem à prefeitura.")
            .FontColor(PdfTheme.WarnInk).SemiBold();
        if (model.Series is { } series)
        {
            col.Item().Text("Série " + series.ToString(CultureInfo.InvariantCulture) + (model.Number is { } n ? " · Nº " + n : string.Empty));
        }
        else if (model.Number is { } number)
        {
            col.Item().Text("Nº " + number);
        }

        if (model.AccessKey is { } key)
        {
            col.Item().Text("Chave de acesso (simulada, dígito verificador inválido): " + key).FontSize(PdfTheme.SmallFontSize);
        }

        if (model.Protocol is { } protocol)
        {
            col.Item().Text("Protocolo simulado: " + protocol);
        }

        if (model.VerificationCode is { } code)
        {
            col.Item().Text("Código de verificação simulado: " + code);
        }

        col.Item().Text("Destinatário: " + (model.RecipientName ?? "—"));
        if (model.Lines.Count > 0)
        {
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.RelativeColumn(1.2f);
                    c.RelativeColumn(4f);
                    c.RelativeColumn(1f);
                    c.RelativeColumn(1.4f);
                });
                foreach (var title in Columns)
                {
                    table.Cell().Background(PdfTheme.Surface).Padding(3).Text(title).SemiBold();
                }

                foreach (var line in model.Lines)
                {
                    table.Cell().BorderBottom(0.5f).BorderColor(PdfTheme.Line).Padding(3).Text(line.Code);
                    table.Cell().BorderBottom(0.5f).BorderColor(PdfTheme.Line).Padding(3).Text(line.Description);
                    table.Cell().BorderBottom(0.5f).BorderColor(PdfTheme.Line).Padding(3).AlignRight().Text(PdfTheme.Quantity(line.Quantity));
                    table.Cell().BorderBottom(0.5f).BorderColor(PdfTheme.Line).Padding(3).AlignRight().Text(line.Total.ToString("N2", PtBr));
                }
            });
        }

        col.Item().AlignRight().Text("Valor total: " + PdfTheme.Money(model.Total)).FontSize(PdfTheme.TitleFontSize).SemiBold();
        col.Item().Text(SimulatedFiscalRules.NoFiscalValue).FontColor(PdfTheme.WarnInk);
    });
}
