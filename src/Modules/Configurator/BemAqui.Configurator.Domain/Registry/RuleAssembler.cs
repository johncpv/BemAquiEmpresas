using System.Text;
using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.RuleKinds;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>O que a montagem das regras precisa: o documento validado, as tabelas depois do salvar, o que já estava gravado e as portas do Estoque (em memória).</summary>
public sealed record AssemblyInput(
    DefinitionDoc Definition,
    IReadOnlyList<TableDoc> Tables,
    DefinitionDoc Previous,
    IRuleItemCatalog Items,
    IUnitConverter Units,
    Func<Guid, bool> UnitExists);

/// <summary>O documento com fórmula, frase e problemas gravados pelo servidor, e os erros da conferência que não pertencem a nenhuma regra.</summary>
public sealed record AssemblyResult(DefinitionDoc Definition, IReadOnlyList<DefinitionIssue> Unassigned);

/// <summary>
/// Monta as regras do documento (CFG-02a CA 1 a 8, 13): chama o gerador de cada regra pronta (CFG-01c) com os campos que a pessoa escolheu, mantém a
/// fórmula livre como texto, ordena os cálculos pelas dependências e roda a conferência estática do motor sobre a definição inteira. Erro em campo de
/// regra nova ou editada recusa a gravação (422); regra que não mudou e quebrou porque outra parte mudou fica "Com erro" (CA 3 e 6). Função pura:
/// sem banco, relógio nem estado.
/// </summary>
public static partial class RuleAssembler
{
    private const string FreeKind = "Free";

    private const string AlwaysKind = "Always";

    private const string FixedItemKind = "FixedItem";

    /// <summary>Erros de forma da regra: nunca viram "Com erro"; a gravação é recusada mesmo na fórmula livre.</summary>
    private static readonly HashSet<string> Structural = new(StringComparer.Ordinal)
    {
        RuleErrorCodes.UnknownRuleKind, RuleErrorCodes.UnknownRuleKindVersion, RuleErrorCodes.RuleKindNotAllowed, RuleErrorCodes.UnknownField,
        RuleErrorCodes.InvalidParams, RuleErrorCodes.InvalidValue, RuleErrorCodes.RequiredField, EngineErrorCodes.LimitExceeded, RuleErrorCodes.GeneratorDefect,
    };

    public static AssemblyResult Assemble(AssemblyInput input, ValidationBag bag)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(bag);
        var doc = input.Definition;
        var itemCode = (Guid id) => input.Items.Find(id)?.Info.Code;
        var baseEngine = DefinitionMapper.ToEngineBase(doc, input.Tables, itemCode);
        var values = new List<ScopeValue>();
        for (var i = 0; i < doc.Questions.Count; i++)
        {
            values.Add(ScopeValue.ForQuestion(doc.Questions[i].Id!.Value, doc.Questions[i].Label, baseEngine.Questions[i]));
        }

        for (var i = 0; i < doc.Constants.Count; i++)
        {
            values.Add(ScopeValue.ForConstant(doc.Constants[i].Id!.Value, doc.Constants[i].Label, baseEngine.Constants[i]));
        }

        var tableDefs = baseEngine.Tables.ToDictionary(t => t.Key, StringComparer.Ordinal);
        var tables = input.Tables.Where(t => t.Id is not null && tableDefs.ContainsKey(t.Key))
            .Select(t => new ScopeTable(t.Id!.Value, t.Name, tableDefs[t.Key])).ToList();

