using System.Text;

namespace BemAqui.BuildingBlocks.Attachments;

/// <summary>Tipo aceito: extensões, content type gravado e verificação pelos primeiros bytes.</summary>
public sealed record AllowedFileType(string Name, string ContentType, string[] Extensions, Func<ReadOnlySpan<byte>, bool> MatchesContent);

/// <summary>
/// Allowlist de anexos (ADR 0009): pdf, png, jpg, webp, xml, xlsx, docx, csv, dwg, dxf, zip, até 25 MB.
/// Extensão e conteúdo (magic bytes) precisam concordar; SVG, HTML e executáveis nunca entram. O SVG é recusado com mensagem própria
/// (<see cref="SvgRefusedMessage"/>): a tela de imagem converte o SVG em PNG ou WebP antes de enviar (UX-01, revisão de segurança de 29/11/2026).
/// </summary>
public static class AttachmentPolicy
{
    public const long MaxSize = 25L * 1024 * 1024;

    public static readonly IReadOnlyList<AllowedFileType> Types =
    [
        new("PDF", "application/pdf", [".pdf"], b => StartsWith(b, "%PDF-"u8)),
        new("PNG", "image/png", [".png"], b => StartsWith(b, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])),
        new("JPEG", "image/jpeg", [".jpg", ".jpeg"], b => StartsWith(b, [0xFF, 0xD8, 0xFF])),
        new("WEBP", "image/webp", [".webp"], b => b.Length >= 12 && StartsWith(b, "RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)),
        new("XML", "application/xml", [".xml"], b => IsText(b) && TrimText(b).StartsWith('<') && !LooksLikeMarkupPage(b)),
        new("XLSX", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [".xlsx"], IsZip),
        new("DOCX", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", [".docx"], IsZip),
        new("ZIP", "application/zip", [".zip"], IsZip),
        new("CSV", "text/csv", [".csv"], b => IsText(b) && !LooksLikeMarkupPage(b)),
        new("DWG", "application/acad", [".dwg"], b => StartsWith(b, "AC10"u8)),
        new("DXF", "application/dxf", [".dxf"], b => IsText(b) && (TrimText(b).StartsWith('0') || TrimText(b).StartsWith("999", StringComparison.Ordinal))),
    ];

    /// <summary>
    /// Extrato bancário OFX (ADR 0009 adendo de 21/10/2026, BNK-03a): fora da lista geral; só o dono que o declara em
    /// <see cref="AttachmentOwnerRules.ExtraTypes"/> (<c>BankStatementBatch</c>) aceita. Conteúdo: cabeçalho OFX 1.x
    /// (<c>OFXHEADER:</c>) ou XML com a instrução ou a raiz <c>OFX</c> (2.x), sem página HTML.
    /// </summary>
    public static readonly AllowedFileType Ofx = new("OFX", "application/x-ofx", [".ofx"], IsOfx);

    public const string SvgRefusedMessage = "Envie a imagem em PNG, JPG ou WebP. O sistema converte o SVG automaticamente quando você usa a tela.";

    /// <summary>
    /// SVG pelo nome (<c>.svg</c>, <c>.svgz</c>) ou pelo conteúdo (texto que abre com marcação e tem <c>&lt;svg</c>, sem ser página HTML): nunca
    /// aceito, em dono nenhum (revisão de segurança da UX-01: SVG com <c>&lt;use&gt;</c> encadeado derruba o renderizador do PDF).
    /// </summary>
    public static bool LooksLikeSvg(string fileName, ReadOnlySpan<byte> head)
    {
        var extension = Path.GetExtension(fileName);
        if (string.Equals(extension, ".svg", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".svgz", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IsText(head))
        {
            return false;
        }

        var text = TrimText(head).ToLowerInvariant();
        return text.StartsWith('<') && text.Contains("<svg", StringComparison.Ordinal)
            && !text.Contains("<html", StringComparison.Ordinal) && !text.Contains("<!doctype html", StringComparison.Ordinal);
    }

    /// <summary>Tipo aceito para o nome e o início do conteúdo, ou null se recusado.</summary>
    public static AllowedFileType? Match(string fileName, ReadOnlySpan<byte> head) => Match(fileName, head, null);

    /// <summary>Como <see cref="Match(string, ReadOnlySpan{byte})"/>, mais os tipos só do dono (<paramref name="extraTypes"/>).</summary>
    public static AllowedFileType? Match(string fileName, ReadOnlySpan<byte> head, IReadOnlyCollection<AllowedFileType>? extraTypes)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        foreach (var type in extraTypes is null ? Types : Types.Concat(extraTypes))
        {
            if (type.Extensions.Contains(extension) && type.MatchesContent(head))
            {
                return type;
            }
        }

        return null;
    }

    public static bool IsOfx(ReadOnlySpan<byte> head)
    {
        if (!IsText(head) || LooksLikeMarkupPage(head))
        {
            return false;
        }

        var text = Encoding.Latin1.GetString(head).TrimStart('ï', '»', '¿', '﻿', ' ', '\t', '\r', '\n');
        if (text.StartsWith("OFXHEADER:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            && (text.Contains("<?OFX", StringComparison.OrdinalIgnoreCase) || text.Contains("<OFX>", StringComparison.OrdinalIgnoreCase));
    }

    private static bool StartsWith(ReadOnlySpan<byte> data, ReadOnlySpan<byte> prefix) => data.StartsWith(prefix);

    private static bool IsZip(ReadOnlySpan<byte> b) => b.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x03, 0x04]);

    private static bool IsText(ReadOnlySpan<byte> b) => b.Length > 0 && !b.Contains((byte)0);

    private static string TrimText(ReadOnlySpan<byte> b)
    {
        var text = Encoding.UTF8.GetString(b);
        return text.TrimStart('﻿', ' ', '\t', '\r', '\n');
    }

    // Conteúdo que um navegador executaria (HTML/SVG/script) é recusado mesmo com extensão de texto.
    private static bool LooksLikeMarkupPage(ReadOnlySpan<byte> b)
    {
        var text = Encoding.UTF8.GetString(b).ToLowerInvariant();
        return text.Contains("<html", StringComparison.Ordinal) || text.Contains("<svg", StringComparison.Ordinal)
            || text.Contains("<script", StringComparison.Ordinal) || text.Contains("<!doctype html", StringComparison.Ordinal);
    }
}
