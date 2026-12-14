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
/// O arquivo é não confiável: teto de bytes e de linhas, UTF-8 estrito, número só com ponto decimal e até 2 casas, em <c>decimal</c> (nunca ponto flutuante);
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
        var rows = Rows(text, ',');
        var layout = rows is { Count: > 0 } ? Recognize(rows[0]) : null;
        if (layout is null)
        {
            rows = Rows(text, ';');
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

        var index = layout.Required.Concat(layout.Optional).Where(header.Contains).ToDictionary(c => c, c => header.IndexOf(c), StringComparer.Ordinal);
        var lines = new List<PayoutLineRaw>();
        var seen = new Dictionary<string, (string Signature, int Count)>(StringComparer.Ordinal);
        var duplicates = 0;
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

            string Cell(string column) => index.TryGetValue(column, out var i) ? row[i].Trim() : string.Empty;

            var record = MercadoLivreFees.Code(Cell(RecordTypeColumn));
            if (SkippedRecordTypes.Contains(record))
            {
                continue;
            }

            if (Amount(Cell(CreditColumn)) is not { } credit || Amount(Cell(DebitColumn)) is not { } debit || credit < 0 || debit < 0)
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
            if (badOrder || Amount(Cell(GrossColumn)) is not { } grossSigned)
            {
                return null;
            }

            var costs = new List<(string Column, decimal Value)>();
            foreach (var column in new[] { FeeColumn }.Concat(SplitCosts.Select(c => c.Column)))
            {
                if (Amount(Cell(column)) is not { } value)
                {
                    return null;
                }

                costs.Add((column, Math.Abs(value)));
            }

            var description = MercadoLivreFees.Code(Cell(DescriptionColumn));
            var reference = source + "-" + description;
            // Linha idêntica repetida (mesma referência e mesmos valores) é descartada com contagem (CA 17); a mesma referência com outros valores é outra movimentação
            // do mesmo pagamento (ex.: dois estornos parciais) e ganha o número da ocorrência, estável na releitura (o relatório vem em ordem).
            var signature = string.Join('|', record, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), credit.ToString(CultureInfo.InvariantCulture),
                debit.ToString(CultureInfo.InvariantCulture), grossSigned.ToString(CultureInfo.InvariantCulture), order ?? string.Empty,
                string.Join(',', costs.Select(c => c.Value.ToString(CultureInfo.InvariantCulture))));
            if (seen.TryGetValue(reference, out var previous))
            {
                if (previous.Signature == signature)
                {
                    duplicates++;
                    continue;
                }

                seen[reference] = (previous.Signature, previous.Count + 1);
                reference += "-" + (previous.Count + 1).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                seen[reference] = (signature, 1);
            }

            lines.AddRange(Translate(reference, description, order, Math.Abs(grossSigned), credit, debit, net, costs, day));
        }

        if (lines.Count == 0)
        {
            return null;
        }

        var first = from ?? lines.Min(l => l.ReleasedOn);
        var last = to ?? lines.Max(l => l.ReleasedOn);
        return new PayoutReportRaw(sellerId, MercadoLivreOrders.Currency, first, last, lines, declared, duplicates);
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

    /// <summary>Valor: vazio é zero; só dígitos, sinal e ponto decimal com até 2 casas, cultura fixa; acima do teto da base, nulo (o arquivo é recusado).</summary>
    private static decimal? Amount(string cell)
    {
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
