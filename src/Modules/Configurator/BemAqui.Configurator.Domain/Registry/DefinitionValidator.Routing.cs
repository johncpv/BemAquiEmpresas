using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

public static partial class DefinitionValidator
{
    /// <summary>
    /// Forma das regras de roteiro (CFG-06 CA 1 a 3): no máximo 26, letra de A a Z, rótulo da etapa, ids estáveis (A-2) e as duas partes opcionais, com
    /// pelo menos uma preenchida. Letra repetida não recusa a gravação: a regra fica "Com erro" e a liberação a recusa (CA 5). Fórmula, frase e problemas
    /// do cliente são descartados; quem gera é o <see cref="RuleAssembler"/>.
    /// </summary>
    internal static List<RoutingRuleDoc> RoutingRules(IReadOnlyList<RoutingRuleDoc> input, ValidationContext context, ValidationBag bag)
    {
        var result = new List<RoutingRuleDoc>(input.Count);
        if (input.Count > EngineLimits.MaxRoutingRules)
        {
            bag.Add("routingRules", $"O configurador tem no máximo {EngineLimits.MaxRoutingRules} regras de roteiro, uma por letra de etapa.");
            return result;
        }

        var known = context.Existing.RoutingRules.Where(r => r.Id is not null).Select(r => r.Id!.Value).ToHashSet();
        var seen = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var rule = input[i];
            var path = $"routingRules[{i}]";
            if (rule is null)
            {
                bag.Add(path, "Regra de roteiro vazia.");
                continue;
            }

            Unknown(bag, path, rule.Extra);
            var id = ResolveId(bag, path, rule.Id, known, seen, context.NewId);
            var code = (rule.Code ?? string.Empty).Trim().ToUpperInvariant();
            if (!IsStepCode(code))
            {
                bag.Add(path + ".code", "Informe a letra da etapa, de A a Z.");
            }

            var label = TextInput.Read(bag, path + ".stepLabel", rule.StepLabel, RegistryLimits.LabelMax, false, "o nome da etapa");
            var notes = TextInput.Read(bag, path + ".notes", rule.Notes, NotesMax, false, "a observação");
            if (rule.When is null && rule.Hours is null)
            {
                bag.Add(path, "Preencha \"Quando entra\" ou \"Horas\". Sem nenhum dos dois a etapa já segue o roteiro.");
            }

            result.Add(new RoutingRuleDoc
            {
                Id = id, Code = code, StepLabel = label, Notes = notes,
                When = Part(bag, path + ".when", rule.When, false),
                Hours = Part(bag, path + ".hours", rule.Hours, false),
            });
        }

        return result;
    }

    /// <summary>O roteiro de referência (só apoio de tela): id opcional e o nome, como texto.</summary>
    internal static RoutingReferenceDoc? RoutingReference(RoutingReferenceDoc? input, ValidationBag bag)
    {
        if (input is null)
        {
            return null;
        }

        Unknown(bag, "routingReference", input.Extra);
        var label = TextInput.Read(bag, "routingReference.label", input.Label, RegistryLimits.NameMax, false, "o nome do roteiro");
        var id = input.RoutingTemplateId == Guid.Empty ? null : input.RoutingTemplateId;
        return id is null && label is null ? null : new RoutingReferenceDoc(id, label);
    }

    /// <summary>Letra da etapa: uma letra de A a Z (a mesma regra do roteiro da Engenharia).</summary>
    public static bool IsStepCode(string? code) => code is { Length: 1 } && code[0] is >= 'A' and <= 'Z';
}
