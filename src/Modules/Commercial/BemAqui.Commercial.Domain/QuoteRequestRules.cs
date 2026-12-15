using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BemAqui.Commercial.Domain;

/// <summary>
/// Regras do pedido de orçamento aberto por aplicativo (ATD-03b): texto puro, limites e o texto das observações. Funções puras, testadas por unidade.
/// </summary>
public static partial class QuoteRequestRules
{
    /// <summary>Observações do orçamento: 2.000 do texto do cliente + o prefixo, com folga.</summary>
    public const int NotesMaxLength = 2200;

    /// <summary>Texto do pedido, depois de limpo.</summary>
    public const int RequestMaxLength = 2000;

    /// <summary>Teto do texto recebido antes da limpeza (evita trabalho com corpo enorme).</summary>
    public const int RawMaxLength = 8000;

    public const int ExternalIdMaxLength = 80;

    /// <summary>Pedidos de orçamento por cliente em 24 h, somando os aplicativos (CA 2).</summary>
    public const int PerCustomerPer24h = 3;

    /// <summary>Padrão de <c>Integrations:QuoteRequestDailyCapPerApp</c>: pedidos de orçamento por aplicativo no dia (horário de Brasília), primeira barreira.</summary>
    public const int DefaultDailyCapPerApp = 50;

    /// <summary>Padrão de <c>Integrations:QuoteRequestDailyCap</c>: pedidos de orçamento da empresa no dia, somando os aplicativos (segunda barreira).</summary>
    public const int DefaultDailyCap = 150;

    public const string ExternalIndex = "ux_quotes_origin_app_external";

    public const string NotesPrefix = "Pedido de orçamento pelo Conecta:";

    public const string ApiNotesPrefix = "Pedido de orçamento pelo aplicativo:";

    /// <summary>Observações do orçamento: o prefixo da origem e, na linha de baixo, o texto do cliente.</summary>
    public static string Notes(QuoteOrigin origin, string request) => (origin == QuoteOrigin.Conecta ? NotesPrefix : ApiNotesPrefix) + "\n" + request;

    /// <summary>
    /// Texto puro (CA 1): tira tags HTML e os sinais &lt; e &gt; que sobrarem, caracteres de controle (menos a quebra de linha e a tabulação), os
    /// invisíveis de formatação (direção de texto, largura zero), os preenchimentos que parecem espaço (U+3164, U+115F, U+1160, U+FFA0, U+2800) e os
    /// substitutos soltos (o par válido, como o emoji, fica); normaliza em NFC e as quebras de linha, junta mais de uma linha em branco e apara.
    /// Tempo esgotado de uma expressão sai como <see cref="RegexMatchTimeoutException"/>: quem chama responde 422.
    /// </summary>
    public static string Sanitize(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var text = Tags().Replace(raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), " ");
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                var low = text[++i];
                if (Keep(Rune.GetUnicodeCategory(new Rune(c, low))))
                {
                    builder.Append(c).Append(low);
                }

                continue;
            }

            if (c is '<' or '>' || char.IsSurrogate(c) || IsFiller(c))
            {
                continue;
            }

            if (c is '\n' or '\t')
            {
                builder.Append(c == '\t' ? ' ' : c);
                continue;
            }

            if (Keep(char.GetUnicodeCategory(c)))
            {
                builder.Append(c);
            }
        }

        var normalized = builder.ToString().Normalize(NormalizationForm.FormC);
        var lines = normalized.Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    /// <summary>Id externo do aplicativo (B2): só letras e números ASCII, ponto, sublinhado, dois-pontos e hífen, até 80.</summary>
    public static bool IsValidExternalId(string? externalId) =>
        !string.IsNullOrEmpty(externalId) && externalId.Length <= ExternalIdMaxLength && ExternalIdPattern().IsMatch(externalId);

    /// <summary>As observações começam com o prefixo de um pedido de orçamento de aplicativo (o original, a revisão ou a cópia).</summary>
    public static bool HasRequestText(string? notes) => PrefixOf(notes) is not null;

    /// <summary>
    /// Anonimização do titular (LGPD): o prefixo fica e tudo o que vem depois dele (o texto do cliente e o que foi escrito junto) vira o marcador.
    /// Sem o prefixo, as observações não mudam.
    /// </summary>
    public static string? RedactRequest(string? notes, string marker) => PrefixOf(notes) is { } prefix ? prefix + "\n" + marker : notes;

    /// <summary>Snapshot do contrato (LGPD): o texto do aplicativo não é copiado; com o prefixo, as observações ficam fora do contrato.</summary>
    public static string? WithoutRequestText(string? notes) => HasRequestText(notes) ? null : notes;

    /// <summary>O texto do cliente nas observações (o que vem depois do prefixo), para a exportação do titular; null sem o prefixo.</summary>
    public static string? RequestTextOf(string? notes) => PrefixOf(notes) is { } prefix ? notes![prefix.Length..].TrimStart('\n') : null;

    private static string? PrefixOf(string? notes)
    {
        if (string.IsNullOrEmpty(notes))
        {
            return null;
        }

        foreach (var prefix in new[] { NotesPrefix, ApiNotesPrefix })
        {
            if (notes.StartsWith(prefix, StringComparison.Ordinal) && (notes.Length == prefix.Length || notes[prefix.Length] == '\n'))
            {
                return prefix;
            }
        }

        return null;
    }

    private static bool Keep(UnicodeCategory category) =>
        category is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    /// <summary>Preenchimentos Hangul e o braille vazio: parecem espaço e escondem texto (B1).</summary>
    private static bool IsFiller(char c) => c is 'ㅤ' or 'ᅟ' or 'ᅠ' or 'ﾠ' or '⠀';

    /// <summary>Espera até sair do limite de 24 h por cliente: o mais antigo da janela + 24 h.</summary>
    public static TimeSpan CustomerRetryAfter(DateTimeOffset oldestInWindow, DateTimeOffset now)
    {
        var wait = oldestInWindow.AddHours(24) - now;
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
    }

    [GeneratedRegex("<[/!?]?[A-Za-z][^<>]*>", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Tags();

    [GeneratedRegex("^[A-Za-z0-9._:-]+$", RegexOptions.CultureInvariant, 200)]
    private static partial Regex ExternalIdPattern();

    [GeneratedRegex("[ ]{2,}", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Spaces();

    [GeneratedRegex("\n{3,}", RegexOptions.CultureInvariant, 200)]
    private static partial Regex BlankLines();
}
