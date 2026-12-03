using System.Globalization;
using System.Text;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>
/// Leitura de texto e número digitados. Todo texto que entra no documento é normalizado (NFC, sem espaço nas pontas) e passa pelo
/// <see cref="TextRules"/> (revisão S-9: o rótulo pode virar frase de regra pronta e ir à tela e ao PDF); número aceita vírgula ou ponto.
/// </summary>
public static class TextInput
{
    /// <summary>Texto limpo ou <c>null</c> (vazio). Registra o erro no <paramref name="bag"/> e devolve <c>null</c> quando recusa.</summary>
    public static string? Read(ValidationBag bag, string path, string? raw, int max, bool required, string what)
    {
        ArgumentNullException.ThrowIfNull(bag);
        if (raw is null)
        {
            if (required)
            {
                bag.Add(path, $"Informe {what}.");
            }

            return null;
        }

        if (!TryClean(raw, out var text))
        {
            bag.Add(path, "O texto tem um caractere inválido.");
            return null;
        }

        if (text.Length == 0)
        {
            if (required)
            {
                bag.Add(path, $"Informe {what}.");
            }

            return null;
        }

        if (text.Length > max)
        {
            bag.Add(path, $"{Capital(what)} tem no máximo {max} caracteres.");
            return null;
        }

        if (TextRules.Problem(text) is { } problem)
        {
            bag.Add(path, problem);
            return null;
        }

        return text;
    }

    /// <summary>NFC e sem espaço nas pontas; falso se o texto tem caractere Unicode inválido (par substituto solto).</summary>
    public static bool TryClean(string raw, out string text)
    {
        ArgumentNullException.ThrowIfNull(raw);
        try
        {
            text = raw.Normalize(NormalizationForm.FormC).Trim();
            return true;
        }
        catch (ArgumentException)
        {
            text = string.Empty;
            return false;
        }
    }

    /// <summary>Número com vírgula ou ponto decimal, sem milhar, sem expoente; até <paramref name="maxDecimals"/> casas e 12 dígitos inteiros.</summary>
    public static bool TryNumber(string? raw, int maxDecimals, out decimal value)
    {
        value = 0m;
        if (raw is null)
        {
            return false;
        }

        var text = raw.Trim().Replace(',', '.');
        if (text.Length is 0 or > 40 || text.Count(c => c == '.') > 1)
        {
            return false;
        }

        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        return Math.Abs(value) <= RegistryLimits.NumberCeiling && Math.Round(value, maxDecimals) == value;
    }

    /// <summary>Número digitado já no formato invariável do documento (1,50 e 1.5 viram <c>1.5</c>).</summary>
    public static string Canonical(decimal value) => Numbers.Format(value);

    private static string Capital(string what) => what.Length == 0 ? what : char.ToUpperInvariant(what[0]) + what[1..];
}
