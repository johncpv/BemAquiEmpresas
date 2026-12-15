using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>Tipo do bloco do texto de termos (COM-10a CA 6).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TermsBlockKind>))]
public enum TermsBlockKind
{
    /// <summary><c># texto</c></summary>
    Title,

    /// <summary><c>## texto</c>: cláusula numerada sozinha (1., 2., 3.).</summary>
    Clause,

    Paragraph,

    /// <summary><c>- texto</c></summary>
    Bullet,

    /// <summary><c>1. texto</c>: o número é recalculado na sequência.</summary>
    Numbered,
}

/// <summary>Trecho de texto; <see cref="Field"/> só existe no texto ainda não montado (o congelado não tem campo).</summary>
public sealed record TermsSpan(string Text, bool Bold = false, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Field = null);

public sealed record TermsBlock(TermsBlockKind Kind, IReadOnlyList<TermsSpan> Spans, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Number = null);

/// <summary>Problema do texto, com a linha (1 em diante; 0 = o texto todo).</summary>
public sealed record TermsIssue(int Line, string Message);

/// <summary>Texto montado: blocos com os campos trocados pelos valores e a lista dos campos sem valor (aparecem como "—").</summary>
/// <remarks><see cref="TooLong"/>: o texto montado passou de <see cref="TermsMarkup.MaxRenderedLength"/> caracteres (revisão de segurança B4); vem sem blocos.</remarks>
public sealed record TermsRendered(IReadOnlyList<TermsBlock> Blocks, IReadOnlyList<string> MissingFields, bool TooLong = false);

/// <summary>
/// Marcação mínima dos termos e condições (COM-10a, revisão de segurança): o analisador só reconhece título (<c>#</c>), cláusula (<c>##</c>), lista
/// (<c>-</c>), lista numerada (<c>1.</c>), negrito (<c>**</c>) e campo (<c>{campo}</c>) de uma lista fechada; o resto é texto. Não existe HTML em
/// nenhum ponto: a tela e o PDF desenham os blocos como texto. Mesmo assim, tag HTML, caractere de controle e texto grande demais são recusados
/// (defesa em profundidade e mensagem clara). Os campos são trocados <b>depois</b> da leitura, trecho a trecho: o valor nunca é relido como marcação.
/// </summary>
public static partial class TermsMarkup
{
    public const int MaxLength = 20_000;
    public const int MaxLines = 600;
    public const string MissingValue = "—";

    /// <summary>
    /// Teto do texto montado (COM-10b, revisão de segurança B4): os campos trocados pelos valores multiplicam o texto (milhares de <c>{campo}</c> com
    /// valores longos); acima disso, o texto montado vem vazio com <see cref="TermsRendered.TooLong"/>.
    /// </summary>
    public const int MaxRenderedLength = 100_000;

    public static string RenderedTooLongMessage =>
        $"O texto montado com os dados do documento passa de {MaxRenderedLength.ToString("N0", Pt)} caracteres. Encurte o texto ou use menos campos.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Confere o texto com os campos permitidos; lista vazia = válido.</summary>
    public static IReadOnlyList<TermsIssue> Validate(string? text, IReadOnlyCollection<string> allowedFields)
    {
        var issues = new List<TermsIssue>();
        Parse(text, allowedFields, issues);
        return issues;
    }

