using System.Globalization;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Monta a resposta da simulação (CFG-02b CA 6 a 11): produto, especificação, verificações, lista de materiais, pendências, regras que não entraram e o
/// "Por quê?" encadeado. Só lê o resultado do motor e o documento da revisão; não consulta banco e nunca leva custo.
/// </summary>
internal sealed partial class SimulationBuilder
{
    private readonly DefinitionDoc _doc;
    private readonly IReadOnlyDictionary<Guid, ItemSummary> _items;
    private readonly Dictionary<string, (string Label, string? Unit, QuestionDoc? Question)> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _calcWhy = new(StringComparer.Ordinal);

    private SimulationBuilder(DefinitionDoc doc, IReadOnlyDictionary<Guid, ItemSummary> items)
    {
        _doc = doc;
        _items = items;
        foreach (var q in doc.Questions)
        {
            _names[q.Key] = (q.Label, q.UnitLabel, q);
        }

        foreach (var c in doc.Constants)
        {
            _names[c.Key] = (c.Label, c.UnitLabel, null);
        }

        foreach (var v in doc.Variables)
        {
            _names[v.Key] = (v.Label, v.UnitLabel, null);
        }
    }

    public static SimulationView Build(
        ConfiguratorRevision revision,
        DefinitionDoc doc,
        CompiledDefinition definition,
        IReadOnlyDictionary<string, InputValue> inputs,
        CalculationOutput output,
        ScenarioComparison? comparison,
        IReadOnlyDictionary<Guid, ItemSummary> items,
        int ignored)
    {
        _ = definition;
        return new SimulationBuilder(doc, items).Run(revision, inputs, output, comparison, ignored);
    }

    private SimulationView Run(ConfiguratorRevision revision, IReadOnlyDictionary<string, InputValue> inputs, CalculationOutput output, ScenarioComparison? comparison, int ignored)
    {
        var result = output.Result;
        var explanation = output.Explanation;
        var why = BuildWhy(explanation);
        var values = result.Values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);

        SimProduct? product = null;
        if (result.Product is { } p)
        {
            product = new SimProduct(p.ItemId is { } id ? Item(id, p.ItemCode) : null, p.Pending, p.PendingReason is { } r ? Friendly(r) : null, why.ContainsKey("product") ? "product" : null);
        }

