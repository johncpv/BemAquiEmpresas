namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Documentos de teste com dígito válido, gerados a cada chamada (nenhum dado real).</summary>
internal static class BuyerDocs
{
    public static string Cpf()
    {
        var digits = Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(0, 10)).ToList();
        if (digits.Distinct().Count() == 1)
        {
            digits[0] = (digits[0] + 1) % 10;
        }

        digits.Add(Check(digits, 10));
        digits.Add(Check(digits, 11));
        return string.Concat(digits);
    }

    public static string Cnpj()
    {
        var digits = Enumerable.Range(0, 8).Select(_ => Random.Shared.Next(0, 10)).Concat([0, 0, 0, 1]).ToList();
        int[] first = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        int[] second = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        digits.Add(Mod(digits.Select((d, i) => d * first[i]).Sum()));
        digits.Add(Mod(digits.Select((d, i) => d * second[i]).Sum()));
        return string.Concat(digits);
    }

    private static int Check(List<int> digits, int weight)
    {
        var sum = digits.Select((d, i) => d * (weight - i)).Sum();
        var rest = sum * 10 % 11;
        return rest == 10 ? 0 : rest;
    }

    private static int Mod(int sum)
    {
        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }
}
