using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Corpo do <c>POST …/analyze</c> (CFG-02d CA 2): o texto em edição e, para o cálculo que já existe, o id dele (a análise troca a fórmula gravada pelo texto, então
/// o ciclo e os nomes são conferidos com o resto do configurador). <see cref="Expected"/> é o tipo que o lugar exige: <c>Number</c>, <c>Logical</c>, <c>Item</c> ou <c>Text</c>.
/// </summary>
public sealed record AnalyzeInput(string? Formula, string? Expected, Guid? VariableId);

/// <summary>Erro da análise com o trecho do texto (início inclusivo, fim exclusivo, em caracteres), em português.</summary>
public sealed record AnalysisIssue(string Code, string Message, int Start, int End);

/// <summary>O que o editor mostra: os erros com a posição ou, sem erro, o tipo do resultado (<c>Number</c>, <c>Text</c>, <c>Logical</c>, <c>Item</c> ou <c>Any</c>) e a unidade, quando a fórmula é um valor só.</summary>
public sealed record AnalysisView(bool IsValid, string? ResultType, string? Unit, IReadOnlyList<AnalysisIssue> Errors);

/// <summary>A referência das funções da linguagem (CFG-02d CA 3): a mesma lista do motor, que o editor e a ajuda usam.</summary>
public sealed record FormulaReference(IReadOnlyList<FormulaFunctionDoc> Functions);

/// <summary>A comparação entre duas revisões do mesmo configurador (CFG-02d CA 10).</summary>
public sealed record RevisionCompareView(Guid FromRevisionId, int FromRevision, Guid ToRevisionId, int ToRevision, RevisionComparison Comparison);

/// <summary>Uma troca de chave pedida: o valor pelo id estável e a chave nova.</summary>
public sealed record RenameRequest(Guid Id, string NewKey);

public sealed record RenamePreviewInput(IReadOnlyList<RenameRequest> Renames);

/// <summary>A prévia do renomear (CFG-02d CA 9): as trocas válidas e o antes e o depois de cada fórmula livre que será reescrita. <c>Conflict</c> é o aviso da troca cruzada ou em cadeia, que a gravação recusa.</summary>
public sealed record RenamePreview(IReadOnlyList<RenameItem> Renames, IReadOnlyList<RewrittenFormula> Formulas, string? Conflict);

public sealed record RenameItem(Guid Id, string OldKey, string NewKey);

/// <summary>O resumo "O que muda em relação à revisão anterior" da confirmação de liberar (CFG-02d CA 13): as contagens da comparação.</summary>
public sealed record ReleaseChanges(int PreviousRevision, int Added, int Removed, int Changed);
