using System.Text;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Chave composta de busca: número normalizado a 12 casas e texto sem diferenciar maiúsculas (acento diferencia), CA 21.</summary>
internal static class TableKeys
{
    private const char Separator = '\u001F';

    /// <summary>Igualdade de texto da linguagem: sem diferenciar maiúsculas, com acento (CA 21); a mesma regra do índice.</summary>
    public static bool TextEquals(string a, string b) => string.Equals(a.ToUpperInvariant(), b.ToUpperInvariant(), StringComparison.Ordinal);

    public static void AppendNumber(StringBuilder builder, decimal number) =>
        builder.Append('n').Append(Numbers.Format(Numbers.Normalize12(number))).Append(Separator);

    public static void AppendText(StringBuilder builder, string text) =>
        builder.Append('t').Append(text.ToUpperInvariant()).Append(Separator);
}
