using System.Text.RegularExpressions;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// INT-12b CA 8: a marca d'água da empresa de teste é aplicada no ponto único de renderização (<c>IPdfRenderer</c>), então nenhum código de
/// <c>src/</c> renderiza um documento do QuestPDF por fora dele, e a lista dos tipos de documento é conferida (cada tipo novo entra no teste que
/// procura a marca em cada exemplar).
/// </summary>
public partial class PdfRenderingRulesTests
{
    /// <summary>A pasta do ponto único: só aqui o QuestPDF gera o arquivo.</summary>
    private const string RendererFolder = "src/BuildingBlocks/BemAqui.BuildingBlocks/Pdf/";

    /// <summary>
    /// Tipos que implementam <c>IDocument</c> direto, fora do <c>PdfDocumentFrame</c>. Tipo novo aqui precisa de um exemplar no teste da marca
    /// (<c>SandboxWatermarkTests</c> da integração), que prova que ele sai marcado em empresa de teste.
    /// </summary>
    private static readonly string[] DirectDocuments =
    [
        "PdfDocumentFrame", // a base do modelo único (ADR 0045): todos os que herdam dela
        "DanfePreviewDocument", // DANFE de prévia e de reserva (fiscal)
        "AssetLabelPdfDocument", // etiqueta do patrimônio (página pequena)
        "SandboxMarkDocument", // a própria página da marca, dentro do renderer
    ];

    [GeneratedRegex(@"\.(GeneratePdf|GenerateXps|GenerateImages|GenerateSvg|ShowInCompanion|ShowInPreviewer)(?![A-Za-z0-9_])|\bDocumentOperation\s*\.")]
    private static partial Regex DirectRendering();

    [GeneratedRegex(@"\b(?:class|record)\s+([A-Za-z0-9_]+)[^{;]*?[:,]\s*(?:QuestPDF\.Infrastructure\.)?(IDocument|IFiscalPdfDocument|PdfDocumentFrame)\b")]
    private static partial Regex DocumentType();

    private static IEnumerable<(string Path, string Text)> Sources() =>
        Directory.EnumerateDirectories(Path.Combine(Solution.RootDirectory, "src")).Where(d => Path.GetFileName(d) != "Web") // o front (e o node_modules) fica fora
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Solution.RootDirectory, f).Replace('\\', '/'), File.ReadAllText(f)));

    private static List<(string Path, string Type, string Base)> DocumentTypes() =>
        Sources().SelectMany(s => DocumentType().Matches(s.Text).Select(m => (s.Path, m.Groups[1].Value, m.Groups[2].Value))).ToList();

    [Fact]
    public void Documento_so_e_renderizado_pelo_ponto_unico()
    {
        var problems = Sources()
            .Where(s => !s.Path.StartsWith(RendererFolder, StringComparison.Ordinal))
            .SelectMany(s => s.Text.Split('\n').Select((line, i) => (s.Path, Line: i + 1, Text: line)))
            .Where(l => DirectRendering().IsMatch(l.Text))
            .Select(l => $"{l.Path}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        problems.Should().BeEmpty("o PDF sai só pelo IPdfRenderer, que aplica a marca d'água da empresa de teste (INT-12b CA 8)");
    }

    [Fact]
    public void Lista_dos_tipos_de_documento_esta_conferida()
    {
        var types = DocumentTypes();
        var direct = types.Where(t => t.Base != "PdfDocumentFrame").Select(t => t.Type).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        direct.Should().BeEquivalentTo(DirectDocuments,
            "documento fora do PdfDocumentFrame entra na lista e ganha um exemplar no teste que procura a marca d'água (INT-12b CA 8)");

        var framed = types.Where(t => t.Base == "PdfDocumentFrame").Select(t => t.Type).ToHashSet(StringComparer.Ordinal);
        framed.Should().Contain(["TabularPdfDocument", "CashSessionPdfDocument"], "a exportação de listas e o relatório do caixa do PDV usam o frame");
        types.Should().Contain(t => t.Type == "DanfePreviewDocument" && t.Base == "IFiscalPdfDocument", "o DANFE leva a marca fiscal (\"SEM VALOR FISCAL\")");
    }

    [Fact]
    public void Termos_so_entram_em_documento_do_frame()
    {
        // TermsPdf não é um IDocument: é a seção de termos que os documentos do frame compõem; a marca chega a ela pelo documento que a usa.
        var framedFiles = DocumentTypes().Where(t => t.Base == "PdfDocumentFrame").Select(t => t.Path).ToHashSet(StringComparer.Ordinal);
        var users = Sources().Where(s => s.Text.Contains("TermsPdf.Compose(", StringComparison.Ordinal) && !s.Path.EndsWith("/TermsPdf.cs", StringComparison.Ordinal)).ToList();

        users.Should().NotBeEmpty();
        users.Select(s => s.Path).Where(p => !framedFiles.Contains(p)).Should().BeEmpty("a seção de termos só aparece dentro de documento que passa pelo IPdfRenderer");
    }
}
