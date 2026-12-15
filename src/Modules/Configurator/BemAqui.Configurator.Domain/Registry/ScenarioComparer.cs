using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Situação de uma linha na comparação "esperado × calculado" (CFG-02b CA 18).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ComparisonSituation>))]
public enum ComparisonSituation
{
    Equal,
    QuantityDifferent,
    MissingInCalculated,
    ExtraInCalculated,
    Pending,
}

/// <summary>Uma linha da comparação: o item, o esperado, o calculado e a diferença (calculado menos esperado). Quantidade ausente é "não entra".</summary>
public sealed record ComparisonRow(Guid ItemId, decimal? Expected, decimal? Calculated, decimal Difference, ComparisonSituation Situation);

/// <summary>Como o cenário terminou na execução (CA 19): igual, com diferenças, só com pendência, ou sem lista esperada.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ScenarioStatus>))]
public enum ScenarioStatus
{
    Equal,
    Different,
    Pending,
    NoExpected,
}

/// <summary>A comparação inteira. <see cref="UnidentifiedPending"/> conta as linhas pendentes sem item definido (não casam com nenhuma esperada).</summary>
public sealed record ScenarioComparison(IReadOnlyList<ComparisonRow> Rows, int EqualRows, int DifferentRows, int PendingRows, int UnidentifiedPending, ScenarioStatus Status);

/// <summary>
/// Compara a lista esperada com a calculada (CFG-02b CA 18). Casa o item pelo id e a quantidade com 4 casas decimais; quantidade zero equivale a "não
/// entra" dos dois lados; item calculado como pendência conta como diferença ("Pendência"). Puro: não lê banco nem relógio.
/// </summary>
public static class ScenarioComparer
{
    public static ScenarioComparison Compare(IReadOnlyList<ExpectedLineDoc>? expected, IReadOnlyList<MaterialLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var hasExpected = expected is { Count: > 0 };
        var wanted = new Dictionary<Guid, decimal>();
        var order = new List<Guid>();
        foreach (var line in expected ?? [])
        {
            var quantity = Round(line.Quantity);
            if (quantity != 0m && wanted.TryAdd(line.ItemId, quantity))
            {
                order.Add(line.ItemId);
            }
        }

        var got = new Dictionary<Guid, decimal>();
        var pending = new HashSet<Guid>();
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
                pending.Add(item);
            }
            else if (Round(line.Quantity.Value) != 0m)
            {
                got[item] = got.GetValueOrDefault(item) + line.Quantity.Value;
            }
        }

        if (!hasExpected)
        {
            return new ScenarioComparison([], 0, 0, 0, unidentified, ScenarioStatus.NoExpected);
        }

        foreach (var item in got.Keys.Where(k => !wanted.ContainsKey(k) && !pending.Contains(k)).Concat(pending.Where(p => !wanted.ContainsKey(p))))
        {
            order.Add(item);
        }

        var rows = new List<ComparisonRow>(order.Count);
        foreach (var item in order.Distinct())
        {
            decimal? want = wanted.TryGetValue(item, out var w) ? w : null;
            decimal? have = got.TryGetValue(item, out var g) ? Round(g) : null;
            if (pending.Contains(item))
            {
                rows.Add(new ComparisonRow(item, want, null, 0m, ComparisonSituation.Pending));
                continue;
            }

            var situation = (want, have) switch
            {
                (null, _) => ComparisonSituation.ExtraInCalculated,
                (_, null) => ComparisonSituation.MissingInCalculated,
                var (a, b) => a == b ? ComparisonSituation.Equal : ComparisonSituation.QuantityDifferent,
            };
            rows.Add(new ComparisonRow(item, want, have, (have ?? 0m) - (want ?? 0m), situation));
        }

        var equal = rows.Count(r => r.Situation == ComparisonSituation.Equal);
        var pendingRows = rows.Count(r => r.Situation == ComparisonSituation.Pending);
        var different = rows.Count - equal - pendingRows;
        var status = different > 0 ? ScenarioStatus.Different : pendingRows > 0 || unidentified > 0 ? ScenarioStatus.Pending : ScenarioStatus.Equal;
        return new ScenarioComparison(rows, equal, different, pendingRows, unidentified, status);
    }

    private static decimal Round(decimal value) => Math.Round(value, DefinitionValidator.QuantityDecimals, MidpointRounding.AwayFromZero);
}
