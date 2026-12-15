using System.Text.Json;
using System.Text.Json.Serialization;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>
/// Regra de roteiro (CFG-06): um par opcional "Quando entra" (lógico; vazio = sempre) e "Horas" (número; vazio = as horas do roteiro) ligado à
/// <see cref="Code"/> (a letra da etapa, única no roteiro). O Configurador não conhece o roteiro (revisão A-12): guarda só a letra e o nome da etapa
/// como rótulo (<see cref="StepLabel"/>), informado pela tela. <see cref="Id"/> é estável entre revisões (A-2).
/// </summary>
public sealed record RoutingRuleDoc
{
    public Guid? Id { get; init; }

    /// <summary>Letra da etapa (A a Z).</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>Nome da etapa no roteiro de referência, só como rótulo de tela.</summary>
    public string? StepLabel { get; init; }

    /// <summary>"Quando entra"; ausente é "Sempre".</summary>
    public RulePartDoc? When { get; init; }

    /// <summary>"Horas"; ausente é "as horas do roteiro".</summary>
    public RulePartDoc? Hours { get; init; }

    public string? Notes { get; init; }

    /// <summary>Problemas da regra como um todo (letra repetida), escritos pelo servidor.</summary>
    public IReadOnlyList<RuleIssueDoc>? Problems { get; init; }

    [JsonIgnore]
    public bool HasIssues => When?.HasIssues == true || Hours?.HasIssues == true || Problems is { Count: > 0 };

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>
/// O roteiro de referência da aba Roteiro (CFG-06): o id e o nome que a tela escolheu na Engenharia, para abrir a aba de novo com as mesmas etapas.
/// Só apoio de tela: o servidor do Configurador nunca consulta a Engenharia nem usa este id como chave das regras.
/// </summary>
public sealed record RoutingReferenceDoc(Guid? RoutingTemplateId, string? Label)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}
