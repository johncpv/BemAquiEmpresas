using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Quem usa ou é usado: <c>Kind</c> é <c>variable</c>, <c>product</c>, <c>line</c>, <c>check</c> (regras) ou <c>question</c>, <c>constant</c>, <c>table</c> (valores).</summary>
public sealed record UsageRef(string Kind, Guid Id, string Label);

/// <summary>Para cada pergunta, constante técnica, tabela e cálculo: quem o usa. Para cada cálculo, também o que ele usa (chips "usa:", CFG-02a CA 5 e 23).</summary>
public sealed record ValueUsage(Guid Id, IReadOnlyList<UsageRef> Uses, IReadOnlyList<UsageRef> UsedBy);

/// <summary>Aviso por regra de material (CA 12): quantas regras usam o mesmo item fixo e se a perda diverge entre elas.</summary>
public sealed record LineInsight(Guid Id, int ItemRepeats, bool ScrapMismatch);

/// <summary>Posição de um cálculo na ordem em que o motor calcula: <see cref="Level"/> 0 não usa outro cálculo; 1 usa só os de nível 0; e assim por diante (CFG-02d CA 8).</summary>
public sealed record CalculationLevel(Guid Id, int Level);

public sealed record RuleInsights(IReadOnlyList<ValueUsage> Usage, IReadOnlyList<LineInsight> Lines, IReadOnlyList<CalculationLevel>? Order = null);

/// <summary>
/// O grafo de dependências entre cálculos (o mesmo que ordena o cálculo, linguagem §7 item 4): o nível de cada um e a árvore de quem depende de um valor,
/// direto e indireto. Cálculos em ciclo (a revisão não é liberável) ficam no nível do que foi visto antes do fechamento do círculo; nada trava nem repete.
/// </summary>
public static class DependencyGraph
{
    /// <summary>Cálculos na ordem em que o motor calcula (nível, depois a ordem em que aparecem na lista).</summary>
    public static IReadOnlyList<CalculationLevel> Levels(IReadOnlyList<VariableDoc> variables, IReadOnlyList<ValueUsage> usage)
    {
        ArgumentNullException.ThrowIfNull(variables);
        ArgumentNullException.ThrowIfNull(usage);
        var calcIds = variables.Where(v => v.Id is not null).Select(v => v.Id!.Value).ToHashSet();
        var uses = usage.ToDictionary(u => u.Id, u => u.Uses.Where(r => r.Kind == "variable" && calcIds.Contains(r.Id)).Select(r => r.Id).ToList());
        var levels = new Dictionary<Guid, int>();
        var inProgress = new HashSet<Guid>();
        int Resolve(Guid id)
        {
            if (levels.TryGetValue(id, out var known))
            {
                return known;
            }

            if (!inProgress.Add(id))
            {
                return 0;
            }

            var level = 0;
            foreach (var dependency in uses.GetValueOrDefault(id) ?? [])
            {
                level = Math.Max(level, Resolve(dependency) + 1);
            }

            inProgress.Remove(id);
            levels[id] = level;
            return level;
        }

        var order = variables.Where(v => v.Id is not null).Select((v, index) => (Id: v.Id!.Value, Index: index)).ToList();
        foreach (var (id, _) in order)
        {
            Resolve(id);
        }

        return order.OrderBy(o => levels[o.Id]).ThenBy(o => o.Index).Select(o => new CalculationLevel(o.Id, levels[o.Id])).ToList();
    }
}

/// <summary>Calcula, a partir do documento gravado, as dependências entre regras e os avisos de item repetido. Só leitura; nada é gravado.</summary>
public static class RuleInsightsBuilder
{
    public static RuleInsights Build(DefinitionDoc doc, IReadOnlyList<TableDoc> tables)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(tables);
        var byId = new Dictionary<Guid, UsageRef>();
        var byKey = new Dictionary<string, UsageRef>(StringComparer.Ordinal);
        void Register(Guid? id, string key, string kind, string label)
        {
            if (id is { } value)
            {
                var reference = new UsageRef(kind, value, label);
                byId[value] = reference;
                byKey[key] = reference;
            }
        }

        foreach (var q in doc.Questions)
        {
            Register(q.Id, q.Key, "question", q.Label);
        }

        foreach (var c in doc.Constants)
        {
            Register(c.Id, c.Key, "constant", c.Label);
        }

        foreach (var v in doc.Variables)
        {
            Register(v.Id, v.Key, "variable", v.Label);
        }

        var tableKeys = new Dictionary<string, UsageRef>(StringComparer.Ordinal);
        foreach (var t in tables.Where(t => t.Id is not null))
        {
            var reference = new UsageRef("table", t.Id!.Value, t.Name);
            byId[t.Id!.Value] = reference;
            tableKeys[t.Key] = reference;
        }

