using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Leitor do relatório de liberações do Mercado Pago (MKT-01h CA 12 a 18), o mesmo para o arquivo baixado pelo acesso da conta (caminho A) e para o enviado por uma
/// pessoa (caminho B). Colunas reconhecidas <b>pelo nome do cabeçalho</b> (a ordem não importa), layouts e tipos de linha nas tabelas abaixo, todos <b>a confirmar na
/// MKT-000b</b> com o relatório gravado da conta de teste (<see cref="MercadoLivreLimits.Table"/>). Função pura: não chama o canal, não grava, não loga.
/// <para>
/// O arquivo é não confiável: teto de bytes e de linhas, UTF-8 estrito, número com ponto decimal (ou vírgula, com separador ponto e vírgula) e até 2 casas, sem milhar, em <c>decimal</c> (nunca ponto flutuante);
/// coluna numérica com texto, valor fora da faixa, id fora da forma, fórmula em célula ou data ilegível recusam o arquivo inteiro (nulo: "Relatório não
/// reconhecido"). As colunas do comprador (nome, documento, e-mail) <b>nunca são lidas</b>: só as colunas da tabela do layout saem daqui. A descrição do canal só
/// vira tipo neutro ou código curto; texto livre não sai.
/// </para>
/// </summary>
public static partial class MercadoLivrePayouts
{
    /// <summary>Teto do arquivo (o mesmo do envio por pessoa) e de linhas lidas (a base recusa acima do seu próprio teto, menor).</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    public const int MaxRows = 20_000;

    public const int MaxColumns = 120;

    public const int CellMax = 300;

    // ---- colunas (nomes do relatório de liberações, a confirmar)

    public const string DateColumn = "DATE";
    public const string SourceColumn = "SOURCE_ID";
    public const string RecordTypeColumn = "RECORD_TYPE";
    public const string DescriptionColumn = "DESCRIPTION";
    public const string CreditColumn = "NET_CREDIT_AMOUNT";
    public const string DebitColumn = "NET_DEBIT_AMOUNT";
    public const string GrossColumn = "GROSS_AMOUNT";
    public const string FeeColumn = "MP_FEE_AMOUNT";
    public const string FinancingColumn = "FINANCING_FEE_AMOUNT";
    public const string ShippingColumn = "SHIPPING_FEE_AMOUNT";
    public const string TaxesColumn = "TAXES_AMOUNT";
    public const string CouponColumn = "COUPON_AMOUNT";
    public const string OrderColumn = "ORDER_ID";
    public const string PackColumn = "PACK_ID";
    public const string CurrencyColumn = "CURRENCY";

    /// <summary>Um layout conhecido: as colunas obrigatórias e as opcionais lidas. Qualquer outra coluna do arquivo é ignorada sem ler (inclusive as do comprador).</summary>
    public sealed record Layout(string Name, IReadOnlyList<string> Required, IReadOnlyList<string> Optional);

    /// <summary>Layouts reconhecidos (CA 12). Arquivo que não tem todas as obrigatórias de algum deles: "Relatório não reconhecido".</summary>
    public static IReadOnlyList<Layout> Layouts { get; } =
    [
        new("release_report",
            [DateColumn, SourceColumn, RecordTypeColumn, DescriptionColumn, CreditColumn, DebitColumn, GrossColumn],
            [FeeColumn, FinancingColumn, ShippingColumn, TaxesColumn, CouponColumn, OrderColumn, PackColumn, CurrencyColumn]),
    ];

    /// <summary>Tipos de registro que não são movimentação (saldo inicial): pulados.</summary>
    public static IReadOnlySet<string> SkippedRecordTypes { get; } = new HashSet<string>(StringComparer.Ordinal) { "initial_available_balance" };

    /// <summary>Tipos de registro do total do relatório: o líquido dele é o total declarado, conferido pela base com a soma das linhas (CA 17).</summary>
    public static IReadOnlySet<string> TotalRecordTypes { get; } = new HashSet<string>(StringComparer.Ordinal) { "total" };

