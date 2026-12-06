using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Etapa passada pela Produção (CFG-06 CA 6).</summary>
public sealed record PlannerStep(string Code, decimal StandardHours, bool IsQualityStep, bool RequiresApproval);

/// <summary>Decisão por letra: entra ou não e as horas.</summary>
public sealed record PlannedStep(string Code, bool Included, decimal Hours);

/// <summary>O roteiro ajustado: as decisões na ordem das etapas, as letras das regras que o roteiro não tem e os avisos.</summary>
public sealed record RoutingPlan(IReadOnlyList<PlannedStep> Steps, IReadOnlyList<string> MissingCodes, IReadOnlyList<string> Warnings)
{
    /// <summary>Alguma etapa saiu ou mudou de horas.</summary>
    public bool Changes(IReadOnlyList<PlannerStep> steps) =>
        Steps.Count == steps.Count && Steps.Zip(steps).Any(p => !p.First.Included || p.First.Hours != p.Second.StandardHours);
}

/// <summary>
/// Aplica o resultado das regras de roteiro às etapas passadas pela Produção (CFG-06 CA 6, 7, 10 e 12). Função pura: sem banco nem relógio. Proteções:
/// etapa de qualidade e etapa que exige aprovação nunca saem; "Quando entra" sem valor mantém a etapa; horas sem valor, negativas ou acima de
/// <see cref="EngineLimits.MaxRoutingHours"/> ficam com as do roteiro; se nenhuma etapa entrar, a OS segue o roteiro inteiro. Toda queda vira aviso.
/// Letra de regra que não está nas etapas é ignorada (e listada em <see cref="RoutingPlan.MissingCodes"/>).
/// </summary>
public static class RoutingPlanner
{
    public static RoutingPlan Plan(IReadOnlyList<RoutingOutcome> outcomes, IReadOnlyList<PlannerStep> steps)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        ArgumentNullException.ThrowIfNull(steps);
        var byCode = new Dictionary<string, RoutingOutcome>(StringComparer.Ordinal);
        foreach (var outcome in outcomes)
        {
            byCode.TryAdd(outcome.Code, outcome);
        }

        var codes = steps.Select(s => s.Code).ToHashSet(StringComparer.Ordinal);
        var missing = byCode.Keys.Where(c => !codes.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        var warnings = new List<string>();
        var planned = new List<PlannedStep>(steps.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            // Letra repetida nas etapas (não acontece no roteiro da Engenharia): só a primeira recebe a regra.
            if (!seen.Add(step.Code) || !byCode.TryGetValue(step.Code, out var outcome))
            {
                planned.Add(new PlannedStep(step.Code, true, step.StandardHours));
                continue;
            }

            var included = true;
            if (outcome.Included is null)
            {
                warnings.Add($"Etapa {step.Code}: \"Quando entra\" ficou {Pending(outcome.ConditionPending)}; a etapa ficou no roteiro.");
            }
            else if (outcome.Included == false)
            {
                if (step.IsQualityStep || step.RequiresApproval)
                {
                    warnings.Add($"Etapa {step.Code}: {(step.IsQualityStep ? "é de qualidade" : "exige aprovação")} e não sai do roteiro, mesmo com a regra \"Quando entra\" falsa.");
                }
                else
                {
                    included = false;
                }
            }

            var hours = step.StandardHours;
            if (included && outcome.HoursPending != PendingKind.None)
            {
                warnings.Add($"Etapa {step.Code}: as horas ficaram {Pending(outcome.HoursPending)}; valem as do roteiro.");
            }
            else if (included && outcome.Hours is { } calculated)
            {
                if (calculated < 0m)
                {
                    warnings.Add($"Etapa {step.Code}: as horas deram negativas; valem as do roteiro.");
                }
                else if (calculated > EngineLimits.MaxRoutingHours)
                {
                    warnings.Add($"Etapa {step.Code}: as horas passaram de {Numbers.Format(EngineLimits.MaxRoutingHours)}; valem as do roteiro.");
                }
                else
                {
                    hours = calculated;
                }
            }

            planned.Add(new PlannedStep(step.Code, included, hours));
        }

        if (planned.Count > 0 && planned.All(p => !p.Included))
        {
            warnings.Add("Nenhuma etapa entraria pelas regras de roteiro; a OS seguiu o roteiro inteiro.");
            planned = [.. steps.Select(s => new PlannedStep(s.Code, true, s.StandardHours))];
        }

        return new RoutingPlan(planned, missing, warnings);
    }

    private static string Pending(PendingKind kind) => kind switch
    {
        PendingKind.Consult => "\"Fora das regras\"",
        PendingKind.ToDefine => "com \"Valor não cadastrado\"",
        _ => "com erro de cálculo",
    };
}
