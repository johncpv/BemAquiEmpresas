using System.Buffers;
using System.Globalization;
using System.Text;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>
/// Texto aceito dentro de uma fórmula (aspas duplas, 03 §2): sem aspas, sem quebra de linha e sem caractere de controle ou de formatação
/// (bidirecional, etiquetas, separador de linha). Vale para o texto digitado, para o analisador e para o impressor (revisão M-1).
/// </summary>
public static class TextRules
{
    /// <summary>Devolve <c>null</c> se o texto é aceito; senão o motivo, em português.</summary>
    public static string? Problem(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // Percorre por ponto de código (Rune): o par substituto também passa pela checagem de categoria (etiquetas U+E00xx, uso privado
        // dos planos 15 e 16, pontos não atribuídos); substituto solto é recusado.
        var span = text.AsSpan();
        while (!span.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(span, out var rune, out var consumed) != OperationStatus.Done)
            {
                return "O texto tem um caractere inválido.";
            }

            span = span[consumed..];
            if (rune.Value == '"')
            {
                return "O texto não pode conter aspas.";
            }

            if (Rune.IsControl(rune))
            {
                return "O texto não pode conter quebra de linha nem caractere de controle.";
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse)
            {
                return "O texto não pode conter quebra de linha nem caractere de controle.";
            }
        }

        return null;
    }
}