    /// <summary>
    /// Descrição da linha → tipo neutro (CA 13 e 14). Tarifa avulsa leva o tipo da tarifa; o que não está aqui vira <see cref="PayoutReleaseKinds.Adjustment"/> com
    /// sinal. Nenhum percentual: os valores são os do arquivo.
    /// </summary>
    public static IReadOnlyDictionary<string, (string Kind, string? FeeKind)> Descriptions { get; } = new Dictionary<string, (string, string?)>(StringComparer.Ordinal)
    {
        ["payment"] = (PayoutReleaseKinds.OrderRelease, null),
        ["refund"] = (PayoutReleaseKinds.Refund, null),
        ["chargeback"] = (PayoutReleaseKinds.Chargeback, null),
        ["payout"] = (PayoutReleaseKinds.Withdrawal, null),
        ["withdrawal"] = (PayoutReleaseKinds.Withdrawal, null),
        ["shipping"] = (PayoutReleaseKinds.Fee, ChannelFeeKinds.SellerShipping),
        ["fee_release_in_advance"] = (PayoutReleaseKinds.Fee, ChannelFeeKinds.Advance),
        ["installment_fee"] = (PayoutReleaseKinds.Fee, ChannelFeeKinds.Advance),
        ["tax_withholding"] = (PayoutReleaseKinds.Fee, ChannelFeeKinds.WithheldTax),
    };

    /// <summary>
    /// Colunas de custo da liberação de venda → tipo neutro (CA 13 e 14): a tarifa do canal fica na própria liberação (comissão); antecipação/parcelamento, frete,
    /// impostos retidos e cupom viram tarifas à parte do mesmo pedido, nunca somadas à comissão. Cupom: quem financia é a confirmar (código próprio, "Outras tarifas").
    /// </summary>
    public static IReadOnlyList<(string Column, string FeeKind, string Suffix)> SplitCosts { get; } =
    [
        (FinancingColumn, ChannelFeeKinds.Advance, "fin"),
        (ShippingColumn, ChannelFeeKinds.SellerShipping, "shp"),
        (TaxesColumn, ChannelFeeKinds.WithheldTax, "tax"),
        (CouponColumn, "coupon", "cpn"),
    ];

    /// <summary>Data sem fuso no arquivo: lida no fuso de exibição do relatório (a confirmar; o padrão do relatório é configurável na conta).</summary>
    public static TimeSpan DefaultOffset { get; } = TimeSpan.FromHours(-3);

