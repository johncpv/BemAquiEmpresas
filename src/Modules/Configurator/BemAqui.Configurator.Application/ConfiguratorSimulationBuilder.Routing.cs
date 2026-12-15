using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Application;

internal sealed partial class SimulationBuilder
{
    /// <summary>
    /// A seção Roteiro do Simular (CFG-06 CA 4): por regra, entra ou não, as horas (ou "as do roteiro") e o "Por quê?" (a rota do Simular exige
    /// <c>configurator.view</c>). Sem regras de roteiro, nula. O total de horas é da tela, que casa as letras com o roteiro de referência.
    /// </summary>
    public static SimRouting? BuildRouting(DefinitionDoc doc, CalculationOutput output)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(output);
        if (doc.RoutingRules.Count == 0)
        {
            return null;
        }

        var builder = new SimulationBuilder(doc, new Dictionary<Guid, Inventory.Contracts.ItemSummary>());
        foreach (var entry in output.Explanation?.Calculations ?? [])
        {
            builder._calcWhy.Add(entry.Key);
        }

        var outcomes = output.Result.Routing.ToDictionary(o => o.RuleId);
        var explanations = (output.Explanation?.Routing ?? []).ToDictionary(e => e.RuleId);
        var steps = new List<SimRoutingStep>();
        foreach (var rule in doc.RoutingRules.Where(r => r.Id is not null))
        {
            var id = rule.Id!.Value;
            var title = $"Etapa {rule.Code}" + (rule.StepLabel is { } label ? $" · {label}" : string.Empty);
            if (!outcomes.TryGetValue(id, out var outcome))
            {
                // Regra "Com erro" não entra no cálculo: a etapa segue o roteiro.
                steps.Add(new SimRoutingStep(id, rule.Code, rule.StepLabel, null, null, PendingKind.Error, "A regra está com erro; a etapa segue o roteiro.", null));
                continue;
            }

            var parts = new List<SimWhyPart>();
            if (explanations.TryGetValue(id, out var why))
            {
                if (why.Condition is { } condition)
                {
                    parts.Add(builder.Part("Quando entra", rule.When?.Phrase, condition));
                }

                if (why.Hours is { } hours)
                {
                    parts.Add(builder.Part("Horas", rule.Hours?.Phrase, hours));
                }
            }

            var pending = outcome.Included is null ? outcome.ConditionPending : outcome.HoursPending;
            var reason = outcome.Reason is { } text ? Friendly(text) : null;
            var whyId = "routing:" + id.ToString("D");
            steps.Add(new SimRoutingStep(id, rule.Code, rule.StepLabel, outcome.Included, outcome.Hours, pending, reason,
                parts.Count == 0 ? null : new SimWhy(whyId, title, outcome.Included, reason, parts)));
        }

        return new SimRouting(steps, doc.RoutingReference?.Label, doc.RoutingReference?.RoutingTemplateId);
    }
}
