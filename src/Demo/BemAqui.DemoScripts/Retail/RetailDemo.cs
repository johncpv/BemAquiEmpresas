using System.Globalization;

namespace BemAqui.DemoScripts.Retail;

/// <summary>
/// Base comum do varejo das demonstrações (DEMO-07): usuários padrão, documentos fictícios e códigos de barras de uso interno. A lanchonete (DEMO-05) e a loja
/// (DEMO-09) reaproveitam estas peças; nada aqui é de um ramo só.
/// </summary>
internal static class RetailDemo
{
    public const string Domain = "@" + BemAqui.SharedKernel.DemoTenants.UserDomain;

    /// <summary>Usuários padrão (decisão do PO de 15/12/2026): os mesmos e-mails em todos os ramos; o caixa é do varejo.</summary>
    public const string Owner = BemAqui.SharedKernel.DemoTenants.OwnerEmail;

    public const string Finance = "financeiro" + Domain;
    public const string Manager = "vendas" + Domain;
    public const string Buyer = "compras" + Domain;
    public const string Stock = "estoque" + Domain;
    public const string Cashier = "caixa" + Domain;

    /// <summary>PIN de caixa das demonstrações: o PIN inicial do usuário de operação e o do usuário com login. Não dá acesso a nada fora do caixa da demonstração.</summary>
    public const string InitialPin = "482915";

    public const string OperatorPin = "739204";

    /// <summary>
    /// CPF sintético e válido no dígito, na faixa 000.000.0NN (reservada à demonstração): nunca de pessoa real. Marcado como fictício pela própria faixa.
    /// </summary>
    internal static string TestCpf(int seed)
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
    internal static string TestCnpj(int seed)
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

    /// <summary>
    /// GTIN-13 de uso interno da loja (prefixo 2, faixa 20 a 29 que a GS1 reserva à numeração própria): válido no dígito, nunca de produto de marca. A sequência
    /// vem do cadastro do roteiro.
    /// </summary>
    internal static string InternalGtin13(int sequence)
    {
        var body = "2" + sequence.ToString("00000000000", CultureInfo.InvariantCulture);
        var sum = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var digit = body[body.Length - 1 - i] - '0';
            sum += i % 2 == 0 ? digit * 3 : digit;
        }

        return body + ((10 - (sum % 10)) % 10).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Fator de sazonalidade do varejo (docs/demo/02): dia da semana, pagamento (dias 5 a 10) e a semana de campanha.</summary>
    internal static double Seasonality(DateOnly date, bool campaignWeek)
    {
        var week = date.DayOfWeek switch
        {
            DayOfWeek.Monday => 0.80,
            DayOfWeek.Tuesday => 0.85,
            DayOfWeek.Wednesday => 0.90,
            DayOfWeek.Thursday => 1.00,
            DayOfWeek.Friday => 1.25,
            DayOfWeek.Saturday => 1.45,
            _ => 0.75,
        };
        return week * (date.Day is >= 5 and <= 10 ? 1.15 : 1.0) * (campaignWeek ? 1.30 : 1.0);
    }
}
