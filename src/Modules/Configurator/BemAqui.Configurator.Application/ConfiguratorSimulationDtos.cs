using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Corpo de "Simular" (CFG-02b CA 23 e 25): só as respostas e/ou o id de um cenário da revisão. Nunca o conteúdo do configurador: campo desconhecido
/// é 422. Com <see cref="ScenarioId"/> e sem <see cref="Answers"/>, calcula com as respostas do cenário; com os dois, calcula com as respostas e compara
/// com a lista esperada do cenário. Valor da resposta: número, texto (opção) ou verdadeiro/falso, conforme a pergunta.
/// </summary>
public sealed record SimulateInput(IReadOnlyDictionary<string, JsonElement>? Answers, Guid? ScenarioId)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }
}

/// <summary>Item como a simulação o mostra: código, nome e unidade de estoque (nunca custo, preço ou saldo).</summary>
public sealed record SimItem(Guid Id, string Code, string Name, string UnitCode, bool IsActive);

/// <summary>Produto: o item, ou "Fora das regras" / "Valor não cadastrado" com o motivo.</summary>
public sealed record SimProduct(SimItem? Item, PendingKind Pending, string? Reason, string? WhyId);

/// <summary>Linha da especificação: pergunta ou cálculo marcado para aparecer, com o valor em texto invariável (número com ponto) ou o texto da opção.</summary>
/// <remarks>CheckText (CFG-04c): o texto "{rótulo}: {valor} {unidade}" quando o item é "Conferir na Qualidade" e tem valor (nunca pendência).</remarks>
public sealed record SimSpecLine(string Key, string Label, string Value, string? Unit, bool IsCalculation, PendingKind Pending, string? WhyId, string? CheckText = null);

/// <summary>Verificação: o texto da regra, e a mensagem (com os <c>{chave}</c> trocados, como texto) quando falhou ou ficou pendente.</summary>
public sealed record SimCheck(Guid Id, CheckSeverity Severity, CheckState State, string Label, string? Message, string? WhyId);

/// <summary>Linha da lista de materiais, na unidade de estoque. Mais de uma regra na mesma linha quando somaram no mesmo item.</summary>
public sealed record SimLine(
    int Sequence,
    string? Group,
    SimItem? Item,
    decimal? Quantity,
    decimal ScrapPct,
    PendingKind Pending,
    string? PendingCode,
    string? Reason,
    IReadOnlyList<Guid> RuleIds,
    IReadOnlyList<string> WhyIds);

/// <summary>Regra que não entrou (condição falsa, quantidade zero ou sem valor), com o motivo.</summary>
public sealed record SimSkippedRule(Guid RuleId, string Title, string? Reason, string WhyId);

/// <summary>
/// Pendência: <c>Source</c> é <c>product</c>, <c>calculation</c>, <c>line</c>, <c>check</c> ou <c>rule_error</c> (regra gravada "Com erro").
/// <see cref="RuleKind"/> (<c>variable</c>, <c>line</c>, <c>check</c> ou <c>product</c>) e <see cref="RuleId"/> levam ao "Ver a regra".
/// </summary>
public sealed record SimPendingNote(string Source, PendingKind Pending, string Title, string Reason, string? RuleKind, Guid? RuleId, string? WhyId);

/// <summary>Valor sugerido de uma pergunta opcional que ficou sem resposta ("Usar o informado ou o sugerido").</summary>
public sealed record SimSuggestion(string QuestionKey, string Value, string? Unit);

/// <summary>Valor usado numa fórmula; <see cref="WhyId"/> leva ao "Por quê?" do cálculo, quando o valor é um cálculo.</summary>
public sealed record SimUse(string Name, string Label, string Value, string? Unit, string? WhyId);

public sealed record SimLookup(string Table, string Column, int? Row, string Keys);

/// <summary>Uma parte do "Por quê?": a frase da regra, a fórmula, o resultado, os valores usados e as buscas em tabela.</summary>
public sealed record SimWhyPart(string Title, string? Phrase, string Formula, string Result, IReadOnlyList<SimUse> Uses, IReadOnlyList<SimLookup> Lookups);

/// <summary>"Por quê?" de um resultado. <see cref="Included"/> só vale para regra de material.</summary>
public sealed record SimWhy(string Id, string Title, bool? Included, string? Reason, IReadOnlyList<SimWhyPart> Parts);

public sealed record SimComparisonRow(Guid ItemId, string Code, string Name, bool IsActive, decimal? Expected, decimal? Calculated, decimal Difference, ComparisonSituation Situation);

/// <summary>"Diferença para o esperado" (CA 18). <see cref="TotalRows"/> é o número de linhas comparadas ("41 de 43 linhas iguais").</summary>
public sealed record SimComparison(ScenarioStatus Status, int TotalRows, int EqualRows, int DifferentRows, int PendingRows, int UnidentifiedPending, IReadOnlyList<SimComparisonRow> Rows);

/// <summary>Resultado completo de uma simulação. Não grava nada; o <see cref="ResultHash"/> é o do motor (o mesmo para as mesmas entradas na mesma revisão).</summary>
public sealed record SimulationView(
    Guid ConfiguratorId,
    Guid RevisionId,
    int Revision,
    RevisionStatus RevisionStatus,
    int EngineVersion,
    string? ResultHash,
    int Steps,
    SimProduct? Product,
    IReadOnlyList<SimSpecLine> Specification,
    IReadOnlyList<SimCheck> Checks,
    IReadOnlyList<SimLine> Lines,
    IReadOnlyList<SimSkippedRule> Skipped,
    IReadOnlyList<SimPendingNote> Pendings,
    int RulesWithError,
    bool Blocked,
    IReadOnlyList<SimSuggestion> Suggestions,
    IReadOnlyDictionary<string, SimWhy> Why,
    SimComparison? Comparison,
    int IgnoredAnswers)
{
    /// <summary>Seção Roteiro (CFG-06 CA 4): o resultado das regras de roteiro por letra, com o "Por quê?" de cada uma. Nula sem regras de roteiro.</summary>
    public SimRouting? Routing { get; init; }
}

/// <summary>
/// Resultado de uma regra de roteiro no Simular (CFG-06 CA 4): a letra, o rótulo da etapa, se entra (nulo = "Quando entra" sem valor, a etapa fica), as horas
/// calculadas (nulo = "as do roteiro") e a pendência das horas, com o motivo e o "Por quê?".
/// </summary>
public sealed record SimRoutingStep(Guid RuleId, string Code, string? StepLabel, bool? Included, decimal? Hours, PendingKind Pending, string? Reason, SimWhy? Why);

/// <summary>Seção Roteiro do Simular: as regras na ordem do documento e o roteiro de referência (rótulo) para a tela casar as letras e somar as horas.</summary>
public sealed record SimRouting(IReadOnlyList<SimRoutingStep> Steps, string? ReferenceLabel, Guid? ReferenceId);
