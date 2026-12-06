using BemAqui.Configurator.Domain.RuleKinds;

namespace BemAqui.Configurator.Domain.Registry;

public static partial class RuleAssembler
{
    private const string RoutingWhen = "routing:quando entra";

    private const string RoutingHours = "routing:horas";

    /// <summary>Código do problema de letra com mais de uma regra de roteiro (CFG-06 CA 5).</summary>
    public const string DuplicateRoutingCode = "duplicate_routing_code";

    /// <summary>
    /// Regras de roteiro (CFG-06 CA 1 a 3): "Quando entra" pelos geradores do bloco de condição e "Horas" pelos da quantidade (mesmas regras prontas: "Quantidade
    /// fixa", "Uma por…", "Fixo mais proporcional", "Conta simples" e fórmula livre). Erro em regra nova ou editada recusa a gravação (422); regra que não
    /// mudou e quebrou porque outra parte mudou fica "Com erro". Letra repetida fica "Com erro" em todas as regras dela, menos a primeira.
    /// </summary>
    private static List<RoutingRuleDoc> AssembleRouting(AssemblyInput input, RuleScope scope, ValidationBag bag)
    {
        var doc = input.Definition;
        var previous = input.Previous.RoutingRules.Where(r => r.Id is not null).ToDictionary(r => r.Id!.Value);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<RoutingRuleDoc>(doc.RoutingRules.Count);
        for (var i = 0; i < doc.RoutingRules.Count; i++)
        {
            var rule = doc.RoutingRules[i];
            var path = $"routingRules[{i}]";
            previous.TryGetValue(rule.Id!.Value, out var before);
            var changed = before is null || DefinitionHasher.Canonical(before with { Problems = null }) != DefinitionHasher.Canonical(rule with { Problems = null });
            var when = rule.When is null ? null : Generate(RuleSite.Condition, rule.When, before?.When, path + ".when", scope, bag, changed);
            var hours = rule.Hours is null ? null : Generate(RuleSite.Quantity, rule.Hours, before?.Hours, path + ".hours", scope, bag, changed);
            List<RuleIssueDoc>? problems = null;
            if (!codes.Add(rule.Code))
            {
                problems = [new RuleIssueDoc(DuplicateRoutingCode, $"A etapa {rule.Code} já tem outra regra de roteiro. Deixe uma regra por letra.", "code")];
            }

            result.Add(rule with
            {
                When = when is null ? null : rule.When! with { RuleKindVersion = when.Version, Formula = when.Formula, Phrase = when.Phrase, Issues = when.Issues, ResultType = when.Type.ToString() },
                Hours = hours is null ? null : rule.Hours! with { RuleKindVersion = hours.Version, Formula = hours.Formula, Phrase = hours.Phrase, Issues = hours.Issues, ResultType = hours.Type.ToString() },
                Problems = problems,
            });
        }

        return result;
    }

    private static object RoutingTarget(Engine.FormulaLocation location) =>
        (location.Id, location.Field == "horas" ? RoutingHours : RoutingWhen);
}