        var variables = AssembleVariables(input, values, tables, bag);
        var scope = new RuleScope(values, tables, input.Items);
        var product = doc.ProductRule is null ? null : AssembleProduct(input, doc.ProductRule, scope, bag);
        var lines = AssembleLines(input, product, scope, bag);
        var checks = AssembleChecks(input, scope, bag);
        var routing = AssembleRouting(input, scope, bag);
        var assembled = doc with { Variables = variables, ProductRule = product, Lines = lines, Checks = checks, RoutingRules = routing };
        return Check(assembled, input.Tables, input.Items, forRelease: false);
    }

    /// <summary>
    /// Conferência estática do motor sobre a definição inteira, com os erros de cada regra gravados nela (CA 3). Os que não são de regra voltam em
    /// <see cref="AssemblyResult.Unassigned"/>. Usada também na liberação, com a regra "item ativo" e perda divergente ligadas.
    /// </summary>
    public static AssemblyResult Check(DefinitionDoc doc, IReadOnlyList<TableDoc> tables, IRuleItemCatalog items, bool forRelease)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var engine = DefinitionMapper.ToEngine(doc, tables, id => items.Find(id)?.Info.Code, includeBroken: true);
        var check = ConfiguratorEngine.Check(engine, new CatalogLookup(items), new CheckOptions(forRelease));
        var found = new Dictionary<object, List<RuleIssueDoc>>();
        var unassigned = new List<DefinitionIssue>();
        foreach (var issue in check.Errors)
        {
            var location = issue.Location;
            object? target = location.Kind switch
            {
                LocationKind.Calculation => doc.Variables.FirstOrDefault(v => v.Key == location.Key),
                LocationKind.ProductRule => doc.ProductRule,
                LocationKind.Check => doc.Checks.FirstOrDefault(c => c.Id == location.Id),
                LocationKind.MaterialRule => LinePart(doc, location),
                LocationKind.RoutingRule => RoutingTarget(location),
                _ => null,
            };
            if (target is null)
            {
                unassigned.Add(issue);
                continue;
            }

            if (!found.TryGetValue(target, out var list))
            {
                found[target] = list = [];
            }

            if (list.Count < 5)
            {
                list.Add(new RuleIssueDoc(issue.Code, issue.Message, location.Field, issue.Start, issue.End));
            }
        }

        foreach (var issue in check.Errors.Where(e => e.RelatedRules.Count > 0))
        {
            foreach (var related in issue.RelatedRules.Skip(1))
            {
                if (!found.TryGetValue((related, "linha"), out var list))
                {
                    found[(related, "linha")] = list = [];
                }

                list.Add(new RuleIssueDoc(issue.Code, issue.Message, "perda"));
            }
        }

        IReadOnlyList<RuleIssueDoc>? For(object? key, IReadOnlyList<RuleIssueDoc>? existing) =>
            key is not null && found.TryGetValue(key, out var added) ? [.. (existing ?? []), .. added.Where(a => existing is null || !existing.Contains(a))] : existing;

        var variables = doc.Variables.Select(v => v with { Issues = For(v, v.Issues) }).ToList();
        var product = doc.ProductRule is null ? null : doc.ProductRule with { Issues = For(doc.ProductRule, doc.ProductRule.Issues) };
        var lines = doc.Lines.Select(l => l with
        {
            Item = l.Item is null ? null : l.Item with { Issues = For((l.Id, "item"), l.Item.Issues) },
            Quantity = l.Quantity is null ? null : l.Quantity with { Issues = For((l.Id, "quantidade"), l.Quantity.Issues) },
            When = l.When is null ? null : l.When with { Issues = For((l.Id, "condição"), l.When.Issues) },
            Problems = For((l.Id, "linha"), l.Problems),
        }).ToList();
        var checks = doc.Checks.Select(c => c with { Issues = For(c, c.Issues) }).ToList();
        var routing = doc.RoutingRules.Select(r => r with
        {
            When = r.When is null ? null : r.When with { Issues = For((r.Id, RoutingWhen), r.When.Issues) },
            Hours = r.Hours is null ? null : r.Hours with { Issues = For((r.Id, RoutingHours), r.Hours.Issues) },
        }).ToList();
        return new AssemblyResult(doc with { Variables = variables, ProductRule = product, Lines = lines, Checks = checks, RoutingRules = routing }, unassigned);
    }

    private static object LinePart(DefinitionDoc doc, FormulaLocation location)
    {
        var field = location.Field switch
        {
            "item" => "item",
            "quantidade" => "quantidade",
            "condição" => "condição",
            _ => "linha",
        };
        return (location.Id, field);
    }

    // ---- cálculos ----

    private static List<VariableDoc> AssembleVariables(AssemblyInput input, List<ScopeValue> values, List<ScopeTable> tables, ValidationBag bag)
    {
        var doc = input.Definition;
        var count = doc.Variables.Count;
        var previous = input.Previous.Variables.Where(v => v.Id is not null).ToDictionary(v => v.Id!.Value);
        var byId = new Dictionary<Guid, int>();
        var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            byId[doc.Variables[i].Id!.Value] = i;
            byKey[doc.Variables[i].Key] = i;
        }

        // A forma vem antes da ordem (tipo, versão e campo desconhecidos recusam a gravação) e só os campos de valor declarados contam como dependência.
        var result = new VariableDoc?[count];
        var finished = new bool[count];
        var deps = new List<int>[count];
        var shapeScope = new RuleScope([], [], input.Items);
        for (var i = 0; i < count; i++)
        {
            deps[i] = [];
            var variable = doc.Variables[i];
            var before = previous.GetValueOrDefault(variable.Id!.Value);
            if (variable.RuleKind == FreeKind)
            {
                deps[i] = DependenciesOf(variable, byKey);
            }

            if (variable.RuleKind is null || variable.RuleParams is not { } parameters)
            {
                continue;
            }

            var version = variable.RuleKindVersion ?? (before is not null && before.RuleKind == variable.RuleKind ? before.RuleKindVersion : null);
            var errors = RuleGeneratorRegistry.Default.CheckShape(RuleSite.Calculation, variable.RuleKind, version, parameters, shapeScope, out var referenced, out _);
            if (errors.Count > 0)
            {
                foreach (var error in errors)
                {
                    bag.Add($"variables[{i}].{error.Field}", error.Message);
                }

                result[i] = variable with { Formula = null, Phrase = null, Issues = null, ResultType = nameof(FormulaType.Any) };
                values.Add(ScopeValue.ForCalculation(variable.Id!.Value, variable.Key, variable.Label, FormulaType.Any));
                finished[i] = true;
                continue;
            }

            if (variable.RuleKind != FreeKind)
            {
                deps[i] = [.. referenced.Where(byId.ContainsKey).Select(id => byId[id]).Distinct()];
            }
        }

        var left = Enumerable.Range(0, count).Where(i => !finished[i]).ToList();
        while (left.Count > 0)
        {
            var ready = left.Where(i => deps[i].All(d => finished[d])).ToList();
            if (ready.Count == 0)
            {
                var cycle = FindCycle(left, deps, finished);
                var path = string.Join(", que usa ", cycle.Select((c, n) => n == 0 ? $"'{doc.Variables[c].Key}' usa '{doc.Variables[cycle[(n + 1) % cycle.Count]].Key}'" : $"'{doc.Variables[cycle[(n + 1) % cycle.Count]].Key}'"));
                var issue = new RuleIssueDoc(EngineErrorCodes.Cycle, "Os cálculos dependem uns dos outros em círculo: " + path + ".", "ruleParams");
                foreach (var c in cycle)
                {
                    result[c] = doc.Variables[c] with { Formula = null, Phrase = null, Issues = [issue], ResultType = nameof(FormulaType.Any) };
                    values.Add(ScopeValue.ForCalculation(doc.Variables[c].Id!.Value, doc.Variables[c].Key, doc.Variables[c].Label, FormulaType.Any));
                    finished[c] = true;
                }

                left.RemoveAll(c => finished[c]);
                continue;
            }

            foreach (var i in ready)
            {
                var variable = doc.Variables[i];
                var scope = new RuleScope(values, tables, input.Items);
                var built = Generate(RuleSite.Calculation, variable, previous.GetValueOrDefault(variable.Id!.Value), $"variables[{i}]", scope, bag);
                result[i] = variable with { RuleKindVersion = built.Version, Formula = built.Formula, Phrase = built.Phrase, Issues = built.Issues, ResultType = built.Type.ToString() };
                values.Add(ScopeValue.ForCalculation(variable.Id!.Value, variable.Key, variable.Label, built.Type));
                finished[i] = true;
            }

            left.RemoveAll(c => finished[c]);
        }

        return [.. result.Select(r => r!)];
    }

    /// <summary>Anda pelas dependências ainda presas até repetir um nó: o trecho repetido é o ciclo (ou o nó que depende de si mesmo).</summary>
    private static List<int> FindCycle(List<int> left, List<int>[] deps, bool[] finished)
    {
        var walk = new List<int>();
        var position = new Dictionary<int, int>();
        var current = left[0];
        while (!position.ContainsKey(current))
        {
            position[current] = walk.Count;
            walk.Add(current);
            var next = deps[current].FirstOrDefault(d => !finished[d], -1);
            if (next < 0)
            {
                return [current];
            }

            current = next;
        }

        return walk.GetRange(position[current], walk.Count - position[current]);
    }

    /// <summary>
    /// De que outros cálculos a fórmula livre depende: os nomes que o texto usa (a regra pronta usa os ids dos campos declarados, em CheckShape). É
    /// só para ordenar a geração; a conferência de verdade é a do motor.
    /// </summary>
    private static List<int> DependenciesOf(VariableDoc variable, Dictionary<string, int> byKey)
    {
        var found = new HashSet<int>();
        if (variable.RuleParams is { } parameters && FreeText(parameters) is { } text && FormulaParser.Parse(text) is { IsSuccess: true, Tree: { } tree })
        {
            foreach (var name in DefinitionChecker.UsedNameList(tree))
            {
                if (byKey.TryGetValue(name, out var index))
                {
                    found.Add(index);
                }
            }
        }

        return [.. found];
    }

    // ---- produto, regras de material e verificações ----

    private static ProductRuleDoc AssembleProduct(AssemblyInput input, ProductRuleDoc product, RuleScope scope, ValidationBag bag)
    {
        var built = Generate(RuleSite.Product, product, input.Previous.ProductRule, "productRule", scope, bag);
        if (!built.Failed && built.Kind == FixedItemKind && !Same(product, input.Previous.ProductRule) && FixedCode(built.Tree) is { } code && input.Items.FindByCode(code) is { } item)
        {
            if (!item.Info.IsActive || item.Kind != RuleItemKind.Finished)
            {
                bag.Add("productRule.ruleParams.item", "O produto precisa ser um item ativo do tipo Produto acabado.");
            }
        }

        return product with { RuleKindVersion = built.Version, Formula = built.Formula, Phrase = built.Phrase, Issues = built.Issues };
    }

    private static List<LineDoc> AssembleLines(AssemblyInput input, ProductRuleDoc? product, RuleScope scope, ValidationBag bag)
    {
        var doc = input.Definition;
        var previous = input.Previous.Lines.Where(l => l.Id is not null).ToDictionary(l => l.Id!.Value);
        var constantsById = doc.Constants.Where(c => c.Id is not null).ToDictionary(c => c.Id!.Value);
        var productCode = product is { RuleKind: FixedItemKind } && product.Formula is not null && FormulaParser.Parse(product.Formula) is { IsSuccess: true, Tree: { } tree } ? FixedCode(tree) : null;
        var result = new List<LineDoc>(doc.Lines.Count);
        for (var i = 0; i < doc.Lines.Count; i++)
        {
            var line = doc.Lines[i];
            var path = $"lines[{i}]";
            previous.TryGetValue(line.Id!.Value, out var before);
            var changed = before is null || Canonical(before) != Canonical(line);
            var item = Generate(RuleSite.Item, line.Item!, before?.Item, path + ".item", scope, bag, changed);
            var quantity = Generate(RuleSite.Quantity, line.Quantity!, before?.Quantity, path + ".quantity", scope, bag, changed);
            var when = line.When is null ? null : Generate(RuleSite.Condition, line.When, before?.When, path + ".when", scope, bag, changed);
            var problems = new List<RuleIssueDoc>();
            void Problem(string field, string code, string message)
            {
                if (changed)
                {
                    bag.Add($"{path}.{field}", message);
                }
                else
                {
                    problems.Add(new RuleIssueDoc(code, message, field));
                }
            }

            string? code = null;
            RuleItem? fixedItem = null;
            if (!item.Failed && item.Kind == FixedItemKind && FixedCode(item.Tree) is { } fixedCode)
            {
                code = fixedCode;
                fixedItem = input.Items.FindByCode(fixedCode);
            }

            if (fixedItem is not null)
            {
                if (!fixedItem.Info.IsActive)
                {
                    Problem("item", RuleErrorCodes.InvalidValue, "O item está inativo no Estoque.");
                }
                else if (fixedItem.Kind == RuleItemKind.Service)
                {
                    Problem("item", RuleErrorCodes.InvalidValue, "A lista de materiais não aceita item do tipo Serviço.");
                }
                else if (productCode is not null && string.Equals(productCode, code, StringComparison.Ordinal))
                {
                    Problem("item", RuleErrorCodes.InvalidValue, "O item da regra de material não pode ser o próprio produto.");
                }
            }

            if (line.UnitId is { } unit)
            {
                if (!input.UnitExists(unit))
                {
                    Problem("unitId", RuleErrorCodes.InvalidValue, "Unidade não encontrada.");
                }
                else if (fixedItem is not null && input.Units.Convert(fixedItem.Info.Id, 1m, unit, fixedItem.Info.StockUnitId) is null)
                {
                    Problem("unitId", EngineErrorCodes.UnitConversionMissing, "Este item não tem conversão para essa unidade. Use a unidade de estoque ou cadastre a conversão.");
                }
            }
            else if (!item.Failed && item.Kind != FixedItemKind)
            {
                Problem("unitId", RuleErrorCodes.RequiredField, "Escolha a unidade da regra: o item muda conforme a regra.");
            }

            if (line.ScrapConstantId is { } constantId && !constantsById.ContainsKey(constantId))
            {
                Problem("scrapConstantId", RuleErrorCodes.UnknownReference, "A constante técnica da perda não existe mais.");
            }

            result.Add(line with
            {
                Item = line.Item! with { RuleKindVersion = item.Version, Formula = item.Formula, Phrase = item.Phrase, Issues = item.Issues },
                Quantity = line.Quantity! with { RuleKindVersion = quantity.Version, Formula = quantity.Formula, Phrase = quantity.Phrase, Issues = quantity.Issues },
                When = when is null ? null : line.When! with { RuleKindVersion = when.Version, Formula = when.Formula, Phrase = when.Phrase, Issues = when.Issues },
                Problems = problems.Count == 0 ? null : problems,
            });
        }

        return result;
    }

    private static List<CheckDoc> AssembleChecks(AssemblyInput input, RuleScope scope, ValidationBag bag)
    {
        var previous = input.Previous.Checks.Where(c => c.Id is not null).ToDictionary(c => c.Id!.Value);
        var result = new List<CheckDoc>(input.Definition.Checks.Count);
        var keys = input.Definition.Questions.Select(q => q.Key).Concat(input.Definition.Constants.Select(c => c.Key)).Concat(input.Definition.Variables.Select(v => v.Key)).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < input.Definition.Checks.Count; i++)
        {
            var check = input.Definition.Checks[i];
            var built = Generate(RuleSite.Check, check, previous.GetValueOrDefault(check.Id!.Value), $"checks[{i}]", scope, bag);
            var issues = built.Issues;
            if (Placeholders.Of(check.Message).FirstOrDefault(n => !keys.Contains(n)) is { } missing)
            {
                issues = [.. issues ?? [], new RuleIssueDoc(RuleErrorCodes.UnknownReference, $"A mensagem cita '{Names.Safe(missing)}', que não é mais uma pergunta, uma constante técnica nem um cálculo deste configurador.", "message")];
            }

            result.Add(check with { RuleKindVersion = built.Version, Formula = built.Formula, Phrase = built.Phrase, Issues = issues });
        }

        return result;
    }

    // ---- geração de uma regra ----

    private sealed record Built(string Kind, int? Version, string? Formula, string? Phrase, FormulaType Type, Node? Tree, IReadOnlyList<RuleIssueDoc>? Issues, bool Failed);

    private static Built Generate(RuleSite site, RuleFields rule, RuleFields? before, string path, RuleScope scope, ValidationBag bag, bool? changedOverride = null)
    {
        var kind = rule.RuleKind!;
        var sameKind = before is not null && before.RuleKind == kind;
        var version = rule.RuleKindVersion ?? (sameKind ? before!.RuleKindVersion : null);
        var changed = changedOverride ?? !Same(rule, before);
        var free = kind == FreeKind;
        var generation = RuleGeneratorRegistry.Default.Generate(site, kind, version, rule.RuleParams!.Value, scope);
        var issues = new List<RuleIssueDoc>();
        foreach (var error in generation.Errors)
        {
            var structural = Structural.Contains(error.Code);
            if (free && !structural)
            {
                continue;
            }

            if (changed || structural)
            {
                bag.Add($"{path}.{error.Field}", error.Message);
            }
            else
            {
                issues.Add(new RuleIssueDoc(error.Code, error.Message, error.Field));
            }
        }

        var typed = free ? FreeText(rule.RuleParams!.Value) : null;
        var formula = free ? typed : generation.Formula;
        var phrase = generation.Phrase ?? (free ? typed : null);
        var failed = !generation.IsSuccess && !(free && formula is not null);
        return new Built(kind, generation.Version > 0 ? generation.Version : version, formula, phrase, generation.IsSuccess ? generation.ResultType : FormulaType.Any, generation.Tree, issues, failed);
    }

    private static string? FreeText(JsonElement parameters) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("formula", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;

    private static string? FixedCode(Node? tree) =>
        tree is CallNode { Function: "ITEM", Arguments: [TextNode text] } ? text.Value : null;

    // ---- o que mudou ----

    private static bool Same(RuleFields now, RuleFields? before) =>
        before is not null && before.RuleKind == now.RuleKind && (now.RuleKindVersion is null || now.RuleKindVersion == before.RuleKindVersion)
        && before.RuleParams is { } a && now.RuleParams is { } b && RuleJson.Canonical(a) == RuleJson.Canonical(b);

    private static string Canonical(LineDoc line)
    {
        var text = new StringBuilder();
        foreach (var part in new[] { line.Item, line.Quantity, line.When })
        {
            text.Append(part?.RuleKind).Append('|').Append(part?.RuleParams is { } p ? RuleJson.Canonical(p) : string.Empty).Append('#');
        }

        return text.Append(line.UnitId).Append('|').Append(line.ScrapPct).Append('|').Append(line.ScrapConstantId).ToString();
    }

    private sealed class CatalogLookup(IRuleItemCatalog catalog) : IItemLookup
    {
        public ItemInfo? Find(string code) => catalog.FindByCode(code)?.Info;
    }
}

