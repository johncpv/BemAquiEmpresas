using System.Text;
using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Uma fórmula livre (ou mensagem de verificação) reescrita pela troca de chave: onde está e o texto de antes e de depois (CFG-02d CA 9).</summary>
public sealed record RewrittenFormula(string Where, string Before, string After);

/// <summary>
/// Troca de chave de um valor (pergunta, constante técnica ou cálculo) no rascunho da revisão 0 (CFG-02d CA 9). As regras prontas apontam pelo id e não
/// precisam de nada; só a fórmula livre cita a chave em texto. A reescrita é feita sobre a árvore analisada (só os nomes de valor, pelas posições), nunca
/// por troca de texto: <c>area</c> não mexe em <c>area_util</c>, nem em tabela ou coluna de <c>BUSCAR</c>.
/// </summary>
public static class FormulaRenamer
{
    private const string FreeKind = "Free";

    /// <summary>As chaves que mudaram, casando pelo id estável: chave antiga para a nova. Chave nova que coincide com outra antiga não entra (troca cruzada é ambígua).</summary>
    public static IReadOnlyDictionary<string, string> Plan(DefinitionDoc before, DefinitionDoc after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var plan = new Dictionary<string, string>(StringComparer.Ordinal);
        void Pair(IEnumerable<(Guid? Id, string Key)> old, IEnumerable<(Guid? Id, string Key)> now)
        {
            var oldById = old.Where(o => o.Id is not null).GroupBy(o => o.Id!.Value).ToDictionary(g => g.Key, g => g.First().Key);
            foreach (var (id, key) in now.Where(n => n.Id is not null).Select(n => (n.Id!.Value, n.Key)))
            {
                if (oldById.TryGetValue(id, out var was) && !string.Equals(was, key, StringComparison.Ordinal) && !string.IsNullOrEmpty(key))
                {
                    plan[was] = key;
                }
            }
        }

        Pair(before.Questions.Select(q => (q.Id, q.Key)), after.Questions.Select(q => (q.Id, q.Key)));
        Pair(before.Constants.Select(c => (c.Id, c.Key)), after.Constants.Select(c => (c.Id, c.Key)));
        Pair(before.Variables.Select(v => (v.Id, v.Key)), after.Variables.Select(v => (v.Id, v.Key)));
        return plan.Where(p => !plan.Values.Contains(p.Key, StringComparer.Ordinal)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
    }

    /// <summary>O texto com as chaves trocadas, ou <c>null</c> quando nada muda (ou a fórmula não tem análise). Só nomes de valor são trocados.</summary>
    public static string? Rewrite(string? text, IReadOnlyDictionary<string, string> renames)
    {
        ArgumentNullException.ThrowIfNull(renames);
        if (text is null || renames.Count == 0 || FormulaParser.Parse(text) is not { IsSuccess: true, Tree: { } tree })
        {
            return null;
        }

        var spans = new List<(int Start, int End, string Name)>();
        var stack = new Stack<Node>();
        stack.Push(tree);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is NameNode name)
            {
                if (renames.TryGetValue(name.Name, out var replacement))
                {
                    spans.Add((name.Start, name.End, replacement));
                }

                continue;
            }

            var skip = node is CallNode { Function: "BUSCAR" or "BUSCAR_FAIXA" } ? 2 : 0;
            for (var i = node.Children.Count - 1; i >= skip; i--)
            {
                stack.Push(node.Children[i]);
            }
        }

        if (spans.Count == 0)
        {
            return null;
        }

        var result = new StringBuilder(text);
        foreach (var (start, end, replacement) in spans.OrderByDescending(s => s.Start))
        {
            if (start < 0 || end > text.Length || start >= end)
            {
                return null;
            }

            result.Remove(start, end - start).Insert(start, replacement);
        }

