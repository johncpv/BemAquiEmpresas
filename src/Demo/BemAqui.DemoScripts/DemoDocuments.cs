using System.Globalization;

namespace BemAqui.DemoScripts;

/// <summary>Documentos sintéticos e válidos no dígito para os roteiros de todos os ramos (nunca de pessoa ou empresa real; unificado na DEMO-07 a partir da cópia da indústria).</summary>
internal static class DemoDocuments
{
    /// <summary>
    /// CPF sintético e válido no dígito, na faixa 000.000.0NN (reservada à demonstração): nunca de pessoa real. Marcado como fictício pela própria faixa.
    /// </summary>
    internal static string Cpf(int seed)
    {
        var digits = seed.ToString("000000000", CultureInfo.InvariantCulture).Select(c => c - '0').ToList();
        for (var round = 0; round < 2; round++)
        {
            var sum = 0;
            for (var i = 0; i < digits.Count; i++)
            {
                sum += digits[i] * (digits.Count + 1 - i);
            }

            var rest = sum % 11;
            digits.Add(rest < 2 ? 0 : 11 - rest);
        }

        return string.Concat(digits);
    }

    /// <summary>
    /// CNPJ sintético e válido no dígito, na faixa 90.000.NNN/0001-DD (base inventada para a demonstração): nunca de empresa real. O cadastro leva a observação
    /// "fictício" e o nome da empresa também.
    /// </summary>
    internal static string Cnpj(int seed)
    {
        var digits = ("90000" + seed.ToString("000", CultureInfo.InvariantCulture) + "0001").Select(c => c - '0').ToList();
        int[][] weights = [[5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2], [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]];
        foreach (var w in weights)
        {
            var sum = 0;
            for (var i = 0; i < w.Length; i++)
            {
                sum += digits[i] * w[i];
            }

            var rest = sum % 11;
            digits.Add(rest < 2 ? 0 : 11 - rest);
        }

        return string.Concat(digits);
    }
}
