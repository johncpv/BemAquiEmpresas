using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>
/// Problema de uma regra gravada "Com erro" (CFG-02a CA 3): o código estável, a mensagem em português e, quando vem da conferência do motor, o trecho
/// da fórmula (início inclusivo, fim exclusivo). É sempre escrito pelo servidor.
/// </summary>
public sealed record RuleIssueDoc(string Code, string Message, string? Field = null, int? Start = null, int? End = null);

/// <summary>
/// Campos comuns de uma regra pronta ou livre (CFG-02a CA 1): o que a pessoa escolheu (<see cref="RuleKind"/>, <see cref="RuleKindVersion"/> e
/// <see cref="RuleParams"/>) e o que o servidor gerou (<see cref="Formula"/>, <see cref="Phrase"/> e <see cref="Issues"/>). O cliente nunca
/// decide os três últimos: o que vier neles é descartado ao salvar (CA 2).
/// </summary>
public abstract record RuleFields
{
    public string? RuleKind { get; init; }

    public int? RuleKindVersion { get; init; }

    public JsonElement? RuleParams { get; init; }

    /// <summary>A fórmula final em texto (a da fórmula livre é a digitada). <c>null</c> quando a regra ficou "Com erro" sem fórmula.</summary>
    public string? Formula { get; init; }

    /// <summary>A frase da regra ("1 por folha"), gerada na gravação com os rótulos de então.</summary>
    public string? Phrase { get; init; }

    public IReadOnlyList<RuleIssueDoc>? Issues { get; init; }

    /// <summary>Tipo do resultado (<c>Number</c>, <c>Text</c>, <c>Logical</c>, <c>Item</c> ou <c>Any</c>), escrito pelo servidor: a tela filtra os cálculos que servem a cada campo.</summary>
    public string? ResultType { get; init; }

    [JsonIgnore]
    public bool HasIssues => Issues is { Count: > 0 };

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Uma das três partes da regra de material (Qual item, Quanto, Quando entra).</summary>
public sealed record RulePartDoc : RuleFields;

/// <summary>Cálculo nomeado (aba Cálculos). A chave é a que as fórmulas livres usam; o rótulo é o que a tela mostra.</summary>
public sealed record VariableDoc : RuleFields
{
    public Guid? Id { get; init; }

    public string Key { get; init; } = string.Empty;

    public string Label { get; init; } = string.Empty;

    public string? UnitLabel { get; init; }

    /// <summary>Casas decimais ao mostrar (0 a 6); <c>null</c> mostra o número como veio.</summary>
    public int? Decimals { get; init; }

    public bool InSpecification { get; init; }

    /// <summary>"Conferir na Qualidade" (CFG-04c): o cálculo vira item de conferência do checklist da etapa de qualidade (só entra se aparecer na especificação).</summary>
    public bool CheckOnQuality { get; init; }
}

/// <summary>Regra do Produto: qual item acabado o memorial resulta.</summary>
public sealed record ProductRuleDoc : RuleFields
{
    public Guid? Id { get; init; }
}

/// <summary>
/// Regra de material (três blocos). A perda é um número de 0 a 100 (<see cref="ScrapPct"/>) ou uma constante técnica (<see cref="ScrapConstantId"/>), nunca
/// os dois. <see cref="UnitId"/> vazio é a unidade de estoque do item.
/// </summary>
public sealed record LineDoc
{
    public Guid? Id { get; init; }

    public string? GroupName { get; init; }

    public RulePartDoc? Item { get; init; }

    public RulePartDoc? Quantity { get; init; }

    /// <summary>"Quando entra"; ausente é "Sempre".</summary>
    public RulePartDoc? When { get; init; }

    public Guid? UnitId { get; init; }

    public decimal? ScrapPct { get; init; }

    public Guid? ScrapConstantId { get; init; }

    public string? Notes { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }

    [JsonIgnore]
    public bool HasIssues => Item?.HasIssues == true || Quantity?.HasIssues == true || When?.HasIssues == true || Problems is { Count: > 0 };

    /// <summary>Problemas da regra de material como um todo (unidade, perda, grupo), escritos pelo servidor.</summary>
    public IReadOnlyList<RuleIssueDoc>? Problems { get; init; }
}

public sealed record CheckDoc : RuleFields
{
    public Guid? Id { get; init; }

    public CheckSeverity Severity { get; init; } = CheckSeverity.Block;

    public string Message { get; init; } = string.Empty;
}
