using System.Text.Json;
using BemAqui.Commercial.Domain;

namespace BemAqui.Commercial.Application;

// CFG-03b: "Configurar" no item do orçamento. Nada aqui leva explicação do cálculo, cálculos intermediários nem constantes técnicas (S-1); a lista de
// materiais, o custo e a margem só saem para quem tem quotes.view_cost (S-2).

/// <summary>O configurador que pode orçar (ativo e com revisão liberada).</summary>
public sealed record QuoteConfiguratorOption(Guid Id, string Code, string Name);

public sealed record QuoteConfigOption(string Value, string Label);

/// <summary>Pergunta do passo 1. <c>AnsweredByEngineering</c> = pergunta da visita técnica (recolhida, valor inicial "Estimado").</summary>
public sealed record QuoteConfigQuestion(
    string Key, string Label, string Kind, string? Unit, bool Required, decimal? Min, decimal? Max, IReadOnlyList<QuoteConfigOption> Options, string? DefaultValue,
    string? Group, bool AnsweredByEngineering, string? HelpText);

public sealed record QuoteConfiguratorForm(Guid Id, string Code, string Name, int Revision, IReadOnlyList<QuoteConfigQuestion> Questions);

/// <summary>Calcular (passo 2) ou prévia: o configurador e as respostas; <c>ItemId</c> é o item que está sendo reconfigurado (nulo = item novo).</summary>
public sealed record QuoteConfigureInput(Guid ConfiguratorId, Guid? ItemId, IReadOnlyDictionary<string, JsonElement>? Answers);

/// <summary>
/// "Aplicar ao item" (passo 3): a versão do orçamento lida, o produto escolhido pelo vendedor no lugar do recomendado (com a confirmação da consequência) e
/// a confirmação de descartar ajustes manuais da Engenharia no memorial.
/// </summary>
public sealed record QuoteConfigureApplyInput(
    Guid ConfiguratorId, Guid? ItemId, IReadOnlyDictionary<string, JsonElement>? Answers, uint Version, Guid? ProductItemId, bool ConfirmProductOverride, bool DiscardAdjustments);

public sealed record QuoteConfigProblem(string Kind, string Message);

public sealed record QuoteConfigSpec(string Label, string Value, string? Unit, bool Estimated);

/// <summary>Linha da lista de materiais (só com <c>quotes.view_cost</c>): quantidade já com a perda, custo vivo e "Sem custo".</summary>
public sealed record QuoteConfigMaterial(Guid ItemId, string Code, string Name, string? UnitCode, decimal Quantity, decimal? UnitCost, decimal? Total, bool NoCost);

/// <summary>
/// O resultado do cálculo para quem orça (passo 2) ou o que a prévia vai gravar (passo 3). <c>Materials</c>, <c>UnitCost</c> e <c>MarginPct</c> são nulos
/// sem <c>quotes.view_cost</c>. <c>PriceMessage</c> explica por que não há preço sugerido.
/// </summary>
public sealed record QuoteConfigResult(
    Guid ConfiguratorId,
    Guid? ProductItemId,
    string? ProductCode,
    string? ProductName,
    bool DependsOnEngineering,
    bool Blocked,
    bool HasPending,
    IReadOnlyList<QuoteConfigProblem> Problems,
    IReadOnlyList<QuoteConfigSpec> Specification,
    int EstimatedCount,
    string Description,
    decimal? SuggestedUnitPrice,
    string? PriceMessage,
    int? MaterialCount,
    IReadOnlyList<QuoteConfigMaterial>? Materials,
    decimal? UnitCost,
    decimal? MarginPct,
    bool AnyNoCost);

/// <summary>
/// O memorial do item como o orçamento o mostra (chip, número, "Estimado", especificação e a faixa "O memorial mudou depois de aplicado"). <c>State</c>:
/// <c>Suggested</c> ("Sugestão a validar"), <c>Validated</c> ("Validado por {nome}"), <c>NeedsEngineering</c> ("Depende da Engenharia"), <c>ModuleOff</c> ou
/// <c>Unavailable</c>. Nunca a lista de materiais, a explicação nem custo.
/// </summary>
public sealed record QuoteItemConfiguration(
    Guid? ConfiguratorId,
    string Number,
    int AppliedRevision,
    string State,
    string? ValidatedByName,
    bool ValidationRequested,
    int EstimatedCount,
    IReadOnlyList<QuoteConfigSpec> Specification,
    bool ProductOverridden,
    bool Changed,
    DateTimeOffset? ChangedAt,
    bool Blocked,
    bool HasPending);

/// <summary>Antes e depois de "Atualizar o item" (A-7): produto, descrição e preço; a composição só com <c>quotes.view_cost</c>.</summary>
public sealed record QuoteConfigUpdatePreview(
    string? BeforeDescription, decimal BeforeUnitPrice, string? BeforeProductName, QuoteConfigResult After, bool PriceKept, IReadOnlyList<QuoteConfigMaterial>? BeforeMaterials);

/// <summary>Como o Comercial lê a trava (<c>quotes.configuration_gate</c>): o texto que vai no parâmetro.</summary>
public static class QuoteConfigurationGateModes
{
    public const string Key = "quotes.configuration_gate";
    public const string BeforeSend = "BeforeSend";
    public const string BeforeApprove = "BeforeApprove";
    public const string BeforeBom = "BeforeBom";

    public static readonly string[] All = [BeforeSend, BeforeApprove, BeforeBom];

    /// <summary>O texto da opção gravada; sem valor, o padrão "Antes de enviar o orçamento".</summary>
    public static string ModeText(string? stored) => All.Contains(stored ?? string.Empty) ? stored! : BeforeSend;

    /// <summary>O texto da opção como a tela de Parâmetros mostra.</summary>
    public static string Label(ConfigurationGateMode mode) => mode switch
    {
        ConfigurationGateMode.BeforeApprove => "Antes de aprovar o orçamento",
        ConfigurationGateMode.BeforeBom => "Só antes da lista de materiais",
        _ => "Antes de enviar o orçamento",
    };

    public static ConfigurationGateMode Parse(string? text) => text switch
    {
        BeforeApprove => ConfigurationGateMode.BeforeApprove,
        BeforeBom => ConfigurationGateMode.BeforeBom,
        _ => ConfigurationGateMode.BeforeSend,
    };
}
