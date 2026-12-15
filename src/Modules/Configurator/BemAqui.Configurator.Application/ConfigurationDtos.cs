using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Application;

/// <summary>Erros e textos do memorial de cálculo (CFG-03a), com códigos estáveis para o front.</summary>
public static class ConfigurationRules
{
    public const string DocType = "CFG";
    public const string RevisionIndex = "ux_configurations_root_revision";
    public const string CurrentIndex = "ux_configurations_root_current";
    public const string LineItemIndex = "ux_configuration_lines_item";

    public const string Declaration = "Declaro que conferi este memorial. Ele não substitui o projeto nem a ART.";

    public static Error NotFound() => Error.NotFound("configuration_not_found", "Memorial de cálculo não encontrado.");

    public static Error ConfiguratorNotFound() => Error.NotFound("configurator_not_found", "Configurador não encontrado.");

    public static Error NotReleased() =>
        Error.Conflict("configurator_not_released", "Este configurador não tem revisão liberada ativa. Libere uma revisão ou escolha outro configurador.");

    public static Error Validated() => Error.Conflict("configuration_validated", "O memorial validado é só leitura. Para mudar, use \"Revisar memorial\".");

    public static Error Closed() => Error.Conflict("configuration_closed", "Este memorial foi substituído ou cancelado e não muda mais.");

    public static Error Stale() => Error.Conflict("concurrency_conflict", "A lista mudou desde que você abriu. Veja o que mudou antes de seguir.");

