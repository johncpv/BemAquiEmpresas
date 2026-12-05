using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Application;

/// <summary>Corpo de "Rodar" (CFG-02c CA 6): sem <see cref="ScenarioId"/>, roda todos os casos de teste da revisão; com ele, só aquele cenário (promovido ou não, para a prévia da promoção).</summary>
public sealed record RunCasesInput(Guid? ScenarioId);

/// <summary>
/// Corpo de "Promover a caso de teste" (CA 1 e 2): <see cref="Source"/> é <c>pasted</c> (a lista que colei) ou <c>calculated</c> (o resultado calculado agora); é
/// obrigatório quando há lista colada que difere do calculado. <see cref="Signature"/> é a assinatura do calculado que a pessoa viu: se mudou no meio, 409.
/// </summary>
public sealed record PromoteCaseInput(uint Version, string? Source, string Signature);

/// <summary>Corpo de "Gravar o resultado atual como esperado" (CA 3): a assinatura do calculado que a pessoa viu na diferença.</summary>
public sealed record AcceptCaseInput(uint Version, string Signature);

public sealed record CaseItemView(Guid Id, string Code, string Name, bool IsActive);

/// <summary>Uma linha do esperado ou do calculado: o item como a tela mostra (código e nome atuais), a quantidade e a pendência (se houver).</summary>
public sealed record CaseLineView(CaseItemView Item, decimal? Quantity, PendingKind Pending);

public sealed record CaseProductView(CaseItemView? Item, PendingKind Pending);

/// <summary>Uma linha da diferença (Esperado, Calculado, Diferença e a situação em texto na tela).</summary>
public sealed record CaseRowView(CaseItemView Item, decimal? ExpectedQuantity, PendingKind ExpectedPending, decimal? CalculatedQuantity, PendingKind CalculatedPending, decimal Difference, ComparisonSituation Situation);

/// <summary>
/// O resultado de um caso (ou de um cenário na prévia da promoção). <see cref="Signature"/> é a assinatura do calculado agora. Nunca leva custo, preço ou saldo.
/// <see cref="Preview"/> é verdadeiro quando o cenário ainda não é caso: o esperado é a lista colada (se houver) e <see cref="HasPasted"/> diz se há lista.
/// </summary>
public sealed record CaseResultView(
    Guid ScenarioId,
    string Name,
    bool IsTestCase,
    bool Preview,
    bool HasPasted,
    bool Passed,
    string? Message,
    string? QuestionKey,
    string? Signature,
    CaseProductView? ExpectedProduct,
    CaseProductView? CalculatedProduct,
    int ExpectedUnidentified,
    int CalculatedUnidentified,
    int EqualRows,
    int DifferentRows,
    IReadOnlyList<CaseRowView> Rows);

public sealed record TestCaseRunView(Guid ConfiguratorId, Guid RevisionId, int Total, int Passed, int Failed, IReadOnlyList<CaseResultView> Results);

/// <summary>Um caso que falhou na conferência da troca de versão do motor (CA 14): só o nome, a mensagem e quantas linhas diferem.</summary>
public sealed record EngineCheckFailure(Guid ScenarioId, string Name, string? Message, int DifferentRows, bool ProductDiffers);

public sealed record EngineCheckView(
    Guid Id,
    Guid ConfiguratorId,
    Guid RevisionId,
    int Revision,
    int FromVersion,
    int ToVersion,
    int Passed,
    int Failed,
    DateTimeOffset RanAt,
    IReadOnlyList<EngineCheckFailure> Failures);

/// <summary>Argumentos do job (CA 13): a versão do motor a conferir e se é uma nova execução pedida pela tela (<see cref="Force"/>), que ignora a marca de "já conferido".</summary>
public sealed record ConfiguratorEngineCheckArgs(int ToVersion, bool Force = false);
