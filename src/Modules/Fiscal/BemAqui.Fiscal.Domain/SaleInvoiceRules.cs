using System.Globalization;

namespace BemAqui.Fiscal.Domain;

/// <summary>Linha da venda vista pela nota (M1): a linha, a quantidade, o preço, o desconto e o total gravados na venda.</summary>
public sealed record SaleLineAmounts(Guid LineId, int LineNumber, decimal Quantity, decimal UnitPrice, decimal Discount, decimal Total);

/// <summary>
/// Regras puras da nota da venda (VND-02b-2): a modalidade do frete pela forma de envio do pedido (CA 28), a trava de quantidade, preço e desconto nos da
/// venda e a soma da nota igual ao total da venda (M1, CA 5 e 27) e a chave de acesso informada por fora (CA 17).
/// </summary>
public static class SaleInvoiceRules
{
    public const int FreightIssuer = 0;
    public const int FreightOwnByIssuer = 3;
    public const int FreightNoTransport = 9;

    public const string NotPickedMessage = "Separe o pedido antes de emitir a nota.";
    public const string OrderCancelledMessage = "O pedido foi cancelado: a nota não é emitida.";

    /// <summary>
    /// B5 e MKT-00p: a NF-e de venda em marketplace leva o intermediador (NT 2020.006): o CNPJ dele e a identificação do vendedor lá, dos Parâmetros da conta do
    /// canal. Sem eles, a nota não sai por aqui.
    /// </summary>
    public const string MarketplaceIntermediaryMessage =
        "Pedido de marketplace sem o intermediador (NT 2020.006): informe o CNPJ do intermediador nos Parâmetros da conta do canal, ou use \"Nota informada por fora\".";

    /// <summary>MKT-00p: CNPJ com 14 dígitos e dígito verificador e a identificação do vendedor de 2 a 60 caracteres (o que o Emissor aceita no <c>infIntermed</c>).</summary>
    public static bool IsIntermediary(string? cnpj, string? sellerId) =>
        cnpj is { Length: 14 } && cnpj.All(char.IsAsciiDigit) && CnpjDigitsOk(cnpj) && sellerId?.Trim() is { Length: >= 2 and <= 60 };

    /// <summary>Dígitos verificadores do CNPJ numérico.</summary>
    public static bool CnpjDigitsOk(string cnpj)
    {
        if (cnpj.Length != 14 || cnpj.Distinct().Count() == 1)
        {
            return false;
        }

        static int Digit(string s, int length)
        {
            int[] weights = length == 12 ? [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2] : [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
            var sum = 0;
            for (var i = 0; i < length; i++)
            {
                sum += (s[i] - '0') * weights[i];
            }

            var rest = sum % 11;
            return rest < 2 ? 0 : 11 - rest;
        }

        return Digit(cnpj, 12) == cnpj[12] - '0' && Digit(cnpj, 13) == cnpj[13] - '0';
    }

    /// <summary>
    /// CA 28: <c>modFrete</c> pela forma de envio do pedido (nome do <c>SalesOrderShippingMethod</c>): entrega própria = transporte próprio por conta do
    /// emitente (3); correio = contratação por conta do emitente (0); transportadora = por conta do emitente (0) até a pessoa informar outro contratante;
    /// retirada no balcão = sem frete (9). Sem forma (ainda não informada) vale o padrão da configuração fiscal. A pessoa ajusta antes de emitir.
    /// </summary>
    public static int FreightModeFor(string? shippingMethod, int fallback) => shippingMethod switch
    {
        "OwnDelivery" => FreightOwnByIssuer,
        "Mail" => FreightIssuer,
        "Carrier" => FreightIssuer,
        "CounterPickup" => FreightNoTransport,
        _ => fallback,
    };

    /// <summary>MKT-00i2 (revisão B6): frete na nota (vFrete &gt; 0) com a modalidade "sem frete" (9) é recusado; devolve a mensagem, ou nulo quando vale.</summary>
    public static string? FreightModeConflict(decimal freight, int mode) =>
        freight > 0 && mode == FreightNoTransport ? "Há frete na nota: escolha a modalidade do frete (\"sem frete\" não vale com valor de frete)." : null;

    /// <summary>Modalidades aceitas no <c>modFrete</c> (0 a 4 e 9).</summary>
    public static bool IsFreightMode(int mode) => mode is >= 0 and <= 4 or 9;

    /// <summary>Valor do item como a venda conta: quantidade × preço (2 casas) − desconto.</summary>
    public static decimal Net(decimal quantity, decimal unitPrice, decimal discount) => Math.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero) - discount;

