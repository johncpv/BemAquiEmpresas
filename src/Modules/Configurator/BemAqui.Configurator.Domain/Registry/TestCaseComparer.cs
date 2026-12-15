using System.Security.Cryptography;
using System.Text;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Uma linha da comparação de um caso de teste: o item, o esperado e o calculado (quantidade e pendência) e a situação.</summary>
public sealed record CaseRow(Guid ItemId, decimal? ExpectedQuantity, PendingKind ExpectedPending, decimal? CalculatedQuantity, PendingKind CalculatedPending, decimal Difference, ComparisonSituation Situation);

/// <summary>O veredito de um caso (CFG-02c CA 6): passou quando produto, linhas (item e quantidade) e pendências são iguais.</summary>
public sealed record CaseComparison(bool Passed, bool ProductEqual, bool UnidentifiedEqual, IReadOnlyList<CaseRow> Rows, int EqualRows, int DifferentRows);

/// <summary>
/// Compara o resultado esperado de um caso com o calculado (CFG-02c CA 6): casa o item pelo id e a quantidade com 4 casas decimais; quantidade zero equivale a
/// "não entra" dos dois lados; a pendência esperada casa com a calculada quando é o mesmo item e o mesmo tipo. Perda %, grupo e explicação não entram. Puro.
/// </summary>
public static class TestCaseComparer
{
    /// <summary>O resultado do motor reduzido ao que o caso guarda e compara: produto, uma linha por item (quantidade somada, ou pendência) e as pendências sem item.</summary>
    public static CaseExpectationDoc Snapshot(ProductResult? product, IReadOnlyList<MaterialLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var quantities = new Dictionary<Guid, decimal>();
        var pendings = new Dictionary<Guid, PendingKind>();
        var unidentified = 0;
        foreach (var line in lines)
        {
            if (line.ItemId is not { } item)
            {
                unidentified += line.Pending == PendingKind.None ? 0 : 1;
                continue;
            }

            if (line.Pending != PendingKind.None || line.Quantity is null)
            {
                pendings[item] = line.Pending == PendingKind.None ? PendingKind.ToDefine : line.Pending;
            }
            else
            {
                quantities[item] = quantities.GetValueOrDefault(item) + line.Quantity.Value;
            }
        }

        var result = new List<CaseLineDoc>();
        foreach (var (item, kind) in pendings.OrderBy(p => p.Key))
        {
            result.Add(new CaseLineDoc(item, null, kind));
        }

        foreach (var (item, quantity) in quantities.Where(q => !pendings.ContainsKey(q.Key)).OrderBy(q => q.Key))
        {
            if (Round(quantity) != 0m)
            {
                result.Add(new CaseLineDoc(item, Round(quantity), PendingKind.None));
            }
        }

        return new CaseExpectationDoc(product?.ItemId, product?.Pending ?? PendingKind.None, result.OrderBy(l => l.ItemId).ToList(), unidentified);
    }

    /// <summary>Resultado esperado a partir da lista colada: as linhas dela, o produto do calculado e nenhuma pendência (quem colou a lista disse o que espera).</summary>
    public static CaseExpectationDoc FromPasted(IReadOnlyList<ExpectedLineDoc> pasted, CaseExpectationDoc calculated)
    {
        ArgumentNullException.ThrowIfNull(pasted);
        ArgumentNullException.ThrowIfNull(calculated);
        var lines = pasted.Where(l => Round(l.Quantity) != 0m).GroupBy(l => l.ItemId).Select(g => new CaseLineDoc(g.Key, Round(g.Sum(l => l.Quantity)), PendingKind.None)).OrderBy(l => l.ItemId).ToList();
        return new CaseExpectationDoc(calculated.ProductItemId, calculated.ProductPending, lines, 0);
    }

    /// <summary>SHA-256 do resultado (texto invariável): é o que a tela devolve ao promover ou aceitar, para o servidor conferir que o calculado não mudou no meio.</summary>
    public static string Signature(CaseExpectationDoc expectation)
    {
        ArgumentNullException.ThrowIfNull(expectation);
        var text = new StringBuilder();
        text.Append(expectation.ProductItemId?.ToString("N") ?? "-").Append('|').Append(expectation.ProductPending).Append('|').Append(expectation.UnidentifiedPending);
        foreach (var line in expectation.Lines.OrderBy(l => l.ItemId))
        {
            text.Append(';').Append(line.ItemId.ToString("N")).Append('=').Append(line.Quantity is { } q ? Numbers.Format(Round(q)) : "-").Append(':').Append(line.Pending);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    public static CaseComparison Compare(CaseExpectationDoc expected, CaseExpectationDoc actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        var want = expected.Lines.GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.First());
        var have = actual.Lines.GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.First());
        var order = want.Keys.Concat(have.Keys.Where(k => !want.ContainsKey(k))).ToList();
        var rows = new List<CaseRow>(order.Count);
        foreach (var item in order)
        {
            want.TryGetValue(item, out var w);
            have.TryGetValue(item, out var h);
            var situation = (w, h) switch
            {
                (null, _) => ComparisonSituation.ExtraInCalculated,
                (_, null) => ComparisonSituation.MissingInCalculated,
                var (a, b) when a.Pending != b.Pending => ComparisonSituation.Pending,
                var (a, b) => Quantity(a) == Quantity(b) ? ComparisonSituation.Equal : ComparisonSituation.QuantityDifferent,
            };
            rows.Add(new CaseRow(item, w?.Quantity, w?.Pending ?? PendingKind.None, h?.Quantity, h?.Pending ?? PendingKind.None, (h?.Quantity ?? 0m) - (w?.Quantity ?? 0m), situation));
        }

        var equal = rows.Count(r => r.Situation == ComparisonSituation.Equal);
        var productEqual = expected.ProductItemId == actual.ProductItemId && expected.ProductPending == actual.ProductPending;
        var unidentifiedEqual = expected.UnidentifiedPending == actual.UnidentifiedPending;
        return new CaseComparison(productEqual && unidentifiedEqual && equal == rows.Count, productEqual, unidentifiedEqual, rows, equal, rows.Count - equal);
    }

    private static decimal Quantity(CaseLineDoc line) => line.Quantity is { } q ? Round(q) : 0m;

    private static decimal Round(decimal value) => Math.Round(value, DefinitionValidator.QuantityDecimals, MidpointRounding.AwayFromZero);
}