    [GeneratedRegex(@"^-?\d{1,15}(\.\d{1,2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex MoneyPattern();

    [GeneratedRegex(@"^-?\d{1,15},\d{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommaMoneyPattern();

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss.fffzzz", "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'",
    ];

    private static readonly string[] LocalDateFormats = ["yyyy-MM-dd'T'HH:mm:ss.fff", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Lê o arquivo. <paramref name="sellerId"/>: o vendedor dono do acesso que baixou o relatório (caminho A); nulo no arquivo enviado (o relatório não diz de quem
    /// é, e a base confere pelos pedidos, CA 11). <paramref name="from"/> e <paramref name="to"/>: o período pedido (caminho A); nulos, o período é o das linhas.
    /// Nulo: arquivo vazio, ilegível, de layout desconhecido ou com valor fora da forma.
    /// </summary>
    public static PayoutReportRaw? Parse(ReadOnlySpan<byte> content, string? sellerId = null, DateOnly? from = null, DateOnly? to = null)
    {
        try
        {
            return Read(content, sellerId, from, to);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or ArgumentException or OverflowException or FormatException)
        {
            return null;
        }
    }

    private static PayoutReportRaw? Read(ReadOnlySpan<byte> content, string? sellerId, DateOnly? from, DateOnly? to)
    {
        if (content.IsEmpty || content.Length > MaxBytes)
        {
            return null;
        }

        var text = StrictUtf8.GetString(content.StartsWith("﻿"u8) ? content[3..] : content);
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        // O separador é o que faz o cabeçalho ser reconhecido (o relatório deixa escolher vírgula ou ponto e vírgula).
        var separator = ',';
        var rows = Rows(text, separator);
        var layout = rows is { Count: > 0 } ? Recognize(rows[0]) : null;
        if (layout is null)
        {
            separator = ';';
            rows = Rows(text, separator);
            layout = rows is { Count: > 0 } ? Recognize(rows[0]) : null;
        }

        if (rows is null || layout is null)
        {
            return null;
        }

        var header = rows[0].Select(Name).ToList();
        if (header.Distinct(StringComparer.Ordinal).Count() != header.Count)
        {
            return null;
        }

        var comma = separator == ';';
        var index = layout.Required.Concat(layout.Optional).Where(header.Contains).ToDictionary(c => c, c => header.IndexOf(c), StringComparer.Ordinal);
        var entries = new List<Entry>();
        decimal? declared = null;
        foreach (var row in rows.Skip(1))
        {
            if (row.Count == 1 && row[0].Length == 0)
            {
                continue;
            }

            if (row.Count != header.Count)
            {
                return null;
            }

            // Só as colunas do layout são lidas; célula com cara de fórmula (=, +, @, tabulação) recusa o arquivo inteiro (revisão B5).
            string Cell(string column) => index.TryGetValue(column, out var i) ? Safe(row[i]) : string.Empty;

            var record = MercadoLivreFees.Code(Cell(RecordTypeColumn));
            if (SkippedRecordTypes.Contains(record))
            {
                continue;
            }

            if (Amount(Cell(CreditColumn), comma) is not { } credit || Amount(Cell(DebitColumn), comma) is not { } debit || credit < 0 || debit < 0)
            {
                return null;
            }

            var net = credit - debit;
            if (TotalRecordTypes.Contains(record))
            {
                declared = (declared ?? 0m) + net;
                continue;
            }

            if (Cell(CurrencyColumn) is { Length: > 0 } currency && currency != MercadoLivreOrders.Currency)
            {
                return null;
            }

            var source = Cell(SourceColumn);
            if (!MercadoLivreOrders.IsNumericId(source) || Day(Cell(DateColumn)) is not { } day)
            {
                return null;
            }

            var order = Order(Cell(OrderColumn), Cell(PackColumn), out var badOrder);
            if (badOrder || Amount(Cell(GrossColumn), comma) is not { } grossSigned)
            {
                return null;
            }

            var costs = new List<(string Column, decimal Value)>();
            foreach (var column in new[] { FeeColumn }.Concat(SplitCosts.Select(c => c.Column)))
            {
                if (Amount(Cell(column), comma) is not { } value)
                {
                    return null;
                }

                costs.Add((column, Math.Abs(value)));
            }

            var description = MercadoLivreFees.Code(Cell(DescriptionColumn));
            entries.Add(new Entry(Reference(source, description, day, net), description, order, Math.Abs(grossSigned), credit, debit, net, costs, day));
        }

        // Referência (revisão A1 e M1): pagamento, descrição, data e líquido, para que o estorno parcial de outro dia (mesmo pagamento, outro relatório) seja outra
        // movimentação, e não uma "já importada". A mesma referência repetida no arquivo só ganha o número da ocorrência quando o relatório traz o total declarado (a
        // base confere a soma e recusa se a repetição for erro); sem total, a repetição fica como está e a base recusa o relatório ("repete a mesma movimentação").
        // Nada é descartado em silêncio.
        var lines = new List<PayoutLineRaw>();
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var reference = entry.Reference;
            var count = occurrences[reference] = occurrences.GetValueOrDefault(reference) + 1;
            if (count > 1 && declared is not null)
            {
                reference += "-" + count.ToString(CultureInfo.InvariantCulture);
            }

            if (reference.Length > MaxReference)
            {
                return null;
            }

            lines.AddRange(Translate(reference, entry.Description, entry.Order, entry.Gross, entry.Credit, entry.Debit, entry.Net, entry.Costs, entry.Day));
        }

        if (lines.Count == 0)
        {
            return null;
        }

        var first = from ?? lines.Min(l => l.ReleasedOn);
        var last = to ?? lines.Max(l => l.ReleasedOn);
        return new PayoutReportRaw(sellerId, MercadoLivreOrders.Currency, first, last, lines, declared);
    }

    /// <summary>Teto da referência antes do sufixo de tarifa à parte (<c>-fin</c>, <c>-shp</c>...): a base aceita até 80.</summary>
    private const int MaxReference = 76;

    private sealed record Entry(string Reference, string Description, string? Order, decimal Gross, decimal Credit, decimal Debit, decimal Net,
        List<(string Column, decimal Value)> Costs, DateOnly Day);

    /// <summary>Pagamento, descrição, data (aaaammdd) e líquido em centavos, com <c>n</c> no débito: estável na releitura do mesmo relatório.</summary>
    internal static string Reference(string source, string description, DateOnly day, decimal net) =>
        string.Join('-', source, description, day.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            (net < 0 ? "n" : string.Empty) + decimal.ToInt64(Math.Abs(net) * 100m).ToString(CultureInfo.InvariantCulture));

    /// <summary>Célula lida: sem espaços nas pontas; começo de fórmula de planilha recusa o arquivo (o arquivo é não confiável).</summary>
    private static string Safe(string cell)
    {
        var value = cell.Trim();
        if (cell.Length > 0 && cell[0] is '=' or '+' or '@' or '\t' or '\r' || value.Length > 0 && value[0] is '=' or '+' or '@')
        {
            throw new FormatException("célula com fórmula");
        }

        return value;
    }

    /// <summary>
    /// Uma linha do relatório em linhas neutras (CA 13 a 15). A liberação de venda leva a tarifa do canal (comissão) e as outras colunas de custo viram tarifas à parte
    /// do mesmo pedido; o líquido do arquivo precisa fechar com bruto − custos: senão a liberação sai com o líquido do arquivo e a base recusa o relatório inteiro
    /// (nenhum valor é ajustado para fechar). Sem referência de pedido, a movimentação vira ajuste com sinal, sem pedido (a base trata como "sem pedido").
    /// </summary>
    private static IEnumerable<PayoutLineRaw> Translate(
        string reference, string description, string? order, decimal gross, decimal credit, decimal debit, decimal net, List<(string Column, decimal Value)> costs, DateOnly day)
    {
        var (kind, feeKind) = Descriptions.TryGetValue(description, out var mapped) ? mapped : (PayoutReleaseKinds.Adjustment, null);
        if (net == 0)
        {
            yield break;
        }

        var adjustment = new PayoutLineRaw(reference, PayoutReleaseKinds.Adjustment, null, null, 0m, 0m, net, day);
        switch (kind)
        {
            case PayoutReleaseKinds.OrderRelease when order is not null && net > 0:
            {
                var commission = costs[0].Value;
                var split = SplitCosts.Select((c, i) => (c.FeeKind, c.Suffix, Value: costs[i + 1].Value)).Where(c => c.Value > 0).ToList();
                if (gross - commission - split.Sum(c => c.Value) != net)
                {
                    // Não fecha: a linha vai com todos os custos e o líquido do arquivo, e a base recusa o relatório (bruto − tarifa ≠ líquido).
                    yield return new PayoutLineRaw(reference, kind, ChannelFeeKinds.Commission, order, gross, commission + split.Sum(c => c.Value), net, day);
                    yield break;
                }

                yield return new PayoutLineRaw(reference, kind, commission > 0 ? ChannelFeeKinds.Commission : null, order, gross, commission, gross - commission, day);
                foreach (var (fee, suffix, value) in split)
                {
                    yield return new PayoutLineRaw(reference + "-" + suffix, PayoutReleaseKinds.Fee, fee, order, 0m, value, value, day);
                }

                yield break;
            }

            case PayoutReleaseKinds.Refund or PayoutReleaseKinds.Chargeback when order is not null && credit == 0:
                yield return new PayoutLineRaw(reference, kind, null, order, 0m, 0m, debit, day);
                yield break;
            case PayoutReleaseKinds.Withdrawal when credit == 0:
                yield return new PayoutLineRaw(reference, kind, null, null, 0m, 0m, debit, day);
                yield break;
            case PayoutReleaseKinds.Fee when credit == 0:
                yield return new PayoutLineRaw(reference, kind, feeKind, order, 0m, debit, debit, day);
                yield break;
            default:
                yield return adjustment;
                yield break;
        }
    }

    /// <summary>O pedido da linha: <c>ORDER_ID</c>; sem ele, o carrinho (<c>PACK_ID</c>, chave do espelho do carrinho). Valor presente fora da forma: arquivo recusado.</summary>
    private static string? Order(string order, string pack, out bool invalid)
    {
        invalid = false;
        if (order.Length > 0)
        {
            invalid = !MercadoLivreOrders.IsNumericId(order);
            return invalid ? null : order;
        }

        if (pack.Length > 0)
        {
            invalid = !MercadoLivreOrders.IsNumericId(pack);
            return invalid ? null : MercadoLivreOrders.CartKey(pack);
        }

        return null;
    }

    /// <summary>
    /// Valor: vazio é zero; só dígitos, sinal e decimal com até 2 casas, sem separador de milhar, cultura fixa; acima do teto da base, nulo (o arquivo é recusado).
    /// Com ponto e vírgula como separador (padrão pt-BR), a vírgula decimal também vale (revisão B2): sem milhar, "1,50" não é ambíguo, e "1.234" (3 casas) é recusado.
    /// </summary>
    private static decimal? Amount(string cell, bool comma)
    {
        if (comma && CommaMoneyPattern().IsMatch(cell))
        {
            cell = cell.Replace(',', '.');
        }

        if (cell.Length == 0)
        {
            return 0m;
        }

        if (!MoneyPattern().IsMatch(cell) || !decimal.TryParse(cell, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }

        return Math.Abs(value) <= ChannelOrderInput.MaxAmount ? value : null;
    }

    /// <summary>A data de disponibilidade do dinheiro (CA 16), no fuso do arquivo, convertida para a data de negócio de <c>America/Sao_Paulo</c>.</summary>
    private static DateOnly? Day(string cell)
    {
        if (cell.Length is 0 or > 40)
        {
            return null;
        }

        if (DateTimeOffset.TryParseExact(cell, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            return DateOnly.FromDateTime(BusinessTime.ToBusiness(at).DateTime);
        }

        if (DateTime.TryParseExact(cell, LocalDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            return DateOnly.FromDateTime(BusinessTime.ToBusiness(new DateTimeOffset(local, DefaultOffset)).DateTime);
        }

        return null;
    }

    private static Layout? Recognize(IReadOnlyList<string> header)
    {
        var names = header.Select(Name).ToHashSet(StringComparer.Ordinal);
        return Layouts.FirstOrDefault(l => l.Required.All(names.Contains));
    }

    private static string Name(string cell) => cell.Trim().Trim('"').ToUpperInvariant();

    /// <summary>
    /// Separa o texto em linhas e células (CSV com aspas, RFC 4180). Mais de <see cref="MaxRows"/> linhas, de <see cref="MaxColumns"/> colunas, célula acima de
    /// <see cref="CellMax"/> ou aspas sem fechar: nulo.
    /// </summary>
    private static List<List<string>>? Rows(string text, char separator)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"' && cell.Length == 0)
            {
                quoted = true;
            }
            else if (c == separator)
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(cell.ToString());
                cell.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                cell.Append(c);
            }

            if (cell.Length > CellMax || row.Count > MaxColumns || rows.Count > MaxRows)
            {
                return null;
            }
        }

        if (quoted)
        {
            return null;
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }

    // ---- caminho A: a lista de relatórios gerados

    /// <summary>Nome do arquivo do relatório: só letras, dígitos, <c>_</c>, <c>.</c> e <c>-</c>, terminado em <c>.csv</c>. Fora disso, o nome nem entra na URL.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,115}\.csv$", RegexOptions.CultureInvariant)]
    public static partial Regex FileNamePattern();

    /// <summary>
    /// Lê <c>/v1/account/release_report/list</c> e devolve o nome do arquivo gerado para o período (o começo e o fim iguais aos pedidos), ou vazio quando ainda não
    /// há. Nulo: resposta fora da forma.
    /// </summary>
    public static string? FindReport(JsonElement root, DateTimeOffset begin, DateTimeOffset end)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > 1000)
        {
            return null;
        }

        foreach (var entry in root.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (Instant(entry, "begin_date") == begin && Instant(entry, "end_date") == end
                && entry.TryGetProperty("file_name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() is { } file && FileNamePattern().IsMatch(file))
            {
                return file;
            }
        }

        return string.Empty;

        static DateTimeOffset? Instant(JsonElement entry, string field) =>
            entry.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 40 } text
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
    }

    /// <summary>O período pedido ao canal: do começo do primeiro dia ao último segundo do último dia, no fuso de negócio, em UTC.</summary>
    public static (DateTimeOffset Begin, DateTimeOffset End) Period(DateOnly from, DateOnly to) =>
        (BusinessTime.StartOfDayUtc(from), BusinessTime.StartOfDayUtc(to.AddDays(1)).AddSeconds(-1));

    public static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
