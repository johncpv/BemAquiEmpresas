using System.Globalization;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;

namespace BemAqui.Commercial.Application;

// CFG-03d: a especificação do memorial como bloco próprio dos PDFs do orçamento e do contrato, fora do TermsMarkup (A-10). Tudo aqui é texto puro, limpo e
// limitado (S-9); nunca custo, fórmula, constante, id de regra nem o motivo do motor (o Configurador já entrega só rótulo, valor, unidade e "estimado").

/// <summary>Linha da especificação (rótulo, valor em texto, unidade, estimativa), como a cópia do item e o snapshot do contrato a guardam.</summary>
public sealed record SnapshotSpecLine(string Label, string Value, string? Unit, bool Estimated);

/// <summary>
/// O memorial vendido de um item, no snapshot do contrato (CFG-03d CA 9): a identidade (raiz, número, revisão, hashes) e o que o PDF precisa para mostrar o bloco
/// sem consultar o memorial de novo (situação, quem validou, aviso de responsabilidade, especificação). <c>ValidatedHash</c> é nulo quando a trava deixou
/// aprovar sem validar. O snapshot é a prova do que foi vendido: só um aditivo o altera.
/// </summary>
public sealed record SnapshotConfiguration(
    Guid RootId,
    string Number,
    int Revision,
    int? ConfiguratorRevision,
    string? ResultHash,
    string? ValidatedHash,
    bool Validated,
    string? ValidatedByName,
    DateTimeOffset? ValidatedAt,
    string? ProfessionalRegister,
    string? ResponsibilityNotice,
    IReadOnlyList<SnapshotSpecLine> Specification);

/// <summary>A cópia da especificação aplicada que o item do orçamento guarda (<c>quote_items.configuration_spec</c>): sem custo e nunca "validada".</summary>
public sealed record QuoteSpecCopy(int ConfiguratorRevision, string ResponsibilityNotice, IReadOnlyList<SnapshotSpecLine> Lines);

/// <summary>O bloco "Especificação técnica" pronto para o PDF: as linhas de texto puro, a situação e o aviso. Montado sem banco.</summary>
public sealed record SpecPdfBlock(
    IReadOnlyList<string> Lines, string? EstimateNote, string Situation, bool PriceSubjectToValidation, string? Notice)
{
    /// <summary>Linhas que o bloco ocupa no documento: o título, cada linha, a nota das estimativas, a situação e o aviso (para o teto do PDF).</summary>
    public int LineCount => 1 + Lines.Count + (EstimateNote is null ? 0 : 1) + 1 + (Notice is null ? 0 : 1);
}

/// <summary>Montagem pura do bloco (CA 3 a 7), limpeza de texto e a cópia gravada no item.</summary>
public static class SpecificationPdf
{
    public const string Title = "Especificação técnica";
    public const string PriceSubjectText = "Preço sujeito à validação técnica";
    public const string SubjectSituation = "Especificação sujeita à validação técnica";
    public const int LabelMax = 80;
    public const int ValueMax = 120;
    public const int UnitMax = 20;
    public const int NoticeMax = 500;
    public const int NameMax = 80;
    public const int RegisterMax = 40;
    public const string EstimatedMark = "(estimado)";

