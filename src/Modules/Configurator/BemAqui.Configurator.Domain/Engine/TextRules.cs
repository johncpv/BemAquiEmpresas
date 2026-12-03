using System.Globalization;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>
/// Texto aceito dentro de uma fórmula (aspas duplas, 03 §2): sem aspas, sem quebra de linha e sem caractere de controle ou de formatação
/// (bidirecional, separador de linha). Vale para o texto digitado, para o analisador e para o impressor (revisão M-1).
/// </summary>
public static class TextRules
{
    /// <summary>Devolve <c>null</c> se o texto é aceito; senão o motivo, em português.</summary>
    public static string? Problem(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                return "O texto não pode conter aspas.";
            }

            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c))
            {
                return "O texto tem um caractere inválido.";
            }

            if (char.IsControl(c))
            {
                return "O texto não pode conter quebra de linha nem caractere de controle.";
            }

            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse)
            {
                return "O texto não pode conter quebra de linha nem caractere de controle.";
            }
        }

        return null;
    }
}
