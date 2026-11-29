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

    /// <summary>Padrão de <c>Integrations:QuoteRequestDailyCap</c>: pedidos de orçamento por empresa no dia (horário de Brasília).</summary>
    public const int DefaultDailyCap = 50;

    public const string ExternalIndex = "ux_quotes_origin_app_external";

    public const string NotesPrefix = "Pedido de orçamento pelo Conecta:";

    public const string ApiNotesPrefix = "Pedido de orçamento pelo aplicativo:";

    /// <summary>Observações do orçamento: o prefixo da origem e, na linha de baixo, o texto do cliente.</summary>
    public static string Notes(QuoteOrigin origin, string request) => (origin == QuoteOrigin.Conecta ? NotesPrefix : ApiNotesPrefix) + "\n" + request;

    /// <summary>
    /// Texto puro (CA 1): tira tags HTML e os sinais &lt; e &gt; que sobrarem, caracteres de controle (menos a quebra de linha e a tabulação) e os
    /// invisíveis de formatação (direção de texto, largura zero); normaliza as quebras de linha, junta mais de uma linha em branco e apara.
    /// </summary>
    public static string Sanitize(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var text = Tags().Replace(raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), " ");
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '<' or '>')
            {
                continue;
            }

            if (c is '\n' or '\t')
            {
                builder.Append(c == '\t' ? ' ' : c);
                continue;
            }

            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            builder.Append(c);
        }

        var lines = builder.ToString().Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return BlankLines().Replace(string.Join('\n', lines), "\n\n").Trim();
    }

    /// <summary>Espera até sair do limite de 24 h por cliente: o mais antigo da janela + 24 h.</summary>
    public static TimeSpan CustomerRetryAfter(DateTimeOffset oldestInWindow, DateTimeOffset now)
    {
        var wait = oldestInWindow.AddHours(24) - now;
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
    }

    [GeneratedRegex("<[/!?]?[A-Za-z][^<>]*>", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Tags();

    [GeneratedRegex("[ ]{2,}", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Spaces();

    [GeneratedRegex("\n{3,}", RegexOptions.CultureInvariant, 200)]
    private static partial Regex BlankLines();
}