    /// <summary>Texto normalizado para gravar: quebras de linha <c>\n</c>, sem espaço no fim das linhas e sem linhas vazias no começo e no fim.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd());
        return string.Join('\n', lines).Trim('\n');
    }

    /// <summary>Lê o texto em blocos, sem trocar os campos (trechos com <see cref="TermsSpan.Field"/>). Texto inválido: lista vazia.</summary>
    public static IReadOnlyList<TermsBlock> Parse(string? text, IReadOnlyCollection<string> allowedFields)
    {
        var issues = new List<TermsIssue>();
        var blocks = Parse(text, allowedFields, issues);
        return issues.Count == 0 ? blocks : [];
    }

    /// <summary>
    /// Monta o texto com os valores: cada campo vira um trecho de texto literal (com o negrito de onde estava); sem valor, "—" e o campo entra em
    /// <see cref="TermsRendered.MissingFields"/>. Texto vazio ou inválido: nenhum bloco. Montado acima de <see cref="MaxRenderedLength"/>: nenhum bloco
    /// e <see cref="TermsRendered.TooLong"/>.
    /// </summary>
    public static TermsRendered Render(string? text, IReadOnlyCollection<string> allowedFields, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var missing = new List<string>();
        var blocks = Parse(text, allowedFields).Select(b => b with { Spans = Merge(b.Spans.Select(s => Resolve(s, values, missing))) }).ToList();
        var fields = missing.Distinct(StringComparer.Ordinal).ToList();
        return blocks.Sum(b => b.Spans.Sum(s => (long)s.Text.Length)) > MaxRenderedLength ? new TermsRendered([], fields, true) : new TermsRendered(blocks, fields);
    }

    public static string Serialize(IReadOnlyList<TermsBlock> blocks) => JsonSerializer.Serialize(blocks, Json);

    /// <summary>Blocos congelados (JSON gravado pelo <see cref="Serialize"/>); nulo ou vazio = nenhum.</summary>
    public static IReadOnlyList<TermsBlock> Deserialize(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<TermsBlock>>(json, Json) ?? [];

    private static TermsSpan Resolve(TermsSpan span, IReadOnlyDictionary<string, string?> values, List<string> missing)
    {
        if (span.Field is not { } field)
        {
            return span;
        }

        var value = values.GetValueOrDefault(field);
        if (string.IsNullOrWhiteSpace(value))
        {
            missing.Add(field);
            return new TermsSpan(MissingValue, span.Bold);
        }

        // Valor do cadastro: só texto de uma linha, sem caractere de controle (o valor nunca é lido como marcação).
        return new TermsSpan(Clean(value), span.Bold);
    }

    private static string Clean(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            builder.Append(char.IsControl(c) || IsBidiControl(c) ? ' ' : c);
        }

        return builder.ToString().Trim();
    }

    /// <summary>Junta trechos vizinhos com o mesmo negrito (o texto congelado fica menor).</summary>
    private static List<TermsSpan> Merge(IEnumerable<TermsSpan> spans)
    {
        var merged = new List<TermsSpan>();
        foreach (var span in spans.Where(s => s.Text.Length > 0 || s.Field is not null))
        {
            if (merged.Count > 0 && merged[^1] is { Field: null } last && span.Field is null && last.Bold == span.Bold)
            {
                merged[^1] = last with { Text = last.Text + span.Text };
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }

    private static List<TermsBlock> Parse(string? text, IReadOnlyCollection<string> allowedFields, List<TermsIssue> issues)
    {
        var blocks = new List<TermsBlock>();
        var normalized = Normalize(text);
        if (normalized is null)
        {
            return blocks;
        }

        if (normalized.Length > MaxLength)
        {
            issues.Add(new TermsIssue(0, $"O texto tem {normalized.Length.ToString("N0", Pt)} caracteres. O limite é {MaxLength.ToString("N0", Pt)}."));
            return blocks;
        }

        var lines = normalized.Split('\n');
        if (lines.Length > MaxLines)
        {
            issues.Add(new TermsIssue(0, $"O texto tem {lines.Length} linhas. O limite é {MaxLines}."));
            return blocks;
        }

        var clause = 0;
        var numbered = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var line = lines[i];
            if (!LineIsSafe(line, lineNumber, issues))
            {
                continue;
            }

            if (line.Trim().Length == 0)
            {
                numbered = 0;
                continue;
            }

            var (kind, content) = Classify(line);
            numbered = kind == TermsBlockKind.Numbered ? numbered + 1 : 0;
            int? number = kind switch
            {
                TermsBlockKind.Clause => ++clause,
                TermsBlockKind.Numbered => numbered,
                _ => null,
            };
            if (content.Length == 0)
            {
                issues.Add(new TermsIssue(lineNumber, $"Linha {lineNumber}: escreva o texto depois da marcação."));
                continue;
            }

            var spans = Inline(content, lineNumber, allowedFields, issues);
            if (spans is not null)
            {
                blocks.Add(new TermsBlock(kind, spans, number));
            }
        }

        return blocks;
    }

    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    private static (TermsBlockKind Kind, string Content) Classify(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("## ", StringComparison.Ordinal))
        {
            return (TermsBlockKind.Clause, trimmed[3..].Trim());
        }

        if (trimmed.StartsWith("# ", StringComparison.Ordinal))
        {
            return (TermsBlockKind.Title, trimmed[2..].Trim());
        }

        if (trimmed.StartsWith("- ", StringComparison.Ordinal))
        {
            return (TermsBlockKind.Bullet, trimmed[2..].Trim());
        }

        var match = NumberedPrefix().Match(trimmed);
        return match.Success ? (TermsBlockKind.Numbered, trimmed[match.Length..].Trim()) : (TermsBlockKind.Paragraph, trimmed.Trim());
    }

    private static bool LineIsSafe(string line, int lineNumber, List<TermsIssue> issues)
    {
        if (line.Any(c => (char.IsControl(c) && c != '\t') || IsBidiControl(c)))
        {
            issues.Add(new TermsIssue(lineNumber, $"Linha {lineNumber}: há um caractere invisível ou de controle. Apague e digite de novo."));
            return false;
        }

        if (HtmlTag().IsMatch(line))
        {
            issues.Add(new TermsIssue(lineNumber, $"Linha {lineNumber}: o texto não aceita HTML. Use os botões de formatação."));
            return false;
        }

        return true;
    }

    /// <summary>Negrito e campos de uma linha; nulo quando há problema (já registrado).</summary>
    private static List<TermsSpan>? Inline(string content, int lineNumber, IReadOnlyCollection<string> allowedFields, List<TermsIssue> issues)
    {
        var parts = content.Split("**");
        if (parts.Length % 2 == 0)
        {
            issues.Add(new TermsIssue(lineNumber, $"Linha {lineNumber}: o negrito (**) abriu e não fechou."));
            return null;
        }

        var spans = new List<TermsSpan>();
        var ok = true;
        for (var p = 0; p < parts.Length; p++)
        {
            var bold = p % 2 == 1;
            var part = parts[p];
            var position = 0;
            foreach (Match field in FieldToken().Matches(part))
            {
                ok &= Literal(part[position..field.Index], lineNumber, issues, spans, bold);
                var code = field.Groups[1].Value;
                if (!FieldCode().IsMatch(code) || !allowedFields.Contains(code))
                {
                    issues.Add(new TermsIssue(lineNumber, $"Linha {lineNumber}: o campo {{{code}}} não existe neste documento. Use um dos campos da lista."));
                    ok = false;
                }
                else
                {
                    spans.Add(new TermsSpan(string.Empty, bold, code));
                }

                position = field.Index + field.Length;
            }

            ok &= Literal(part[position..], lineNumber, issues, spans, bold);
        }

        return ok ? Merge(spans) : null;
    }

    private static bool Literal(string text, int lineNumber, List<TermsIssue> issues, List<TermsSpan> spans, bool bold)
    {
        if (text.Contains('{', StringComparison.Ordinal) || text.Contains('}', StringComparison.Ordinal))
        {
            issues.Add(new TermsIssue(lineNumber, $"Linha {lineNumber}: chave solta. Use {{ }} só nos campos automáticos."));
            return false;
        }

        if (text.Length > 0)
        {
            spans.Add(new TermsSpan(text, bold));
        }

        return true;
    }

    /// <summary>Controles de direção do Unicode (texto que se mostra diferente do que é, "Trojan Source").</summary>
    private static bool IsBidiControl(char c) => c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or '‎' or '‏';

    [GeneratedRegex(@"^\d{1,3}[.)] ")]
    private static partial Regex NumberedPrefix();

    [GeneratedRegex(@"<\s*/?\s*[A-Za-z!?]")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\{([^{}]{0,60})\}")]
    private static partial Regex FieldToken();

    [GeneratedRegex(@"^[a-z][a-z_]{0,39}$")]
    private static partial Regex FieldCode();
}