        return result.ToString();
    }

    /// <summary>A mensagem de verificação com os <c>{chave}</c> trocados, ou <c>null</c> quando nada muda.</summary>
    public static string? RewriteMessage(string? message, IReadOnlyDictionary<string, string> renames)
    {
        ArgumentNullException.ThrowIfNull(renames);
        if (string.IsNullOrEmpty(message) || renames.Count == 0)
        {
            return null;
        }

        var changed = false;
        var result = new StringBuilder();
        var start = -1;
        for (var i = 0; i < message.Length; i++)
        {
            var c = message[i];
            if (c == '{')
            {
                if (start >= 0)
                {
                    result.Append(message, start, i - start);
                }

                start = i;
                continue;
            }

            if (c == '}' && start >= 0)
            {
                var name = message[(start + 1)..i];
                if (renames.TryGetValue(name, out var replacement))
                {
                    result.Append('{').Append(replacement).Append('}');
                    changed = true;
                }
                else
                {
                    result.Append(message, start, i - start + 1);
                }

                start = -1;
                continue;
            }

            if (start < 0)
            {
                result.Append(c);
            }
        }

        if (start >= 0)
        {
            result.Append(message, start, message.Length - start);
        }

        return changed ? result.ToString() : null;
    }

    /// <summary>Reescreve as fórmulas livres e as mensagens da definição; devolve a definição nova e a lista do antes e do depois (a prévia).</summary>
    public static (DefinitionDoc Definition, IReadOnlyList<RewrittenFormula> Rewritten) Apply(DefinitionDoc definition, IReadOnlyDictionary<string, string> renames)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(renames);
        var rewritten = new List<RewrittenFormula>();
        (JsonElement Params, string After)? Change(RuleFields part, string where)
        {
            if (part.RuleKind != FreeKind || part.RuleParams is not { ValueKind: JsonValueKind.Object } parameters || !parameters.TryGetProperty("formula", out var formula)
                || formula.ValueKind != JsonValueKind.String || Rewrite(formula.GetString(), renames) is not { } after)
            {
                return null;
            }

            rewritten.Add(new RewrittenFormula(where, formula.GetString()!, after));
            return (WithFormula(parameters, after), after);
        }

        RulePartDoc? Part(RulePartDoc? part, string where) =>
            part is not null && Change(part, where) is { } change ? part with { RuleParams = change.Params, Formula = part.Formula is null ? null : change.After } : part;

        var variables = definition.Variables.Select(v => Change(v, $"Cálculo {Name(v.Label, v.Key)}") is { } change ? v with { RuleParams = change.Params, Formula = v.Formula is null ? null : change.After } : v).ToList();
        var product = definition.ProductRule is { } p && Change(p, "Regra do Produto") is { } pc ? p with { RuleParams = pc.Params, Formula = p.Formula is null ? null : pc.After } : definition.ProductRule;
        var lines = new List<LineDoc>();
        foreach (var line in definition.Lines)
        {
            var phrase = line.Item?.Phrase ?? "regra de material";
            lines.Add(line with
            {
                Item = Part(line.Item, $"Regra de material ({phrase}), Qual item"),
                Quantity = Part(line.Quantity, $"Regra de material ({phrase}), Quanto"),
                When = Part(line.When, $"Regra de material ({phrase}), Quando entra"),
            });
        }

        var checks = new List<CheckDoc>();
        foreach (var check in definition.Checks)
        {
            var next = Change(check, $"Verificação \"{check.Message}\"") is { } change ? check with { RuleParams = change.Params, Formula = check.Formula is null ? null : change.After } : check;
            if (RewriteMessage(next.Message, renames) is { } message)
            {
                rewritten.Add(new RewrittenFormula($"Mensagem da verificação \"{check.Message}\"", next.Message, message));
                next = next with { Message = message };
            }

            checks.Add(next);
        }

        return (definition with { Variables = variables, ProductRule = product, Lines = lines, Checks = checks }, rewritten);
    }

    private static string Name(string label, string key) => string.IsNullOrWhiteSpace(label) ? key : label;

    private static JsonElement WithFormula(JsonElement parameters, string formula)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in parameters.EnumerateObject())
            {
                if (property.NameEquals("formula"))
                {
                    writer.WriteString("formula", formula);
                }
                else
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }
}
