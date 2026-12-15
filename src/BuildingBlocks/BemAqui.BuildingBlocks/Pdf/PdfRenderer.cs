using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace BemAqui.BuildingBlocks.Pdf;

/// <summary>Geração de PDF (ADR 0022): os layouts ficam nos módulos; trocar de biblioteca muda só o renderer e os layouts.</summary>
public interface IPdfRenderer
{
    Task<byte[]> RenderAsync(IDocument document, CancellationToken cancellationToken = default);
}

/// <summary>
/// QuestPDF com a licença Community (adendo da ADR 0022, P-21) e a Archivo embutida; <c>UseSystemFonts = false</c>, então
/// o PDF nunca depende de fonte instalada (a imagem Alpine não tem nenhuma).
/// <para>
/// Ponto único de renderização (INT-12b CA 8): numa empresa de teste, todo PDF sai com a marca d'água <see cref="SandboxPdfMark"/> em todas as
/// páginas, aplicada aqui e não em cada documento (o teste de arquitetura barra <c>GeneratePdf</c> fora desta pasta). Sem tenant resolvido ou
/// em empresa real, o PDF sai como o documento o compôs. Registrado por escopo, porque depende do tenant da requisição.
/// </para>
/// </summary>
public sealed class QuestPdfRenderer : IPdfRenderer
{
    public const string FontFamily = "Archivo";

    /// <summary>
    /// Lado da página quadrada da marca: cabe inteira na A4 em pé e deitada (595 x 842 pt) e o qpdf a centraliza em cada página; em página
    /// menor (etiqueta do patrimônio), o qpdf a reduz para caber.
    /// </summary>
    private const float MarkPageSide = 595;

    private static readonly Lazy<bool> Configured = new(Configure);

    private readonly ITenantContext? _tenant;

    public QuestPdfRenderer()
        : this(null)
    {
    }

    public QuestPdfRenderer(ITenantContext? tenant)
    {
        _ = Configured.Value;
        _tenant = tenant;
    }

    public Task<byte[]> RenderAsync(IDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var mark = SandboxPdfMark.For(document, SandboxEffects.Of(_tenant)); // INT-12b CA 8 e DEMO-02 CA 13
        return Task.Run(() => mark is not null ? WithSandboxMark(document, mark) : document.GeneratePdf(), cancellationToken);
    }

    /// <summary>
    /// INT-12b CA 8: o QuestPDF não deixa embrulhar a página de um <see cref="IDocument"/> qualquer (<c>Page</c> é extensão sobre tipo interno),
    /// então o documento é renderizado como está e recebe por cima, pelo qpdf que vem com o QuestPDF, uma página só com a marca, repetida em
    /// todas as páginas. A marca é texto do PDF (dá para achar e não some ao imprimir). Os arquivos temporários têm nome aleatório e são apagados
    /// no fim, com erro ou sem.
    /// </summary>
    private static byte[] WithSandboxMark(IDocument document, string text)
    {
        var folder = Path.GetTempPath();
        var id = Guid.NewGuid().ToString("N");
        var source = Path.Combine(folder, $"bq-pdf-{id}-src.pdf");
        var mark = Path.Combine(folder, $"bq-pdf-{id}-mark.pdf");
        var output = Path.Combine(folder, $"bq-pdf-{id}-out.pdf");
        try
        {
            document.GeneratePdf(source);
            new SandboxMarkDocument(text).GeneratePdf(mark);
            DocumentOperation.LoadFile(source)
                .OverlayFile(new DocumentOperation.LayerConfiguration { FilePath = mark, RepeatSourcePages = "1" })
                .Save(output);
            return File.ReadAllBytes(output);
        }
        finally
        {
            foreach (var path in new[] { source, mark, output })
            {
                TryDelete(path);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Apagar o temporário é limpeza: falhar aqui não pode derrubar o PDF já gerado.
        }
    }

    /// <summary>A página da marca d'água da empresa de teste (INT-12b CA 8): só o texto na diagonal, na cor de marca d'água do <see cref="PdfTheme"/>.</summary>
    private sealed class SandboxMarkDocument(string text) : IDocument
    {
        public DocumentMetadata GetMetadata() => new() { Creator = "BemAqui Empresas" };

        public void Compose(IDocumentContainer container) => container.Page(page =>
        {
            page.Size(MarkPageSide, MarkPageSide, Unit.Point);
            page.Margin(0);
            page.DefaultTextStyle(t => t.FontFamily(FontFamily));
            page.Content().AlignCenter().AlignMiddle().Rotate(-30).Text(text).FontSize(text.Length > 20 ? 22 : 40).Bold().FontColor(PdfTheme.Watermark);
        });
    }

    private static bool Configure()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.UseSystemFonts = false;
        var assembly = typeof(QuestPdfRenderer).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            FontManager.RegisterFontFromStream(stream);
        }

        return true;
    }

    /// <summary>Para os testes: as fontes que o renderer embute.</summary>
    internal static IReadOnlyList<string> EmbeddedFonts() =>
        typeof(QuestPdfRenderer).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)).ToList();

}
