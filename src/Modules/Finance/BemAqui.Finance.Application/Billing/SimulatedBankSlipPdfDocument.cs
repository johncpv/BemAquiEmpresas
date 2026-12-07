using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.Finance.Domain;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.Finance.Application;

/// <summary>
/// PDF do boleto do banco simulado (INT-12b CA 3): documento do modelo único com a marca "Simulação", sem a imagem do código de barras (ITF) e sem QR Code. A
/// marca d'água "AMBIENTE DE TESTE" é aplicada pelo <see cref="IPdfRenderer"/> (CA 8); o aviso também vai na faixa e no corpo, por defesa. Sem dado do pagador.
/// </summary>
public sealed class SimulatedBankSlipPdfDocument(PdfFrame frame, SimulatedBankSlip slip)
    : PdfDocumentFrame(frame, new PdfDocumentHeader("Boleto simulado", slip.OurNumber, slip.DueDate, PdfMark.Simulation, Notice: NoticeText))
{
    public const string NoticeText = "Boleto simulado do ambiente de teste: não é pagável";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    protected override void ComposeContent(IContainer container) => container.Column(col =>
    {
        col.Spacing(6);
        col.Item().Background(PdfTheme.WarnSurface).Padding(6)
            .Text(NoticeText + ". Sem código de barras e sem QR Code; a linha abaixo tem dígitos verificadores inválidos.").FontColor(PdfTheme.WarnInk).SemiBold();
        col.Item().Text("Código da solicitação: " + slip.RequestId);
        col.Item().Text("Vencimento: " + slip.DueDate.ToString("dd/MM/yyyy", PtBr));
        col.Item().Text("Valor: " + slip.Amount.ToString("C", PtBr));
        col.Item().Text("Linha digitável (simulada): " + slip.DigitableLine).FontSize(PdfTheme.SmallFontSize);
        col.Item().Text("No lugar do Pix: " + slip.PixText).FontSize(PdfTheme.SmallFontSize);
    });
}
