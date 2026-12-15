using QuestPDF.Infrastructure;

namespace BemAqui.BuildingBlocks.Pdf;

/// <summary>
/// Documento fiscal (DANFE, PDF de NFS-e): numa empresa de teste, a marca d'água aplicada pelo <see cref="IPdfRenderer"/> é
/// <see cref="SandboxPdfMark.FiscalText"/> no lugar de <see cref="SandboxPdfMark.Text"/> (INT-12b CA 7 e 8).
/// </summary>
public interface IFiscalPdfDocument : IDocument
{
}

/// <summary>Textos da marca d'água da empresa de teste (INT-12b CA 8), aplicada no ponto único de renderização.</summary>
public static class SandboxPdfMark
{
    public const string Text = "AMBIENTE DE TESTE";
    public const string FiscalText = "SEM VALOR FISCAL — AMBIENTE DE TESTE";

    public static string For(IDocument document) => document is IFiscalPdfDocument ? FiscalText : Text;
}