    public static Error Invalid(string field, string message) =>
        Error.Validation("validation", message, new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>Limite de taxa de calcular, salvar, recalcular e revisar o memorial (M-6): por tenant e usuário; o padrão é de 30 por minuto.</summary>
public sealed class ConfiguratorCalculateOptions
{
    public const string Section = "Configurator:Calculate";

    public int PermitPerMinute { get; set; } = 30;
}

/// <summary>"Calcular" (sem gravar) e "Salvar memorial": o configurador e as respostas. Nunca linhas, valores ou hash: o servidor recalcula (CA 6).</summary>
public sealed record CalculateConfigurationInput(Guid ConfiguratorId, IReadOnlyDictionary<string, JsonElement>? Answers);

/// <summary>"Recalcular": a versão lida, as respostas (ausentes = as gravadas) e a confirmação de descartar os ajustes manuais (CA 20).</summary>
public sealed record RecalculateConfigurationInput(uint Version, IReadOnlyDictionary<string, JsonElement>? Answers, bool DiscardAdjustments);

[JsonConverter(typeof(JsonStringEnumConverter<LineAdjustmentKind>))]
public enum LineAdjustmentKind
{
    /// <summary>Trocar o item e/ou mudar a quantidade.</summary>
    Change,

    /// <summary>Excluir a linha (fica marcada, com o motivo).</summary>
    Remove,

    /// <summary>Incluir uma linha nova.</summary>
    Add,
}

/// <summary>Ajuste manual de uma linha (CA 16 a 18): o motivo é obrigatório (até 200).</summary>
public sealed record AdjustLineInput(uint Version, LineAdjustmentKind Kind, Guid? LineId, Guid? ItemId, decimal? Quantity, string? Reason, string? Group);

/// <summary>"Definir produto" (E-6): item do tipo Produto acabado e o motivo.</summary>
public sealed record DefineProductInput(uint Version, Guid ItemId, string? Reason);

/// <summary>Validar: a versão lida (S-3) e a observação (até 500). O registro profissional não é campo: vem do cadastro (S-6).</summary>
public sealed record ValidateConfigurationInput(uint Version, string? Notes);

public sealed record CancelConfigurationInput(uint Version, string? Reason);

public sealed record ConfigurationVersionInput(uint Version);

/// <summary>Resposta como o memorial a mostra: o rótulo, o valor em texto de tela, o texto invariável (para o formulário) e o chip "Estimado".</summary>
public sealed record ConfigurationAnswer(string Key, string Label, string Value, string Raw, string? Unit, bool Estimated, AnsweredBy AnsweredBy);

/// <summary>Produto: o item, ou a pendência; <see cref="DefinedByEngineering"/> quando veio de "Definir produto".</summary>
public sealed record ConfigurationProduct(SimItem? Item, PendingKind Pending, string? Reason, bool DefinedByEngineering, string? DefinedReason, string? WhyId);

/// <summary>Linha da especificação, com o chip "Estimado" quando a resposta ficou no valor inicial (S-7).</summary>
/// <remarks>CheckText (CFG-04c): texto de conferência da Qualidade, só rótulo, valor e unidade; vazio quando o item não é conferido ou não tem valor.</remarks>
public sealed record ConfigurationSpecLine(string Key, string Label, string Value, string? Unit, bool IsCalculation, PendingKind Pending, bool Estimated, string? WhyId, string? CheckText = null);

/// <summary>Um cálculo com o valor (só para quem tem <c>configurator.view</c>, S-1).</summary>
public sealed record ConfigurationValue(string Key, string Label, string Value, string? Unit, PendingKind Pending, string? WhyId);

/// <summary>
/// Linha da lista de materiais. Ajustada: <see cref="OriginalItem"/>, <see cref="OriginalQuantity"/> e <see cref="OriginalPending"/> são o que o motor deu
/// ("Calculado 12 → Ajustado 14"). <see cref="WhyIds"/> e <see cref="ScrapPct"/> (a perda pode revelar uma constante) só vêm para quem tem
/// <c>configurator.view</c>; para os outros, <see cref="PendingReason"/> é genérico (S-1, M1). <see cref="Id"/> é nulo no cálculo sem gravar.
/// </summary>
public sealed record ConfigurationLineView(
    Guid? Id,
    int Sequence,
    string? Group,
    SimItem? Item,
    decimal? Quantity,
    decimal? ScrapPct,
    LineSource Source,
    PendingKind Pending,
    string? PendingReason,
    bool IsAdjusted,
    string? OverrideReason,
    SimItem? OriginalItem,
    decimal? OriginalQuantity,
    PendingKind OriginalPending,
    bool IsRemoved,
    IReadOnlyList<string>? WhyIds);

/// <summary>
/// Verificação do memorial. Com <c>configurator.view</c>: o id, a frase da regra no rótulo e a mensagem do motor. Sem ela (S-1, I-2): sem id, o rótulo é a
/// mensagem do autor e a verificação que não pôde ser avaliada traz um motivo genérico.
/// </summary>
public sealed record ConfigurationCheckView(Guid? Id,CheckSeverity Severity, CheckState State, string Label, string? Message, string? WhyId);

/// <summary>Pendência que não é de linha nem do produto: cálculo sem valor ou verificação que não pôde ser avaliada.</summary>
public sealed record ConfigurationNote(string Source, PendingKind Pending, string Title, string Reason, string? WhyId);

public sealed record ConfigurationIssue(string Kind, string Title, Guid? LineId);

/// <summary>
/// O memorial de cálculo (ou o cálculo sem gravar, com <see cref="Id"/> nulo). Para quem só tem <c>configurator.configure</c>, <see cref="Values"/>,
/// <see cref="Why"/> e <see cref="UnvalidatedConstants"/> vêm nulos e as linhas sem <c>whyIds</c> (S-1). Nunca leva custo, preço nem dado pessoal além
/// do nome de quem calculou, pediu e validou (CA 12).
/// </summary>
public sealed record ConfigurationView(
    Guid? Id,
    Guid? RootId,
    string? Number,
    int Revision,
    ConfigurationStatus Status,
    bool IsCurrent,
    uint Version,
    Guid ConfiguratorId,
    string ConfiguratorCode,
    string ConfiguratorName,
    Guid ConfiguratorRevisionId,
    int ConfiguratorRevision,
    bool RulesOutdated,
    int EngineVersion,
    ConfigurationOrigin Origin,
    Guid? QuoteItemId,
    Guid? ProjectId,
    Guid? ProjectItemId,
    IReadOnlyList<ConfigurationAnswer> Answers,
    IReadOnlyList<string> EstimatedKeys,
    ConfigurationProduct Product,
    IReadOnlyList<ConfigurationSpecLine> Specification,
    IReadOnlyList<ConfigurationValue>? Values,
    IReadOnlyList<ConfigurationCheckView> Checks,
    IReadOnlyList<ConfigurationLineView> Lines,
    IReadOnlyList<ConfigurationNote> Notes,
    IReadOnlyList<ConfigurationIssue> Issues,
    IReadOnlyDictionary<string, SimWhy>? Why,
    bool UsesUnvalidated,
    IReadOnlyList<string>? UnvalidatedConstants,
    bool HasPending,
    bool Blocked,
    int LineCount,
    int AdjustmentCount,
    string ResultHash,
    string? ValidatedHash,
    DateTimeOffset? CalculatedAt,
    string? CalculatedByName,
    DateTimeOffset? ValidationRequestedAt,
    string? ValidationRequestedByName,
    DateTimeOffset? ValidatedAt,
    string? ValidatedByName,
    string? ValidationNotes,
    string? ResponsibleRegister,
    DateTimeOffset? CancelledAt,
    string? CancelReason,
    bool CanSeeExplanation,
    IReadOnlyList<QuestionDoc>? Questions,
    bool CommercialChanged = false);

/// <summary>Uma linha da lista Memoriais (CA 34): número, produto, origem, quem calculou, há quanto tempo e os chips.</summary>
public sealed record ConfigurationRow(
    Guid Id,
    Guid RootId,
    string Number,
    int Revision,
    ConfigurationStatus Status,
    string ConfiguratorName,
    string? ProductCode,
    string? ProductName,
    ConfigurationOrigin Origin,
    Guid? QuoteItemId,
    string? CalculatedByName,
    DateTimeOffset CalculatedAt,
    DateTimeOffset? ValidationRequestedAt,
    string? ValidationRequestedByName,
    DateTimeOffset? ValidatedAt,
    string? ValidatedByName,
    bool HasPending,
    bool UsesUnvalidated,
    bool RulesOutdated,
    bool Blocked);

/// <summary>
/// O que a confirmação de "Validar memorial" mostra (CA 30): ajustes manuais, estimativas, o aviso do teto da BOM, alertas, o que falta, o registro
/// profissional que será gravado e o aviso de responsabilidade completo da revisão usada.
/// </summary>
public sealed record ValidationPreview(
    uint Version,
    bool CanValidate,
    IReadOnlyList<ConfigurationIssue> Issues,
    IReadOnlyList<string> Adjustments,
    IReadOnlyList<string> EstimatedLabels,
    IReadOnlyList<string> Alerts,
    int LineCount,
    int BomMaxLines,
    string? ResponsibleRegister,
    string ResponsibilityNotice,
    string Declaration,
    bool AmendmentWarning = false);

/// <summary>Filtro da lista: <c>to_validate</c> (padrão), <c>validated</c> ou <c>all</c>.</summary>
public sealed record ConfigurationFilter(string? Tab, bool Requested, string? Q);