        var uses = new Dictionary<Guid, List<UsageRef>>();
        var usedBy = new Dictionary<Guid, List<UsageRef>>();
        void Owner(UsageRef owner, IEnumerable<RuleFields?> parts, IEnumerable<Guid?>? extraIds = null, string? message = null)
        {
            var targets = new Dictionary<Guid, UsageRef>();
            foreach (var part in parts)
            {
                if (part?.RuleParams is not { } parameters)
                {
                    continue;
                }

                var ids = new HashSet<Guid>();
                RuleJson.CollectIds(parameters, ids);
                foreach (var id in ids.Where(byId.ContainsKey))
                {
                    targets[id] = byId[id];
                }

                var text = part.RuleKind == "Free" && parameters.TryGetProperty("formula", out var f) && f.ValueKind == System.Text.Json.JsonValueKind.String ? f.GetString() : part.Formula;
                if (text is not null && FormulaParser.Parse(text) is { IsSuccess: true, Tree: { } tree })
                {
                    foreach (var name in DefinitionChecker.UsedNameList(tree))
                    {
                        if (byKey.TryGetValue(name, out var found))
                        {
                            targets[found.Id] = found;
                        }
                    }

                    foreach (var table in TablesOf(tree))
                    {
                        if (tableKeys.TryGetValue(table, out var found))
                        {
                            targets[found.Id] = found;
                        }
                    }
                }
            }

            foreach (var id in (extraIds ?? []).Where(i => i is not null).Select(i => i!.Value).Where(byId.ContainsKey))
            {
                targets[id] = byId[id];
            }

            if (message is not null)
            {
                foreach (var name in Placeholders.Of(message))
                {
                    if (byKey.TryGetValue(name, out var found))
                    {
                        targets[found.Id] = found;
                    }
                }
            }

            targets.Remove(owner.Id);
            foreach (var target in targets.Values)
            {
                if (!usedBy.TryGetValue(target.Id, out var list))
                {
                    usedBy[target.Id] = list = [];
                }

                list.Add(owner);
                if (owner.Kind == "variable")
                {
                    if (!uses.TryGetValue(owner.Id, out var mine))
                    {
                        uses[owner.Id] = mine = [];
                    }

                    mine.Add(target);
                }
            }
        }

        foreach (var v in doc.Variables.Where(v => v.Id is not null))
        {
            Owner(new UsageRef("variable", v.Id!.Value, v.Label), [v]);
        }

        if (doc.ProductRule is { Id: { } productId } product)
        {
            Owner(new UsageRef("product", productId, "Produto deste configurador"), [product]);
        }

        foreach (var l in doc.Lines.Where(l => l.Id is not null))
        {
            Owner(new UsageRef("line", l.Id!.Value, l.Item?.Phrase ?? "Regra de material"), [l.Item, l.Quantity, l.When], [l.ScrapConstantId]);
        }

        foreach (var c in doc.Checks.Where(c => c.Id is not null))
        {
            Owner(new UsageRef("check", c.Id!.Value, c.Message), [c], message: c.Message);
        }

        var usage = byId.Values.Select(r => new ValueUsage(r.Id, uses.GetValueOrDefault(r.Id) ?? [], usedBy.GetValueOrDefault(r.Id) ?? []))
            .Where(u => u.Uses.Count > 0 || u.UsedBy.Count > 0 || doc.Variables.Any(v => v.Id == u.Id)).ToList();
        return new RuleInsights(usage, LineInsights(doc), DependencyGraph.Levels(doc.Variables, usage));
    }

    private static List<LineInsight> LineInsights(DefinitionDoc doc)
    {
        var codes = new Dictionary<Guid, string>();
        foreach (var line in doc.Lines.Where(l => l.Id is not null && l.Item?.Formula is not null))
        {
            if (FormulaParser.Parse(line.Item!.Formula!) is { IsSuccess: true, Tree: CallNode { Function: "ITEM", Arguments: [TextNode text] } })
            {
                codes[line.Id!.Value] = text.Value;
            }
        }

        var groups = codes.GroupBy(c => c.Value, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToList(), StringComparer.Ordinal);
        var result = new List<LineInsight>();
        foreach (var (id, code) in codes)
        {
            var same = groups[code];
            if (same.Count < 2)
            {
                continue;
            }

            var scraps = same.Select(s => doc.Lines.First(l => l.Id == s)).Select(l => l.ScrapConstantId is null ? l.ScrapPct ?? 0m : (decimal?)null).Where(s => s is not null).Distinct().Count();
            result.Add(new LineInsight(id, same.Count, scraps > 1));
        }

        return result;
    }

    /// <summary>Chaves das tabelas lidas por <c>BUSCAR</c> e <c>BUSCAR_FAIXA</c> (o primeiro argumento).</summary>
    internal static IEnumerable<string> TablesOf(Node tree)
    {
        var stack = new Stack<Node>();
        stack.Push(tree);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is CallNode { Function: "BUSCAR" or "BUSCAR_FAIXA", Arguments: [NameNode table, ..] })
            {
                yield return table.Name;
            }

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }
    }
}
