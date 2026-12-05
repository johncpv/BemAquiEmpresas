using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Cálculos, regra do Produto, regras de material e verificações já na forma do documento: ids atribuídos, textos limpos e campos do servidor zerados.</summary>
public sealed record RuleShapes(IReadOnlyList<VariableDoc> Variables, ProductRuleDoc? ProductRule, IReadOnlyList<LineDoc> Lines, IReadOnlyList<CheckDoc> Checks);

public static partial class DefinitionValidator
{
    public const int NotesMax = 200;

    public const int KindMax = 40;

    public const decimal ScrapMax = 100m;

    public const int ScrapDecimals = 4;

    public const int DecimalsMax = 6;

    /// <summary>
    /// Forma das partes de regras (CFG-02a CA 1, 8, 11 e 13): ids estáveis atribuídos aqui, limites, textos, gravidade e <c>{chave}</c> da mensagem. O
    /// que o servidor escreve (fórmula, frase, problemas) é descartado: a geração é de <see cref="RuleAssembler"/>. Nada aqui consulta o Estoque.
    /// </summary>
    internal static RuleShapes Rules(DefinitionDoc input, ValidationContext context, ValidationBag bag, HashSet<string> keys)
    {
        var variables = Variables(input.Variables ?? [], context, bag, keys);
        var product = input.ProductRule is null ? null : ProductRule(input.ProductRule, context, bag);
        var lines = Lines(input.Lines ?? [], context, bag);
        var checks = Checks(input.Checks ?? [], context, bag, keys);
        return new RuleShapes(variables, product, lines, checks);
    }

    private static List<VariableDoc> Variables(IReadOnlyList<VariableDoc> input, ValidationContext context, ValidationBag bag, HashSet<string> keys)
    {
        var result = new List<VariableDoc>(input.Count);
        if (input.Count > EngineLimits.MaxCalculations)
        {
            bag.Add("variables", $"O configurador tem no máximo {EngineLimits.MaxCalculations} cálculos.");
            return result;
        }

        var known = context.Existing.Variables.Where(v => v.Id is not null).Select(v => v.Id!.Value).ToHashSet();
        var reference = context.Reference?.Variables.Where(v => v.Id is not null).ToDictionary(v => v.Id!.Value);
        var seen = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var v = input[i];
            var path = $"variables[{i}]";
            if (v is null)
            {
                bag.Add(path, "Cálculo vazio.");
                continue;
            }

            Unknown(bag, path, v.Extra);
            var id = ResolveId(bag, path, v.Id, known, seen, context.NewId);
            var key = Key(bag, path + ".key", v.Key, keys);
            var label = TextInput.Read(bag, path + ".label", v.Label, RegistryLimits.LabelMax, true, "o rótulo");
            var unit = TextInput.Read(bag, path + ".unitLabel", v.UnitLabel, RegistryLimits.UnitMax, false, "a unidade");
            if (v.Id is { } sent && reference is not null && reference.TryGetValue(sent, out var original) && key is not null && !string.Equals(key, original.Key, StringComparison.Ordinal))
            {
                bag.Add(path + ".key", LockedKeyMessage, locked: true);
            }

            if (v.Decimals is { } decimals && decimals is < 0 or > DecimalsMax)
            {
                bag.Add(path + ".decimals", $"As casas decimais vão de 0 a {DecimalsMax}.");
            }

            var rule = Rule(bag, path, v);
            result.Add(new VariableDoc
            {
                Id = id, Key = key ?? v.Key ?? string.Empty, Label = label ?? string.Empty, UnitLabel = unit, Decimals = v.Decimals, InSpecification = v.InSpecification, CheckOnQuality = v.CheckOnQuality,
                RuleKind = rule.Kind, RuleKindVersion = rule.Version, RuleParams = rule.Params,
            });
        }