/// <summary>JSON dos campos de uma regra: forma canônica (chaves em ordem) para comparar "mudou ou não" e leitura dos ids estáveis citados.</summary>
public static class RuleJson
{
    public static string Canonical(JsonElement element)
    {
        var text = new StringBuilder();
        Write(text, element, 0);
        return text.ToString();
    }

    public static void CollectIds(JsonElement element, HashSet<Guid> ids, int depth = 0)
    {
        if (depth > 40 || ids.Count > 5_000)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                if (Guid.TryParse(element.GetString(), out var id))
                {
                    ids.Add(id);
                }

                break;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectIds(child, ids, depth + 1);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    CollectIds(property.Value, ids, depth + 1);
                }

                break;
        }
    }

    private static void Write(StringBuilder text, JsonElement element, int depth)
    {
        if (depth > 40)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                text.Append('{');
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    text.Append(property.Name.Length).Append(':').Append(property.Name).Append('=');
                    Write(text, property.Value, depth + 1);
                    text.Append(',');
                }

                text.Append('}');
                break;
            case JsonValueKind.Array:
                text.Append('[');
                foreach (var child in element.EnumerateArray())
                {
                    Write(text, child, depth + 1);
                    text.Append(',');
                }

                text.Append(']');
                break;
            case JsonValueKind.Number:
                text.Append(element.TryGetDecimal(out var number) ? Numbers.Format(number) : element.GetRawText());
                break;
            case JsonValueKind.String:
                text.Append('"').Append(element.GetString()!.Length).Append(':').Append(element.GetString()).Append('"');
                break;
            default:
                text.Append(element.GetRawText());
                break;
        }
    }
}