    /// <summary>
    /// M1 e CA 5: cada item igual à linha da venda (quantidade, preço e desconto) e a soma da nota (itens + frete + outras despesas) igual ao total da venda.
    /// Devolve o campo e a mensagem do primeiro desvio (a tela aponta a linha), ou null.
    /// </summary>
    public static (string Field, string Message)? Divergence(
        IReadOnlyList<(int Sequence, Guid? SaleLineId, decimal Quantity, decimal UnitPrice, decimal Discount)> items, decimal freight, decimal otherExpenses,
        IReadOnlyList<SaleLineAmounts> saleLines, decimal saleTotal)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(saleLines);
        var byLine = saleLines.ToDictionary(l => l.LineId);
        var ordered = items.OrderBy(i => i.Sequence).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            var item = ordered[index];
            var n = item.Sequence.ToString(CultureInfo.InvariantCulture);
            if (item.SaleLineId is not { } lineId || !byLine.TryGetValue(lineId, out var line))
            {
                return ($"items[{index.ToString(CultureInfo.InvariantCulture)}]", $"O item {n} não está na venda. Recarregue a nota.");
            }

            if (item.Quantity != line.Quantity || item.UnitPrice != line.UnitPrice || item.Discount != line.Discount)
            {
                return ($"items[{index.ToString(CultureInfo.InvariantCulture)}].quantity",
                    $"Na nota da venda, a quantidade, o preço e o desconto do item {n} ficam iguais aos da linha {line.LineNumber.ToString(CultureInfo.InvariantCulture)} da venda.");
            }
        }

        if (ordered.Count != saleLines.Count)
        {
            return ("items", "A nota tem de ter todas as linhas da venda. Recarregue a nota.");
        }

        var sum = ordered.Sum(i => Net(i.Quantity, i.UnitPrice, i.Discount)) + freight + otherExpenses;
        if (sum != saleTotal)
        {
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            var lineDiff = ordered.Select((i, index) => (index, i, line: byLine[i.SaleLineId!.Value]))
                .FirstOrDefault(x => Net(x.i.Quantity, x.i.UnitPrice, x.i.Discount) != x.line.Total);
            return lineDiff.line is { } diverging
                ? ($"items[{lineDiff.index.ToString(CultureInfo.InvariantCulture)}].discount",
                    $"A linha {diverging.LineNumber.ToString(CultureInfo.InvariantCulture)} soma {Net(lineDiff.i.Quantity, lineDiff.i.UnitPrice, lineDiff.i.Discount).ToString("C", pt)} na nota e {diverging.Total.ToString("C", pt)} na venda.")
                : ("freight", $"A soma da nota ({sum.ToString("C", pt)}) tem de ser igual ao total da venda ({saleTotal.ToString("C", pt)}).");
        }

        return null;
    }

    /// <summary>
    /// A2: linha da venda sem item de estoque (serviço, taxa) não vai para a NF-e de mercadoria; a nota da venda tem de cobrir a venda inteira, então a
    /// emissão é recusada com a linha no texto. Null quando todas as linhas vão para a nota.
    /// </summary>
    public static string? OutsideLinesMessage(IReadOnlyList<int> lineNumbers)
    {
        ArgumentNullException.ThrowIfNull(lineNumbers);
        if (lineNumbers.Count == 0)
        {
            return null;
        }

        var list = string.Join(", ", lineNumbers.Order().Select(n => n.ToString(CultureInfo.InvariantCulture)));
        return lineNumbers.Count == 1
            ? $"A linha {list} da venda não é mercadoria de estoque e não cabe na NF-e. Informe a nota por fora ou cancele o pedido e refaça a venda sem essa linha."
            : $"As linhas {list} da venda não são mercadoria de estoque e não cabem na NF-e. Informe a nota por fora ou cancele o pedido e refaça a venda sem essas linhas.";
    }

    /// <summary>
    /// M1 (vNF): o total da NF-e (itens + frete + outras despesas + tributos que somam no total, como IPI e ICMS-ST) tem de ser igual ao total da venda.
    /// A diferença aponta o tributo que a causa. Null quando fecha.
    /// </summary>
    public static string? TotalDivergence(decimal invoiceTotal, decimal saleTotal, IReadOnlyList<(string Code, decimal Amount)> addedTaxes)
    {
        ArgumentNullException.ThrowIfNull(addedTaxes);
        if (invoiceTotal == saleTotal)
        {
            return null;
        }

        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var taxes = addedTaxes.Where(t => t.Amount != 0m).GroupBy(t => t.Code, StringComparer.Ordinal)
            .Select(g => $"{TaxLabel(g.Key)} ({g.Sum(t => t.Amount).ToString("C", pt)})").ToList();
        var cause = taxes.Count == 0 ? $"diferença de {(invoiceTotal - saleTotal).ToString("C", pt)}" : string.Join(" e ", taxes);
        return $"O total da NF-e ({invoiceTotal.ToString("C", pt)}) fica diferente do total da venda ({saleTotal.ToString("C", pt)}) por causa de: {cause}. "
            + "Na nota da venda, o tributo que soma no total tem de estar no preço: revise a regra fiscal do item.";
    }

    /// <summary>Nome do tributo na mensagem (o código do cálculo com hífen: ICMS_ST = ICMS-ST).</summary>
    public static string TaxLabel(string code) => (code ?? string.Empty).Replace('_', '-');

    /// <summary>
    /// Chave de acesso da NF-e: 44 posições, todas números, menos o CNPJ do emitente (posições 7 a 20), que pode ser alfanumérico (CNPJ com letras, a
    /// partir de julho de 2026).
    /// </summary>
    public static bool IsAccessKey(string? key) =>
        key is { Length: 44 } && key.Select((c, i) => i is >= 6 and < 20 ? char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c) : char.IsAsciiDigit(c)).All(ok => ok);

    /// <summary>Dígito verificador da chave (módulo 11, pesos de 2 a 9 da direita para a esquerda; letra do CNPJ vale o código ASCII menos 48).</summary>
    public static int CheckDigit(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var sum = 0;
        var weight = 2;
        for (var i = body.Length - 1; i >= 0; i--)
        {
            sum += (body[i] - '0') * weight;
            weight = weight == 9 ? 2 : weight + 1;
        }

        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }

    /// <summary>
    /// M2 ("Nota informada por fora"): a chave conferida por inteiro: formato, dígito verificador, modelo 55, CNPJ do emitente igual ao da empresa, série e
    /// número iguais aos informados e o ano e mês (AAMM) iguais aos da data da nota. Devolve o campo e a mensagem do primeiro desvio, ou null.
    /// </summary>
    public static (string Field, string Message)? AccessKeyError(string key, string? companyDocument, int series, long number, DateOnly issuedOn)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!IsAccessKey(key))
        {
            return ("accessKey", "A chave de acesso tem 44 dígitos.");
        }

        if (CheckDigit(key[..43]) != key[43] - '0')
        {
            return ("accessKey", "A chave de acesso não confere (dígito verificador). Copie a chave de novo do DANFE.");
        }

        if (key.Substring(20, 2) != "55")
        {
            return ("accessKey", "A chave não é de NF-e (modelo 55).");
        }

        var cnpj = new string((companyDocument ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        if (cnpj.Length != 14)
        {
            return ("accessKey", "Informe o CNPJ da empresa em Dados da empresa antes de informar a nota.");
        }

        if (key.Substring(6, 14) != cnpj)
        {
            return ("accessKey", "A chave é de outro emitente: o CNPJ dela não é o da empresa.");
        }

        if (int.Parse(key.AsSpan(22, 3), CultureInfo.InvariantCulture) != series)
        {
            return ("series", "A série informada não é a da chave de acesso.");
        }

        if (long.Parse(key.AsSpan(25, 9), CultureInfo.InvariantCulture) != number)
        {
            return ("number", "O número informado não é o da chave de acesso.");
        }

        return key.Substring(2, 4) != issuedOn.ToString("yyMM", CultureInfo.InvariantCulture)
            ? ("issuedOn", "O mês da data da nota não é o da chave de acesso.")
            : null;
    }
}
