using System.Text.Json.Serialization;

namespace BemAqui.Configurator.Domain.Engine;

public enum CalculationStatus
{
    /// <summary>Calculou até o fim (pode haver pendências e erros pontuais dentro do resultado).</summary>
    Completed,

    /// <summary>As entradas foram recusadas antes de calcular (CA 25).</summary>
    InvalidInputs,

    /// <summary>O cálculo foi abortado: passos, prazo ou cancelamento (<c>calculation_limit_exceeded</c>, CA 31 a 33).</summary>
    Aborted,
}

/// <summary>Entrada recusada, por chave.</summary>
public sealed record InputIssue(string Key, string Message);

/// <summary>Valor de um cálculo.</summary>
public sealed record CalculatedValue(string Key, Value Value);

[JsonConverter(typeof(JsonStringEnumConverter<PendingKind>))]
public enum PendingKind
{
    None,

    /// <summary>Consultar: fora das regras, precisa de ajuste manual.</summary>
    Consult,

    /// <summary>A definir: valor não cadastrado.</summary>
    ToDefine,

    /// <summary>Erro de cálculo, perda divergente ou conversão de unidade que falta.</summary>
    Error,
}

/// <summary>
/// Linha do memorial (03 §8.3). Pendência: item ou quantidade sem valor, com o motivo; <see cref="RuleIds"/> traz as regras de origem
/// (mais de uma quando somaram no mesmo item, revisão A-2 e M-3). A quantidade já está na unidade de estoque e arredondada a 4 casas.
/// </summary>
public sealed record MaterialLine(
    int Sequence,
    string? Group,
    Guid? ItemId,
    string? ItemCode,
    decimal? Quantity,
    Guid? UnitId,
    decimal ScrapPct,
    PendingKind Pending,
    string? PendingCode,
    string? PendingReason,
    IReadOnlyList<Guid> RuleIds);

/// <summary>Produto recomendado: o item, ou a pendência ("Depende da Engenharia" para o vendedor).</summary>
public sealed record ProductResult(Guid? ItemId, string? ItemCode, PendingKind Pending, string? PendingReason);

[JsonConverter(typeof(JsonStringEnumConverter<CheckState>))]
public enum CheckState
{
    Passed,
    Failed,
    Pending,
}

/// <summary>Resultado de uma verificação. <see cref="Message"/> só vem quando falhou ou ficou pendente.</summary>
public sealed record CheckOutcome(Guid Id, CheckSeverity Severity, CheckState State, string? Message);

/// <summary>
/// Resultado do cálculo, sem a explicação (que vem separada, para ser omitida inteira de quem só tem <c>configurator.configure</c>, S-1).
/// Nunca leva custo: o motor não o conhece.
/// </summary>
public sealed record CalculationResult
{
    public int EngineVersion { get; init; } = EngineLimits.EngineVersion;

    public CalculationStatus Status { get; init; }

    public IReadOnlyList<InputIssue> InputIssues { get; init; } = [];

    /// <summary>Preenchido quando <see cref="Status"/> é <see cref="CalculationStatus.Aborted"/>: <c>calculation_limit_exceeded</c>.</summary>
    public CalculationError? Aborted { get; init; }

    public IReadOnlyList<CalculatedValue> Values { get; init; } = [];

    public ProductResult? Product { get; init; }

    public IReadOnlyList<MaterialLine> Lines { get; init; } = [];

    public IReadOnlyList<CheckOutcome> Checks { get; init; } = [];

    /// <summary>SHA-256 do resultado (valores, produto, linhas e verificações), com números normalizados (CA 28).</summary>
    public string? ResultHash { get; init; }

    public int Steps { get; init; }

    /// <summary>Regras de roteiro por letra (CFG-06). Fora do <see cref="ResultHash"/> e de <see cref="HasPending"/>: o memorial não muda por causa delas.</summary>
    public IReadOnlyList<RoutingOutcome> Routing { get; init; } = [];

    public bool HasPending => Lines.Any(l => l.Pending != PendingKind.None) || Product is { Pending: not PendingKind.None } || Values.Any(v => v.Value.IsSpecial);
}

/// <summary>De onde saiu um valor: nomes usados com o valor de cada um e, em busca, a tabela e a linha escolhida.</summary>
public sealed record FormulaExplanation(string Formula, IReadOnlyList<NameUse> Names, IReadOnlyList<LookupUse> Lookups, string Result);

public sealed record NameUse(string Name, string Value);

/// <summary>Busca em tabela: <see cref="Row"/> é a linha escolhida (1 a n) ou <c>null</c> se nenhuma serviu.</summary>
public sealed record LookupUse(string Table, string Column, int? Row, string Keys);

public sealed record CalculationExplanationEntry(string Key, FormulaExplanation Explanation);

public sealed record CheckExplanationEntry(Guid Id, FormulaExplanation Explanation);

/// <summary>Explicação de uma regra de material: se a linha entrou e por quê, e a explicação de cada campo.</summary>
public sealed record RuleExplanation(
    Guid RuleId,
    bool Included,
    string? Reason,
    FormulaExplanation? Condition,
    FormulaExplanation? Item,
    FormulaExplanation? Quantity,
    FormulaExplanation? Scrap);

/// <summary>Explicação do cálculo inteiro, em estrutura própria. Nunca tem custo; quem a lê é decisão da aplicação (S-1).</summary>
public sealed record CalculationExplanation(
    IReadOnlyList<CalculationExplanationEntry> Calculations,
    FormulaExplanation? Product,
    IReadOnlyList<RuleExplanation> Rules,
    IReadOnlyList<CheckExplanationEntry> Checks)
{
    /// <summary>Explicação de cada regra de roteiro (CFG-06).</summary>
    public IReadOnlyList<RoutingExplanation> Routing { get; init; } = [];
}

/// <summary>
/// Resultado de uma regra de roteiro (CFG-06). <see cref="Included"/> nulo: "Quando entra" ficou sem valor (<see cref="ConditionPending"/>); <see cref="Hours"/>
/// nulo: sem regra de horas, etapa que não entra, ou horas sem valor (<see cref="HoursPending"/>). As horas vêm arredondadas a 4 casas, sem limite aplicado.
/// </summary>
public sealed record RoutingOutcome(Guid RuleId, string Code, bool? Included, PendingKind ConditionPending, decimal? Hours, PendingKind HoursPending, string? Reason);

/// <summary>Explicação de uma regra de roteiro: as fórmulas de "Quando entra" e de "Horas" que rodaram.</summary>
public sealed record RoutingExplanation(Guid RuleId, FormulaExplanation? Condition, FormulaExplanation? Hours);

/// <summary>O que o cálculo devolve: o resultado e, à parte, a explicação (nula quando não pedida).</summary>
public sealed record CalculationOutput(CalculationResult Result, CalculationExplanation? Explanation);

/// <summary>Opções do cálculo: explicação, índices das tabelas e o prazo cooperativo.</summary>
public sealed record CalculationOptions
{
    /// <summary>Monta a <see cref="CalculationExplanation"/> (custa memória; a aplicação só pede quando vai mostrar).</summary>
    public bool IncludeExplanation { get; init; }

    /// <summary>Usa os índices das tabelas montados na compilação (custo fixo por busca). Sem eles, cada linha lida cobra um passo (CA 32).</summary>
    public bool UseIndexes { get; init; } = true;

    /// <summary>Teto de passos; só testes o diminuem. Nunca passa de <see cref="EngineLimits.MaxCalculationSteps"/>.</summary>
    public int MaxSteps { get; init; } = EngineLimits.MaxCalculationSteps;
}
