using System.Globalization;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Regras puras do vínculo (MKT-00e2): a quantidade por unidade vendida (S-4), a normalização do SKU para o "Quase igual", o código de barras, a regra "só confirmado
/// vale" que as próximas histórias usam (estoque, preço e pedido) e a célula de planilha perigosa.
/// </summary>
public static class ListingLinkRules
{
    public const string UnitsCode = "invalid_units_per_sale";
    public const string UnitsMessage = "Informe um número inteiro a partir de 1";

    /// <summary>Teto padrão da quantidade por unidade vendida (configurável).</summary>
    public const int DefaultUnitsMax = 1000;

    public static bool IsSuggestionSource(ListingLinkSource source) => source is ListingLinkSource.SkuMatch or ListingLinkSource.BarcodeMatch or ListingLinkSource.SkuNormalized;

    /// <summary>Sugestão exata (SKU igual ou código de barras igual): vem marcada no lote. "Quase igual" nunca vem.</summary>
    public static bool IsExactSuggestion(ListingLinkSource source) => source is ListingLinkSource.SkuMatch or ListingLinkSource.BarcodeMatch;

    public static bool IsValidUnits(int units, int max) => units >= 1 && units <= max;

    /// <summary>
    /// Lê a quantidade por unidade vendida digitada (na tela, no lote ou na planilha): só dígitos, inteiro, de 1 até <paramref name="max"/>. Zero, negativa, fração
    /// (0,5; 1,5; também "6,0"), texto, notação científica ou acima do teto: 422 "Informe um número inteiro a partir de 1".
    /// </summary>
    public static Result<int> ParseUnits(string? text, int max)
    {
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 9 || !value.All(char.IsAsciiDigit)
            || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var units) || !IsValidUnits(units, max))
        {
            return Error.Validation(UnitsCode, UnitsMessage, new Dictionary<string, string[]> { ["unitsPerSale"] = [UnitsMessage] });
        }

        return units;
    }

    /// <summary>SKU para o "Quase igual": sem espaço algum (inclusive no meio) e em maiúsculas. Vazio = nulo (SKU vazio nunca sugere).</summary>
    public static string? NormalizeSku(string? sku)
    {
        if (string.IsNullOrWhiteSpace(sku))
        {
            return null;
        }

        var text = new StringBuilder(sku.Length);
        foreach (var ch in sku.Where(ch => !char.IsWhiteSpace(ch)))
        {
            text.Append(char.ToUpperInvariant(ch));
        }

        return text.Length == 0 ? null : text.ToString();
    }

    /// <summary>SKU para a comparação exata: só sem os espaços das pontas (o canal pode mandar com espaço no fim). Vazio = nulo.</summary>
    public static string? ExactSku(string? sku) => string.IsNullOrWhiteSpace(sku) ? null : sku.Trim();

    /// <summary>Código de barras válido para sugerir: 8, 12, 13 ou 14 dígitos com o dígito verificador certo. Qualquer outra coisa não sugere.</summary>
    public static string? ValidBarcode(string? barcode)
    {
        var code = barcode?.Trim();
        if (code is null || code.Length is not (8 or 12 or 13 or 14) || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        var sum = 0;
        for (var i = code.Length - 2; i >= 0; i--)
        {
            var digit = code[i] - '0';
            sum += (code.Length - 2 - i) % 2 == 0 ? digit * 3 : digit;
        }

        return (10 - (sum % 10)) % 10 == code[^1] - '0' ? code : null;
    }

    /// <summary>
    /// "Só confirmado vale" (CA 6): estoque, preço e linha de pedido só usam o vínculo confirmado e sem pendência aberta. Sugestão nunca vale, nem com o produto certo.
    /// </summary>
    public static bool IsEffective(ListingLinkStatus status, bool hasOpenIssue, bool deleted = false) => status == ListingLinkStatus.Confirmed && !hasOpenIssue && !deleted;

    /// <summary>Texto que uma planilha leria como fórmula ou comando (DDE): começa com <c>= + - @</c>, tabulação ou retorno de carro.</summary>
    public static bool IsDangerousCell(string? text) => !string.IsNullOrEmpty(text) && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r';

    /// <summary>Neutraliza a célula de texto da exportação: o que começa com caractere perigoso ganha um apóstrofo na frente (nunca vira fórmula, nem em CSV).</summary>
    public static string? NeutralizeCell(string? text) => IsDangerousCell(text) ? "'" + text : text;
}