        return result;
    }

    private static ProductRuleDoc ProductRule(ProductRuleDoc input, ValidationContext context, ValidationBag bag)
    {
        Unknown(bag, "productRule", input.Extra);
        var known = context.Existing.ProductRule?.Id is { } existing ? new HashSet<Guid> { existing } : [];
        var id = ResolveId(bag, "productRule", input.Id, known, [], context.NewId);
        var rule = Rule(bag, "productRule", input);
        return new ProductRuleDoc { Id = id, RuleKind = rule.Kind, RuleKindVersion = rule.Version, RuleParams = rule.Params };
    }

    private static List<LineDoc> Lines(IReadOnlyList<LineDoc> input, ValidationContext context, ValidationBag bag)
    {
        var result = new List<LineDoc>(input.Count);
        if (input.Count > EngineLimits.MaxMaterialRules)
        {
            bag.Add("lines", $"O configurador tem no máximo {EngineLimits.MaxMaterialRules} regras de material.");
            return result;
        }

        var known = context.Existing.Lines.Where(l => l.Id is not null).Select(l => l.Id!.Value).ToHashSet();
        var seen = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var line = input[i];
            var path = $"lines[{i}]";
            if (line is null)
            {
                bag.Add(path, "Regra de material vazia.");
                continue;
            }

            Unknown(bag, path, line.Extra);
            var id = ResolveId(bag, path, line.Id, known, seen, context.NewId);
            var group = TextInput.Read(bag, path + ".groupName", line.GroupName, RegistryLimits.GroupMax, false, "o grupo");
            if (group is not null && group.Contains('|', StringComparison.Ordinal))
            {
                bag.Add(path + ".groupName", "O grupo não pode conter a barra vertical.");
            }

            var notes = TextInput.Read(bag, path + ".notes", line.Notes, NotesMax, false, "a observação");
            decimal? scrap = null;
            if (line.ScrapPct is { } pct)
            {
                if (pct is < 0 or > ScrapMax || Math.Round(pct, ScrapDecimals) != pct)
                {
                    bag.Add(path + ".scrapPct", "A perda vai de 0 a 100, com até 4 casas decimais.");
                }
                else
                {
                    scrap = Numbers.Normalize(pct);
                }
            }

            if (line.ScrapPct is not null && line.ScrapConstantId is not null)
            {
                bag.Add(path + ".scrapPct", "Informe a perda em número ou escolha uma constante técnica, não os dois.");
            }

            result.Add(new LineDoc
            {
                Id = id, GroupName = group, UnitId = line.UnitId == Guid.Empty ? null : line.UnitId, ScrapPct = scrap, ScrapConstantId = line.ScrapConstantId, Notes = notes,
                Item = Part(bag, path + ".item", line.Item, true),
                Quantity = Part(bag, path + ".quantity", line.Quantity, true),
                When = Part(bag, path + ".when", line.When, false),
            });
        }

        return result;
    }

    private static List<CheckDoc> Checks(IReadOnlyList<CheckDoc> input, ValidationContext context, ValidationBag bag, HashSet<string> keys)
    {
        var result = new List<CheckDoc>(input.Count);
        if (input.Count > EngineLimits.MaxChecks)
        {
            bag.Add("checks", $"O configurador tem no máximo {EngineLimits.MaxChecks} verificações.");
            return result;
        }

        var known = context.Existing.Checks.Where(c => c.Id is not null).Select(c => c.Id!.Value).ToHashSet();
        var seen = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var check = input[i];
            var path = $"checks[{i}]";
            if (check is null)
            {
                bag.Add(path, "Verificação vazia.");
                continue;
            }

            Unknown(bag, path, check.Extra);
            var id = ResolveId(bag, path, check.Id, known, seen, context.NewId);
            if (!Enum.IsDefined(check.Severity))
            {
                bag.Add(path + ".severity", "Escolha se a verificação bloqueia ou alerta.");
            }

            var message = TextInput.Read(bag, path + ".message", check.Message, RegistryLimits.HelpMax, true, "a mensagem");
            // Mensagem que o servidor já tinha e que perdeu o nome citado (cálculo, pergunta ou constante excluída) não recusa a gravação: a verificação fica "Com erro".
            var unchanged = !context.IsImport && id is { } checkId && context.Existing.Checks.Any(c => c.Id == checkId && string.Equals(c.Message, message, StringComparison.Ordinal));
            if (message is not null && !unchanged)
            {
                foreach (var name in Placeholders.Of(message))
                {
                    if (!keys.Contains(name))
                    {
                        bag.Add(path + ".message", $"O nome '{Names.Safe(name)}' entre chaves não é uma pergunta, uma constante técnica nem um cálculo deste configurador.");
                        break;
                    }
                }
            }

            var rule = Rule(bag, path, check);
            result.Add(new CheckDoc { Id = id, Severity = check.Severity, Message = message ?? string.Empty, RuleKind = rule.Kind, RuleKindVersion = rule.Version, RuleParams = rule.Params });
        }

        return result;
    }

    private static RulePartDoc? Part(ValidationBag bag, string path, RulePartDoc? input, bool required)
    {
        if (input is null)
        {
            if (required)
            {
                bag.Add(path, "Escolha a regra.");
            }

            return null;
        }

        Unknown(bag, path, input.Extra);
        var rule = Rule(bag, path, input);
        return new RulePartDoc { RuleKind = rule.Kind, RuleKindVersion = rule.Version, RuleParams = rule.Params };
    }

    private sealed record Clean(string? Kind, int? Version, JsonElement? Params);

    /// <summary>Tipo, versão e campos da regra: só o que a pessoa escolheu. Fórmula, frase e problemas do cliente são descartados (CA 2).</summary>
    private static Clean Rule(ValidationBag bag, string path, RuleFields fields)
    {
        string? kind = null;
        if (string.IsNullOrWhiteSpace(fields.RuleKind) || fields.RuleKind.Length > KindMax)
        {
            bag.Add(path + ".ruleKind", "Escolha o tipo da regra.");
        }
        else
        {
            kind = fields.RuleKind;
        }

        int? version = null;
        if (fields.RuleKindVersion is { } v)
        {
            if (v < 1)
            {
                bag.Add(path + ".ruleKindVersion", "A versão do tipo de regra é um número a partir de 1.");
            }
            else
            {
                version = v;
            }
        }

        JsonElement? parameters = null;
        if (fields.RuleParams is { ValueKind: JsonValueKind.Object } p)
        {
            parameters = p.Clone();
        }
        else
        {
            bag.Add(path + ".ruleParams", "Preencha os campos da regra.");
        }

        return new Clean(kind, version, parameters);
    }
}
