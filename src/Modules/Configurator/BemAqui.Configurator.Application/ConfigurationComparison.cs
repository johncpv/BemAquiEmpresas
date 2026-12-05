
namespace BemAqui.Configurator.Application;

/// <summary>Uma diferença de resposta, de linha da especificação ou de pergunta que muda o que foi vendido: o rótulo e os dois valores em texto de tela.</summary>
public sealed record MemorialComparisonChange(string Key, string Label, string? Before, string? After, string? Unit);

/// <summary>
/// Diferença da lista de materiais: <c>added</c> (só na revisão nova), <c>removed</c> (só na outra) ou <c>quantity</c> (mesma peça, quantidade diferente).
/// Nunca leva custo (CFG-04b CA 12).
/// </summary>
public sealed record ComparisonLine(string Kind, Guid ItemId, string ItemCode, string ItemName, string UnitCode, decimal? Before, decimal? After);

/// <summary>
/// Memorial lado a lado com outra revisão da mesma raiz (CFG-04b CA 2 e 4): o que mudou nas respostas, na especificação e na lista de materiais, o que mudou
/// por causa das regras do configurador ("Regras do configurador: rev. N → rev. M") e a lista de respostas que mudam o que foi vendido. <see cref="Cause"/>
/// separa o que veio das respostas do que veio das regras: <c>none</c>, <c>answers</c>, <c>rules</c> ou <c>both</c>.
/// </summary>
public sealed record ConfigurationComparison(
    Guid Id,
    Guid AgainstId,
    string Number,
    int Revision,
    int AgainstRevision,
    int RulesRevision,
    int AgainstRulesRevision,
    bool RulesChanged,
    bool AnswersChanged,
    string Cause,
    IReadOnlyList<MemorialComparisonChange> Answers,
    IReadOnlyList<MemorialComparisonChange> Specification,
    IReadOnlyList<ComparisonLine> Lines,
    IReadOnlyList<MemorialComparisonChange> CommercialChanges,
    bool CommercialChanged);

/// <summary>Comparador puro de duas revisões do memorial (CFG-04b CA 2, 4 e 5), sobre as telas já mascaradas para quem pede.</summary>
public static class ConfigurationComparer
{
    public static ConfigurationComparison Compare(ConfigurationView after, ConfigurationView before, IReadOnlySet<string> commercialKeys)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(commercialKeys);
        var answers = Diff(before.Answers.Select(a => (a.Key, a.Label, a.Value, a.Raw, a.Unit)), after.Answers.Select(a => (a.Key, a.Label, a.Value, a.Raw, a.Unit)));
        var spec = Diff(before.Specification.Select(s => (s.Key, s.Label, s.Value, s.Value, s.Unit)), after.Specification.Select(s => (s.Key, s.Label, s.Value, s.Value, s.Unit)));
        var commercial = answers.Where(a => commercialKeys.Contains(a.Key)).ToList();
        var rulesChanged = after.ConfiguratorRevision != before.ConfiguratorRevision;
        var answersChanged = answers.Count > 0;
        return new ConfigurationComparison(after.Id ?? Guid.Empty, before.Id ?? Guid.Empty, after.Number ?? before.Number ?? string.Empty, after.Revision, before.Revision,
            after.ConfiguratorRevision, before.ConfiguratorRevision, rulesChanged, answersChanged,
            answersChanged ? rulesChanged ? "both" : "answers" : rulesChanged ? "rules" : "none",
            answers, spec, Lines(before, after), commercial, commercial.Count > 0);
    }

    private sealed record Row(string Key, string Label, string Value, string Raw, string? Unit);

    private static List<MemorialComparisonChange> Diff(IEnumerable<(string Key, string Label, string Value, string Raw, string? Unit)> before, IEnumerable<(string Key, string Label, string Value, string Raw, string? Unit)> after)
    {
        Dictionary<string, Row> Index(IEnumerable<(string Key, string Label, string Value, string Raw, string? Unit)> rows) =>
            rows.GroupBy(x => x.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Row(g.First().Key, g.First().Label, g.First().Value, g.First().Raw, g.First().Unit), StringComparer.Ordinal);
        var old = Index(before);
        var now = Index(after);
        var changes = new List<MemorialComparisonChange>();
        foreach (var key in now.Keys.Concat(old.Keys.Where(k => !now.ContainsKey(k))))
        {
            var o = old.GetValueOrDefault(key);
            var n = now.GetValueOrDefault(key);
            if (!string.Equals(o is null ? null : Normal(o.Raw), n is null ? null : Normal(n.Raw), StringComparison.Ordinal))
            {
                changes.Add(new MemorialComparisonChange(key, (n ?? o)!.Label, o?.Value, n?.Value, (n ?? o)!.Unit));
            }
        }

        return changes;
    }

    /// <summary>Número compara normalizado (1,0 = 1,00), como na marca "muda o que foi vendido".</summary>
    private static string Normal(string value) =>
        decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number.ToString("0.#############################", System.Globalization.CultureInfo.InvariantCulture)
            : value;

    private static List<ComparisonLine> Lines(ConfigurationView before, ConfigurationView after)
    {
        static Dictionary<Guid, (SimItem Item, decimal Quantity)> Totals(ConfigurationView v) => v.Lines
            .Where(l => !l.IsRemoved && l.Item is not null && l.Quantity is not null)
            .GroupBy(l => l.Item!.Id).ToDictionary(g => g.Key, g => (g.First().Item!, g.Sum(l => l.Quantity!.Value)));
        var old = Totals(before);
        var now = Totals(after);
        var changes = new List<ComparisonLine>();
        foreach (var (id, n) in now.OrderBy(x => x.Value.Item.Code, StringComparer.Ordinal))
        {
            if (!old.TryGetValue(id, out var o))
            {
                changes.Add(new ComparisonLine("added", id, n.Item.Code, n.Item.Name, n.Item.UnitCode, null, n.Quantity));
            }
            else if (o.Quantity != n.Quantity)
            {
                changes.Add(new ComparisonLine("quantity", id, n.Item.Code, n.Item.Name, n.Item.UnitCode, o.Quantity, n.Quantity));
            }
        }

        foreach (var (id, o) in old.Where(x => !now.ContainsKey(x.Key)).OrderBy(x => x.Value.Item.Code, StringComparer.Ordinal))
        {
            changes.Add(new ComparisonLine("removed", id, o.Item.Code, o.Item.Name, o.Item.UnitCode, o.Quantity, null));
        }

        return changes;
    }
}
