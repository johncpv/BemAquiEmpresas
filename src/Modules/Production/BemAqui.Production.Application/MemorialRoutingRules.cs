using System.Text.Json;
using BemAqui.Configurator.Contracts;

namespace BemAqui.Production.Application;

/// <summary>Etapa que saiu do roteiro pelo memorial (CFG-06 CA 8).</summary>
public sealed record MemorialRoutingRemoved(string Code, string Name);

/// <summary>Etapa cujas horas mudaram em relação ao roteiro (CFG-06 CA 8).</summary>
public sealed record MemorialRoutingHours(string Code, string Name, decimal From, decimal To);

/// <summary>
/// O que o memorial mudou nas etapas da OS (CFG-06 CA 8), gravado na OS em JSON: número e revisão do memorial, o roteiro, as etapas que saíram, as horas que
/// mudaram e os avisos (queda para o roteiro, letra que o roteiro não tem).
/// </summary>
public sealed record MemorialRoutingChanges(
    string Number, int Revision, string? RoutingName, IReadOnlyList<MemorialRoutingRemoved> Removed, IReadOnlyList<MemorialRoutingHours> Changed, IReadOnlyList<string> Warnings);

/// <summary>
/// Aplica às etapas copiadas do roteiro a decisão do Configurador (CFG-06 CA 6, 7 e 10), sem banco: só as etapas que entram, com as horas devolvidas,
/// renumeradas em sequência e com as letras preservadas. A Produção confere de novo o que importa para ela: etapa de qualidade ou que exige aprovação
/// nunca sai, horas fora de 0 a 9.999 ficam com as do roteiro e, se nada sobrar, a OS segue o roteiro inteiro.
/// </summary>
public static class MemorialRoutingRules
{
    public const decimal MaxHours = 9_999m;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>As etapas para passar ao Configurador (letra, horas, qualidade e aprovação).</summary>
    public static List<RoutingStepInput> Inputs(IReadOnlyList<FabricationStepDraft> steps) =>
        [.. steps.Select(s => new RoutingStepInput(s.Code, s.StandardHours, s.IsQualityStep, s.RequiresApproval))];

    public static (List<FabricationStepDraft> Steps, MemorialRoutingChanges Changes) Apply(IReadOnlyList<FabricationStepDraft> steps, ConfiguredRouting routing, string? routingName)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(routing);
        var decisions = new Dictionary<string, RoutingStepDecision>(StringComparer.Ordinal);
        foreach (var decision in routing.Steps)
        {
            decisions.TryAdd(decision.Code, decision);
        }

        var kept = new List<FabricationStepDraft>();
        var removed = new List<MemorialRoutingRemoved>();
        var changed = new List<MemorialRoutingHours>();
        foreach (var step in steps)
        {
            if (!decisions.TryGetValue(step.Code, out var decision))
            {
                kept.Add(step);
                continue;
            }

            if (!decision.Included && !step.IsQualityStep && !step.RequiresApproval)
            {
                removed.Add(new MemorialRoutingRemoved(step.Code, step.Name));
                continue;
            }

            var hours = decision.Hours is >= 0m and <= MaxHours ? decision.Hours : step.StandardHours;
            if (hours != step.StandardHours)
            {
                changed.Add(new MemorialRoutingHours(step.Code, step.Name, step.StandardHours, hours));
            }

            kept.Add(step with { StandardHours = hours });
        }

        var warnings = routing.Warnings.ToList();
        if (kept.Count == 0)
        {
            kept = [.. steps];
            removed.Clear();
            changed.Clear();
            warnings.Add("Nenhuma etapa entraria pelas regras de roteiro; a OS seguiu o roteiro inteiro.");
        }

        foreach (var code in routing.MissingCodes)
        {
            warnings.Add(MissingNotice(routingName, code, routing.ConfiguratorName));
        }

        var renumbered = kept.Select((s, i) => s with { Sequence = i + 1 }).ToList();
        return (renumbered, new MemorialRoutingChanges(routing.Number, routing.Revision, routingName, removed, changed, warnings));
    }

    /// <summary>CA 10: o aviso de letra de regra que o roteiro não tem, para quem edita o configurador.</summary>
    public static string MissingNotice(string? routingName, string code, string configuratorName) =>
        $"O roteiro {routingName ?? "da OS"} não tem a etapa {code}: revise as regras de roteiro do configurador {configuratorName}.";

    public static string Serialize(MemorialRoutingChanges changes) => JsonSerializer.Serialize(changes, Json);

    public static MemorialRoutingChanges? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<MemorialRoutingChanges>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
