using System.Text;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Chave composta de busca: número normalizado a 12 casas e texto sem diferenciar maiúsculas (acento diferencia), CA 21.</summary>
internal static class TableKeys
{
    private const char Separator = '\u001F';

    /// <summary>Comparador de conjunto e dicionário pela mesma regra de <see cref="TextEquals"/>.</summary>
    public static readonly IEqualityComparer<string> TextComparer = new FoldComparer();

    /// <summary>Igualdade de texto da linguagem: sem diferenciar maiúsculas, com acento (CA 21); a mesma regra do índice.</summary>
    public static bool TextEquals(string a, string b) => string.Equals(Fold(a), Fold(b), StringComparison.Ordinal);

    /// <summary>
    /// Forma de comparação do texto (B9 da CFG-01a): normalização Unicode NFC e depois maiúsculas invariantes. "é" digitado como letra única e como
    /// "e" mais acento combinante são o mesmo texto; a opção da pergunta, a resposta, a célula da tabela e o índice usam esta única regra.
    /// </summary>
    public static string Fold(string text) => text.Normalize(NormalizationForm.FormC).ToUpperInvariant();

    public static void AppendNumber(StringBuilder builder, decimal number) =>
        builder.Append('n').Append(Numbers.Format(Numbers.Normalize12(number))).Append(Separator);

    public static void AppendText(StringBuilder builder, string text) =>
        builder.Append('t').Append(Fold(text)).Append(Separator);

    private sealed class FoldComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => x is null || y is null ? x is null && y is null : TextEquals(x, y);

        public int GetHashCode(string obj) => Fold(obj).GetHashCode(StringComparison.Ordinal);
    }
}
