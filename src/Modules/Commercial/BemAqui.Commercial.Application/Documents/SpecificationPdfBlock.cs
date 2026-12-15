using BemAqui.BuildingBlocks.Pdf;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.Commercial.Application.Documents;

/// <summary>
/// O bloco "Especificação técnica" logo abaixo da linha do item, nos PDFs do orçamento e do contrato (CFG-03d CA 3 a 6 e 11). Só texto puro (<c>Text</c> não
/// interpreta marcação): as linhas, a nota das estimativas, a situação e o aviso de responsabilidade no rodapé do bloco.
/// </summary>
public static class SpecificationPdfBlock
{
    public static void Compose(IContainer container, SpecPdfBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        container.PaddingBottom(4).PaddingLeft(24).Background(PdfTheme.Surface).Padding(6).Column(col =>
        {
            col.Item().Text(SpecificationPdf.Title).SemiBold().FontSize(PdfTheme.SmallFontSize + 1);
            foreach (var line in block.Lines)
            {
                col.Item().Text(line).FontSize(PdfTheme.SmallFontSize + 1);
            }

            if (block.EstimateNote is { } note)
            {
                col.Item().PaddingTop(2).Text(note).FontSize(PdfTheme.SmallFontSize + 1).Italic();
            }

            col.Item().PaddingTop(2).Text(block.Situation).FontSize(PdfTheme.SmallFontSize + 1).SemiBold();
            if (block.Notice is { } notice)
            {
                col.Item().PaddingTop(3).Text(notice).FontSize(PdfTheme.SmallFontSize).FontColor(PdfTheme.Muted);
            }
        });
    }
}