    /// <summary>A situação "Validado" como o Configurador a grava (o Comercial não referencia o domínio dele).</summary>
    public const string ValidatedStatus = "Validated";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Texto puro: caracteres de controle e de formatação (inclusive os que invertem a direção do texto) saem, espaços repetidos viram um, e o tamanho é limitado
    /// (com reticências). Nada é interpretado: o PDF recebe o texto como está, e <c>{campo}</c> ou <c>&lt;b&gt;</c> aparecem literalmente.
    /// </summary>
    public static string Clean(string? text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, max + 1));
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || rune.Value == 0xFFFD)
            {
                space = builder.Length > 0;
                continue;
            }

            if (Rune.IsWhiteSpace(rune))
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                builder.Append(' ');
                space = false;
            }

            builder.Append(rune.ToString());
        }

        var clean = builder.ToString();
        if (clean.Length <= max)
        {
            return clean;
        }

        var cut = clean[..(max - 1)];
        if (cut.Length > 0 && char.IsHighSurrogate(cut[^1]))
        {
            cut = cut[..^1];
        }

        return cut.TrimEnd() + "…";
    }

    /// <summary>A linha limpa e limitada que entra no snapshot e na cópia do item.</summary>
    public static SnapshotSpecLine Line(string? label, string? value, string? unit, bool estimated) =>
        new(Clean(label, LabelMax), Clean(value, ValueMax), string.IsNullOrWhiteSpace(unit) ? null : Clean(unit, UnitMax), estimated);

    public static IReadOnlyList<SnapshotSpecLine> Lines(IEnumerable<ConfigurationSpecSummary> lines) =>
        lines.Select(l => Line(l.Label, l.Value, l.Unit, l.Estimated)).Where(l => l.Label.Length > 0).ToList();

    /// <summary>A cópia que o item guarda ao aplicar o memorial (jsonb); sem linhas, nada a guardar.</summary>
    public static string? SerializeCopy(ConfigurationSpecification spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var lines = Lines(spec.Lines);
        return lines.Count == 0 ? null : JsonSerializer.Serialize(new QuoteSpecCopy(spec.ConfiguratorRevision, Clean(spec.ResponsibilityNotice, NoticeMax), lines), Json);
    }

    /// <summary>Lê a cópia; JSON inválido ou vazio vira nulo (o documento sai sem bloco, nunca com lixo).</summary>
    public static QuoteSpecCopy? ReadCopy(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var copy = JsonSerializer.Deserialize<QuoteSpecCopy>(json, Json);
            return copy is { Lines.Count: > 0 } ? copy : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A identidade e o conteúdo do memorial vendido, a partir da leitura viva (<paramref name="live"/>) ou, sem ela, da cópia do item. A cópia nunca conta como
    /// validada (falha fechada). Validado = o memorial lido é validado e é exatamente o que está aplicado no item (revisão, hash do cálculo e hash do conteúdo).
    /// </summary>
    public static SnapshotConfiguration? Of(QuoteItem item, ConfigurationSpecification? live)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.ConfigurationRootId is not { } root || item.AppliedConfigurationRevision is not { } revision)
        {
            return null;
        }

        // A leitura viva só vale quando o cálculo dela é o aplicado no item (mesmo hash, não nulo): memorial em sugestão pode ser recalculado na mesma revisão,
        // e o clone da cópia nasce sem hash aplicado. Fora disso, vale a cópia gravada na aplicação (que nunca conta como validada).
        if (live is not null && live.RootId == root && live.Revision == revision && item.AppliedResultHash is { Length: > 0 } applied && live.ResultHash == applied)
        {
            var validated = live.Status == ValidatedStatus && live.ValidatedHash is { Length: > 0 } hash && item.AppliedContentHash == hash;
            var lines = Lines(live.Lines);
            return lines.Count == 0 ? null : new SnapshotConfiguration(root, Clean(live.Number, 20), revision, live.ConfiguratorRevision, live.ResultHash, validated ? live.ValidatedHash : null, validated,
                validated ? NullIfEmpty(Clean(live.ValidatedByName, NameMax)) : null, validated ? live.ValidatedAt : null, validated ? NullIfEmpty(Clean(live.ProfessionalRegister, RegisterMax)) : null,
                NullIfEmpty(Clean(live.ResponsibilityNotice, NoticeMax)), lines);
        }

        return ReadCopy(item.ConfigurationSpec) is { } copy
            ? new SnapshotConfiguration(root, Clean(item.ConfigurationNumber, 20), revision, copy.ConfiguratorRevision, item.AppliedResultHash, null, false, null, null, null,
                NullIfEmpty(Clean(copy.ResponsibilityNotice, NoticeMax)), copy.Lines.Select(l => Line(l.Label, l.Value, l.Unit, l.Estimated)).Where(l => l.Label.Length > 0).ToList())
            : null;
    }

    /// <summary>O bloco do PDF (CA 3 a 6): "rótulo: valor unidade", "(estimado)", a nota das estimativas, a situação (validado ou sujeito à validação) e o aviso.</summary>
    public static SpecPdfBlock Build(SnapshotConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var spec = configuration.Specification.Select(l => Line(l.Label, l.Value, l.Unit, l.Estimated)).Where(l => l.Label.Length > 0).ToList();
        var lines = spec.Select(l => $"{l.Label}: {l.Value}{(l.Unit is { Length: > 0 } u ? " " + u : string.Empty)}{(l.Estimated ? " " + EstimatedMark : string.Empty)}").ToList();
        var estimated = spec.Where(l => l.Estimated).Select(l => l.Label).ToList();
        var note = estimated.Count == 0
            ? null
            : (estimated.Count == 1 ? "1 medida é estimativa e será confirmada" : $"{estimated.Count} medidas são estimativas e serão confirmadas") + " na visita técnica: " + string.Join(", ", estimated) + ".";
        string situation;
        if (configuration.Validated)
        {
            var by = Clean(configuration.ValidatedByName, NameMax);
            var register = Clean(configuration.ProfessionalRegister, RegisterMax);
            var on = configuration.ValidatedAt is { } at ? " em " + PdfTheme.Date(DateOnly.FromDateTime(BusinessTime.ToBusiness(at).DateTime)) : string.Empty;
            situation = "Validado" + (by.Length > 0 ? " por " + by : string.Empty) + on + (register.Length > 0 ? ", registro " + register : string.Empty);
        }
        else
        {
            situation = SubjectSituation;
        }

        var notice = NullIfEmpty(Clean(configuration.ResponsibilityNotice, NoticeMax));
        return new SpecPdfBlock(lines, note, situation, !configuration.Validated, notice);
    }

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;
}
