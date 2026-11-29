using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace BemAqui.BuildingBlocks.Attachments;

/// <summary>Resultado da limpeza do SVG: o conteúdo regravado ou o motivo da recusa (PT-BR).</summary>
public sealed record SvgSanitizeResult(byte[]? Content, string? Error)
{
    public bool IsSuccess => Content is not null;
}

/// <summary>
/// Limpeza do SVG dos donos de logo (UX-01 CA 9): lido sem DTD nem entidades e com limites, recusado quando traz conteúdo ativo (script,
/// <c>foreignObject</c>, imagem embutida ou externa, <c>&lt;style&gt;</c>, atributo <c>on*</c>, <c>javascript:</c>, href que não é âncora interna,
/// <c>url()</c> externo) e regravado do zero só com os elementos e atributos da allowlist (metadados de editor e o resto somem).
/// </summary>
public static partial class SvgSanitizer
{
    public const string SvgNamespace = "http://www.w3.org/2000/svg";
    public const string XlinkNamespace = "http://www.w3.org/1999/xlink";
    public const int MaxCharacters = 1024 * 1024;
    public const int MaxElements = 5000;
    public const int MaxDepth = 32;

    public const string InvalidMessage = "Não foi possível ler este SVG. Envie outro arquivo em PNG, JPG, WebP ou SVG.";
    public const string ActiveContentMessage = "O SVG tem script, link externo ou imagem embutida e não foi aceito. Exporte o logo de novo sem esses elementos, ou envie em PNG.";

    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "foreignObject", "iframe", "embed", "object", "image", "style", "handler", "listener", "audio", "video", "canvas", "html", "body", "frame",
        "frameset", "applet", "base", "link", "meta", "feImage",
    };

    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "defs", "linearGradient", "radialGradient", "stop",
        "clipPath", "mask", "use", "symbol", "title", "desc", "pattern",
    };

    private static readonly HashSet<string> TextElements = new(StringComparer.Ordinal) { "text", "tspan", "title", "desc" };

    private static readonly HashSet<string> Attributes = new(StringComparer.Ordinal)
    {
        "id", "d", "x", "y", "x1", "y1", "x2", "y2", "cx", "cy", "r", "rx", "ry", "fx", "fy", "dx", "dy", "width", "height", "viewBox", "preserveAspectRatio",
        "points", "transform", "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit",
        "stroke-dasharray", "stroke-dashoffset", "stroke-opacity", "opacity", "offset", "stop-color", "stop-opacity", "gradientUnits", "gradientTransform",
        "spreadMethod", "clip-path", "clip-rule", "clipPathUnits", "mask", "maskUnits", "maskContentUnits", "patternUnits", "patternContentUnits",
        "patternTransform", "font-family", "font-size", "font-weight", "font-style", "text-anchor", "dominant-baseline", "letter-spacing", "word-spacing",
        "visibility", "display", "color", "style", "version", "overflow", "paint-order", "vector-effect", "shape-rendering", "text-rendering", "refX", "refY",
    };

    [GeneratedRegex(@"^#[A-Za-z0-9_.:\-]{1,200}$")]
    private static partial Regex InternalReference();

    [GeneratedRegex(@"url\s*\(\s*(['""]?)\s*#[A-Za-z0-9_.:\-]{1,200}\s*\1\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex InternalUrl();

    [GeneratedRegex(@"^[#A-Za-z0-9 .,%()\-+'""]*$")]
    private static partial Regex SafeStyleValue();

    /// <summary>Conteúdo parece SVG (texto com a raiz <c>&lt;svg</c> depois do prólogo), para o <see cref="AttachmentPolicy.Svg"/>.</summary>
    public static bool LooksLikeSvg(ReadOnlySpan<byte> head)
    {
        if (head.IsEmpty || head.Contains((byte)0))
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(head).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return text.StartsWith('<') && text.Contains("<svg", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("<html", StringComparison.OrdinalIgnoreCase) && !text.Contains("<!doctype html", StringComparison.OrdinalIgnoreCase);
    }

    public static SvgSanitizeResult Sanitize(ReadOnlySpan<byte> content)
    {
        if (content.Length == 0 || content.Length > MaxCharacters)
        {
            return new(null, InvalidMessage);
        }

        var bytes = content.ToArray();
        try
        {
            if (Inspect(bytes) is { } refused)
            {
                return new(null, refused);
            }

            return Rewrite(bytes);
        }
        catch (XmlException)
        {
            return new(null, InvalidMessage);
        }
    }

    private static XmlReader Reader(byte[] bytes) => XmlReader.Create(new MemoryStream(bytes, writable: false), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCharacters,
        MaxCharactersFromEntities = 0,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    });

    /// <summary>Primeira passada: estrutura e limites, e recusa de qualquer conteúdo ativo em qualquer lugar do arquivo (mesmo dentro do que seria removido).</summary>
    private static string? Inspect(byte[] bytes)
    {
        using var reader = Reader(bytes);
        var elements = 0;
        var rootSeen = false;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (!rootSeen)
            {
                rootSeen = true;
                if (reader.LocalName != "svg" || reader.NamespaceURI != SvgNamespace)
                {
                    return InvalidMessage;
                }
            }

            if (++elements > MaxElements || reader.Depth >= MaxDepth)
            {
                return InvalidMessage;
            }

            if (Forbidden.Contains(reader.LocalName))
            {
                return ActiveContentMessage;
            }

            if (reader.HasAttributes)
            {
                while (reader.MoveToNextAttribute())
                {
                    if (ActiveAttribute(reader.LocalName, reader.Prefix, reader.Value))
                    {
                        return ActiveContentMessage;
                    }
                }

                reader.MoveToElement();
            }
        }

        return rootSeen ? null : InvalidMessage;
    }

    private static bool ActiveAttribute(string name, string prefix, string value)
    {
        if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) && prefix != "xmlns")
        {
            return true;
        }

        var compact = new string(value.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)).ToArray());
        if (compact.Contains("javascript:", StringComparison.OrdinalIgnoreCase) || compact.Contains("data:", StringComparison.OrdinalIgnoreCase)
            || compact.Contains("expression(", StringComparison.OrdinalIgnoreCase) || compact.Contains("@import", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name == "href" && prefix != "xmlns" && !InternalReference().IsMatch(value.Trim()))
        {
            return true;
        }

        // url() só para âncora interna (gradiente, máscara, recorte).
        return value.Contains("url", StringComparison.OrdinalIgnoreCase) && InternalUrl().Replace(value, string.Empty).Contains("url", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Segunda passada: regrava só o que está na allowlist; elemento desconhecido sai com tudo o que tem dentro.</summary>
    private static SvgSanitizeResult Rewrite(byte[] bytes)
    {
        using var reader = Reader(bytes);
        using var output = new MemoryStream();
        var hasSize = false;
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true, Indent = false }))
        {
            var stack = new Stack<string>();
            var root = true;
            reader.Read();
            while (!reader.EOF)
            {
                if (reader.NodeType == XmlNodeType.Element && (reader.NamespaceURI != SvgNamespace || !Elements.Contains(reader.LocalName)))
                {
                    // Skip já leva ao nó seguinte ao fim do elemento: nada de Read aqui.
                    reader.Skip();
                    continue;
                }

                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        WriteElement(reader, writer, stack, root, ref hasSize);
                        root = false;
                        break;
                    case XmlNodeType.EndElement when stack.Count > 0:
                        stack.Pop();
                        writer.WriteEndElement();
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace when stack.Count > 0 && TextElements.Contains(stack.Peek()):
                        writer.WriteString(reader.Value);
                        break;
                }

                reader.Read();
            }
        }

        return hasSize ? new(output.ToArray(), null) : new(null, "O SVG precisa ter viewBox ou largura e altura. Exporte o logo de novo ou envie em PNG.");
    }

    private static void WriteElement(XmlReader reader, XmlWriter writer, Stack<string> stack, bool root, ref bool hasSize)
    {
        var name = reader.LocalName;
        var empty = reader.IsEmptyElement;
        writer.WriteStartElement(name, SvgNamespace);
        if (root)
        {
            writer.WriteAttributeString("xmlns", "xlink", "http://www.w3.org/2000/xmlns/", XlinkNamespace);
        }

        string? width = null, height = null, viewBox = null;
        if (reader.HasAttributes)
        {
            while (reader.MoveToNextAttribute())
            {
                var attr = reader.LocalName;
                var value = reader.Value;
                if (reader.Prefix == "xmlns" || (reader.Prefix.Length == 0 && attr == "xmlns"))
                {
                    continue;
                }

                if (attr == "href" && (reader.NamespaceURI == XlinkNamespace || reader.NamespaceURI.Length == 0))
                {
                    if (name == "use" && InternalReference().IsMatch(value.Trim()))
                    {
                        writer.WriteAttributeString("xlink", "href", XlinkNamespace, value.Trim());
                    }

                    continue;
                }

                if (reader.NamespaceURI.Length != 0 || !Attributes.Contains(attr))
                {
                    continue;
                }

                var clean = attr == "style" ? Style(value) : value;
                if (clean.Length > 0)
                {
                    writer.WriteAttributeString(attr, clean);
                }

                if (root)
                {
                    width = attr == "width" ? value : width;
                    height = attr == "height" ? value : height;
                    viewBox = attr == "viewBox" ? value : viewBox;
                }
            }

            reader.MoveToElement();
        }

        if (root)
        {
            hasSize = !string.IsNullOrWhiteSpace(viewBox) || (!string.IsNullOrWhiteSpace(width) && !string.IsNullOrWhiteSpace(height));
        }

        if (empty)
        {
            writer.WriteEndElement();
        }
        else
        {
            stack.Push(name);
        }
    }

    /// <summary>Atributo <c>style</c>: só propriedades de apresentação da allowlist, com valor simples (cor, número, âncora interna).</summary>
    private static string Style(string value)
    {
        var kept = new List<string>();
        foreach (var declaration in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var property = declaration[..colon].Trim().ToLowerInvariant();
            var v = declaration[(colon + 1)..].Trim();
            var withoutUrls = InternalUrl().Replace(v, string.Empty);
            if (property != "style" && Attributes.Contains(property) && SafeStyleValue().IsMatch(withoutUrls) && !withoutUrls.Contains('(', StringComparison.Ordinal))
            {
                kept.Add(property + ":" + v);
            }
        }

        return string.Join(";", kept);
    }
}
