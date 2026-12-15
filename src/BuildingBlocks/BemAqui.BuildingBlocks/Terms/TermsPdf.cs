using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>
/// Seção de termos no modelo único de PDF (COM-10a CA 14 e 16): título da seção, títulos, cláusulas numeradas, listas e negrito, tudo como texto
/// (QuestPDF não interpreta marcação). Usada por todo documento com termos.
/// </summary>
public static class TermsPdf
{
    public static void Compose(IContainer container, string section, IReadOnlyList<TermsBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(blocks);
        container.Column(col =>
        {
            col.Spacing(4);
            col.Item().PaddingBottom(2).Text(section).SemiBold().FontSize(11);
            foreach (var block in blocks)
            {
                switch (block.Kind)
                {
                    case TermsBlockKind.Title:
                        col.Item().PaddingTop(4).Text(t => Spans(t, block.Spans, emphasis: true));
                        break;
                    case TermsBlockKind.Clause:
                        col.Item().PaddingTop(4).Text(t =>
                        {
                            t.Span((block.Number ?? 0).ToString(CultureInfo.InvariantCulture) + ". ").SemiBold();
                            Spans(t, block.Spans, emphasis: true);
                        });
                        break;
                    case TermsBlockKind.Bullet:
                        col.Item().PaddingLeft(10).Row(row =>
                        {
                            row.ConstantItem(10).Text("•");
                            row.RelativeItem().Text(t => Spans(t, block.Spans, emphasis: false));
                        });
                        break;
                    case TermsBlockKind.Numbered:
                        col.Item().PaddingLeft(10).Row(row =>
                        {
                            row.ConstantItem(18).Text((block.Number ?? 0).ToString(CultureInfo.InvariantCulture) + ".");
                            row.RelativeItem().Text(t => Spans(t, block.Spans, emphasis: false));
                        });
                        break;
                    default:
                        col.Item().Text(t => Spans(t, block.Spans, emphasis: false));
                        break;
                }
            }
        });
    }

    private static void Spans(TextDescriptor text, IReadOnlyList<TermsSpan> spans, bool emphasis)
    {
        foreach (var span in spans)
        {
            var piece = text.Span(span.Text);
            if (span.Bold || emphasis)
            {
                piece.SemiBold();
            }
        }
    }
}