        var checks = BuildChecks(result, why);
        var lines = result.Lines.Select(l => new SimLine(l.Sequence, l.Group, l.ItemId is { } id ? Item(id, l.ItemCode) : null, l.Quantity, l.ScrapPct, l.Pending, l.PendingCode,
            l.PendingReason is { } reason ? Friendly(reason) : null, l.RuleIds, l.RuleIds.Select(r => "rule:" + r.ToString("D")).Where(why.ContainsKey).ToList())).ToList();
        var skipped = (explanation?.Rules ?? []).Where(r => !r.Included)
            .Select(r => new SimSkippedRule(r.RuleId, RuleTitle(r.RuleId), r.Reason is { } why1 ? Friendly(why1) : null, "rule:" + r.RuleId.ToString("D"))).ToList();
        var pendings = BuildPendings(result, values, lines);
        var errorCount = pendings.Count(n => n.Source == "rule_error");
        return new SimulationView(revision.ConfiguratorId, revision.Id, revision.Revision, revision.Status, result.EngineVersion, result.ResultHash, result.Steps, product,
            BuildSpecification(inputs, values, why), checks, lines, skipped, pendings, errorCount,
            checks.Any(c => c.State == CheckState.Failed && c.Severity == CheckSeverity.Block), BuildSuggestions(inputs, values), why,
            comparison is null ? null : BuildComparison(comparison), ignored);
    }

    // ---- itens e textos ----

    private SimItem? Item(Guid id, string? code) =>
        _items.TryGetValue(id, out var i)
            ? new SimItem(i.Id, i.Code, i.Name, i.UnitCode, i.IsActive)
            : code is null ? null : new SimItem(id, code, code, string.Empty, false);

    /// <summary>Vocabulário de tela (revisão §4): "Consultar" é "Fora das regras" e "A definir" é "Valor não cadastrado".</summary>
    internal static string Friendly(string text)
    {
        if (text.StartsWith("Consultar: ", StringComparison.Ordinal))
        {
            return "Fora das regras: " + text["Consultar: ".Length..];
        }

        if (text.StartsWith("A definir: ", StringComparison.Ordinal))
        {
            return "Valor não cadastrado: " + text["A definir: ".Length..];
        }

        return text.StartsWith("Erro: ", StringComparison.Ordinal) ? "Erro de cálculo: " + text["Erro: ".Length..] : text;
    }

    internal static PendingKind KindOf(Value value) => value.Kind switch
    {
        ValueKind.Consult => PendingKind.Consult,
        ValueKind.ToDefine => PendingKind.ToDefine,
        ValueKind.Error => PendingKind.Error,
        _ => PendingKind.None,
    };

    internal static string Text(Value value, int? decimals, QuestionDoc? question = null) => value.Kind switch
    {
        ValueKind.Number => Numbers.Format(decimals is { } d ? Math.Round(value.Number, d, MidpointRounding.AwayFromZero) : value.Number),
        ValueKind.Logical => value.Flag ? "Sim" : "Não",
        ValueKind.Text => OptionLabel(question, value.Text!),
        ValueKind.Item => value.Item!.Code,
        _ => Friendly(value.Describe()),
    };

    internal static string OptionLabel(QuestionDoc? question, string value) => question?.Options?.FirstOrDefault(o => o.Value == value)?.Label ?? value;

    // ---- especificação ----

    private List<SimSpecLine> BuildSpecification(IReadOnlyDictionary<string, InputValue> inputs, Dictionary<string, Value> values, Dictionary<string, SimWhy> why)
    {
        var list = new List<SimSpecLine>();
        foreach (var q in _doc.Questions.Where(q => q.InSpecification))
        {
            var text = inputs.TryGetValue(q.Key, out var input)
                ? input.Kind switch
                {
                    InputKind.Number => Numbers.Format(input.Number),
                    InputKind.Logical => input.Flag ? "Sim" : "Não",
                    _ => OptionLabel(q, input.Text ?? string.Empty),
                }
                : "—";
            list.Add(new SimSpecLine(q.Key, q.Label, text, q.UnitLabel, false, PendingKind.None, null, q.CheckOnQuality && inputs.ContainsKey(q.Key) ? QualityCheckText.Build(q.Label, text, q.UnitLabel) : null));
        }

        foreach (var v in _doc.Variables.Where(v => v.InSpecification))
        {
            if (values.TryGetValue(v.Key, out var value))
            {
                var valueText = Text(value, v.Decimals);
                var kind = KindOf(value);
                list.Add(new SimSpecLine(v.Key, v.Label, valueText, v.UnitLabel, true, kind, why.ContainsKey("calc:" + v.Key) ? "calc:" + v.Key : null,
                    v.CheckOnQuality && kind == PendingKind.None ? QualityCheckText.Build(v.Label, valueText, v.UnitLabel) : null));
            }
        }

        return list;
    }

    private List<SimSuggestion> BuildSuggestions(IReadOnlyDictionary<string, InputValue> inputs, Dictionary<string, Value> values)
    {
        var list = new List<SimSuggestion>();
        foreach (var v in _doc.Variables.Where(v => v.RuleKind == "InformedOrSuggested" && v.RuleParams is not null))
        {
            var ids = new HashSet<Guid>();
            RuleJson.CollectIds(v.RuleParams!.Value, ids);
            var question = _doc.Questions.FirstOrDefault(q => q.Id is { } id && ids.Contains(id));
            if (question is not null && !inputs.ContainsKey(question.Key) && values.TryGetValue(v.Key, out var value) && value.Kind == ValueKind.Number)
            {
                list.Add(new SimSuggestion(question.Key, Numbers.Format(v.Decimals is { } d ? Math.Round(value.Number, d, MidpointRounding.AwayFromZero) : value.Number), question.UnitLabel));
            }
        }

        return list;
    }

    // ---- verificações e pendências ----

    private List<SimCheck> BuildChecks(CalculationResult result, Dictionary<string, SimWhy> why) =>
        result.Checks.Select(c =>
        {
            var doc = _doc.Checks.FirstOrDefault(d => d.Id == c.Id);
            var key = "check:" + c.Id.ToString("D");
            return new SimCheck(c.Id, c.Severity, c.State, doc?.Phrase ?? doc?.Message ?? "Verificação", c.Message, why.ContainsKey(key) ? key : null);
        }).ToList();

    private List<SimPendingNote> BuildPendings(CalculationResult result, Dictionary<string, Value> values, List<SimLine> lines)
    {
        var list = new List<SimPendingNote>();
        if (result.Product is { Pending: not PendingKind.None } p)
        {
            list.Add(new SimPendingNote("product", p.Pending, "Produto", Friendly(p.PendingReason ?? string.Empty), "product", _doc.ProductRule?.Id, "product"));
        }

        foreach (var v in _doc.Variables.Where(v => !v.HasIssues))
        {
            if (values.TryGetValue(v.Key, out var value) && value.IsSpecial)
            {
                list.Add(new SimPendingNote("calculation", KindOf(value), v.Label, Friendly(value.Reason), "variable", v.Id, "calc:" + v.Key));
            }
        }

        foreach (var l in lines.Where(l => l.Pending != PendingKind.None))
        {
            var rule = l.RuleIds.Count > 0 ? l.RuleIds[0] : (Guid?)null;
            list.Add(new SimPendingNote("line", l.Pending, rule is { } id ? RuleTitle(id) : l.Item?.Code ?? "Linha", l.Reason ?? string.Empty, "line", rule, l.WhyIds.Count > 0 ? l.WhyIds[0] : null));
        }

        foreach (var c in result.Checks.Where(c => c.State == CheckState.Pending))
        {
            var doc = _doc.Checks.FirstOrDefault(d => d.Id == c.Id);
            list.Add(new SimPendingNote("check", PendingKind.Error, doc?.Phrase ?? doc?.Message ?? "Verificação", Friendly(c.Message ?? string.Empty), "check", c.Id, "check:" + c.Id.ToString("D")));
        }

        foreach (var v in _doc.Variables.Where(v => v.HasIssues))
        {
            list.Add(new SimPendingNote("rule_error", PendingKind.Error, v.Label, "Regra com erro: " + (FirstIssue(v) ?? "confira a regra"), "variable", v.Id, null));
        }

        if (_doc.ProductRule is { HasIssues: true } pr)
        {
            list.Add(new SimPendingNote("rule_error", PendingKind.Error, "Produto", "Regra com erro: " + (FirstIssue(pr) ?? "confira a regra"), "product", pr.Id, null));
        }

        foreach (var l in _doc.Lines.Where(l => l.HasIssues))
        {
            var reason = FirstIssue(l.Item) ?? FirstIssue(l.Quantity) ?? FirstIssue(l.When) ?? (l.Problems is { Count: > 0 } ? l.Problems[0].Message : null) ?? "confira a regra";
            list.Add(new SimPendingNote("rule_error", PendingKind.Error, l.Item?.Phrase ?? "Regra de material", "Regra com erro: " + reason, "line", l.Id, null));
        }

        foreach (var c in _doc.Checks.Where(c => c.HasIssues))
        {
            list.Add(new SimPendingNote("rule_error", PendingKind.Error, c.Phrase ?? c.Message, "Regra com erro: " + (FirstIssue(c) ?? "confira a regra"), "check", c.Id, null));
        }

        return list;
    }

    private static string? FirstIssue(RuleFields? fields) => fields?.Issues is { Count: > 0 } issues ? issues[0].Message : null;

    // ---- por quê ----

    private string RuleTitle(Guid id)
    {
        var line = _doc.Lines.FirstOrDefault(l => l.Id == id);
        if (line is null)
        {
            return "Regra de material";
        }

        var item = line.Item?.Phrase;
        var quantity = line.Quantity?.Phrase;
        return item is null ? quantity ?? "Regra de material" : quantity is null ? item : $"{item}: {quantity}";
    }

    private Dictionary<string, SimWhy> BuildWhy(CalculationExplanation? explanation)
    {
        var why = new Dictionary<string, SimWhy>(StringComparer.Ordinal);
        if (explanation is null)
        {
            return why;
        }

        foreach (var entry in explanation.Calculations)
        {
            _calcWhy.Add(entry.Key);
        }

        foreach (var entry in explanation.Calculations)
        {
            var variable = _doc.Variables.FirstOrDefault(v => v.Key == entry.Key);
            var title = variable?.Label ?? entry.Key;
            why["calc:" + entry.Key] = new SimWhy("calc:" + entry.Key, title, null, null, [Part(title, variable?.Phrase, entry.Explanation)]);
        }

        if (explanation.Product is { } product)
        {
            why["product"] = new SimWhy("product", "Produto", null, null, [Part("Produto", _doc.ProductRule?.Phrase, product)]);
        }

        foreach (var rule in explanation.Rules)
        {
            var line = _doc.Lines.FirstOrDefault(l => l.Id == rule.RuleId);
            var parts = new List<SimWhyPart>();
            if (rule.Condition is { } condition)
            {
                parts.Add(Part("Quando entra", line?.When?.Phrase, condition));
            }

            if (rule.Item is { } item)
            {
                parts.Add(Part("Qual item", line?.Item?.Phrase, item));
            }

            if (rule.Quantity is { } quantity)
            {
                parts.Add(Part("Quanto", line?.Quantity?.Phrase, quantity));
            }

            if (rule.Scrap is { } scrap)
            {
                parts.Add(Part("Perda (%)", null, scrap));
            }

            var id = "rule:" + rule.RuleId.ToString("D");
            why[id] = new SimWhy(id, RuleTitle(rule.RuleId), rule.Included, rule.Reason is { } reason ? Friendly(reason) : null, parts);
        }

        foreach (var entry in explanation.Checks)
        {
            var check = _doc.Checks.FirstOrDefault(c => c.Id == entry.Id);
            var id = "check:" + entry.Id.ToString("D");
            var title = check?.Phrase ?? check?.Message ?? "Verificação";
            why[id] = new SimWhy(id, title, null, null, [Part(title, check?.Phrase, entry.Explanation)]);
        }

        return why;
    }

    private SimWhyPart Part(string title, string? phrase, FormulaExplanation e) =>
        new(title, phrase, e.Formula, Friendly(e.Result), e.Names.Select(Use).ToList(), e.Lookups.Select(l => new SimLookup(l.Table, l.Column, l.Row, l.Keys)).ToList());

    private SimUse Use(NameUse use)
    {
        _names.TryGetValue(use.Name, out var info);
        var value = info.Question is { Kind: QuestionKind.Option } question ? OptionLabel(question, use.Value) : Friendly(use.Value);
        return new SimUse(use.Name, info.Label ?? use.Name, value, info.Unit, _calcWhy.Contains(use.Name) ? "calc:" + use.Name : null);
    }

    // ---- comparação ----

    private SimComparison BuildComparison(ScenarioComparison comparison) =>
        new(comparison.Status, comparison.Rows.Count, comparison.EqualRows, comparison.DifferentRows, comparison.PendingRows, comparison.UnidentifiedPending,
            comparison.Rows.Select(r =>
            {
                var item = Item(r.ItemId, null);
                return new SimComparisonRow(r.ItemId, item?.Code ?? r.ItemId.ToString("D"), item?.Name ?? "Item não encontrado", item?.IsActive ?? false, r.Expected, r.Calculated, r.Difference, r.Situation);
            }).ToList());
}
