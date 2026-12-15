using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Application;

/// <summary>Uma linha da lista de configuradores (CA 3): a situação sai de <see cref="ReleasedRevision"/> e <see cref="DraftRevision"/> ("Rascunho", "Liberado rev. N", "Rascunho da rev. N+1").</summary>
public sealed record ConfiguratorSummary(
    Guid Id,
    string Code,
    string Name,
    bool IsActive,
    int? ReleasedRevision,
    DateTimeOffset? ReleasedAt,
    int? DraftRevision,
    int QuestionCount);

public sealed record ConfiguratorCreateInput(string Code, string Name, string? Description, string? ResponsibilityNotice);

public sealed record ConfiguratorUpdateInput(string Name, string? Description, string ResponsibilityNotice, uint Version);

public sealed record RevisionSummary(
    Guid Id,
    int Revision,
    RevisionStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReleasedAt,
    string? ReleasedByName,
    int QuestionCount,
    int ConstantCount,
    int TableCount);

public sealed record ConfiguratorDetail(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    string ResponsibilityNotice,
    bool IsActive,
    uint Version,
    DateTimeOffset CreatedAt,
    Guid? ReleasedRevisionId,
    Guid? DraftRevisionId,
    bool CanDelete,
    IReadOnlyList<RevisionSummary> Revisions);

/// <summary>Item do Estoque como a célula de uma tabela o mostra (a célula guarda só o id).</summary>
public sealed record ItemLabel(Guid Id, string Code, string Name, bool IsActive);

/// <summary>Faixa de saúde e roteiro de montagem (CA 19 e 33): quantos e quantos pedem atenção.</summary>
public sealed record RevisionHealth(
    int Questions,
    int Constants,
    int ConstantsToValidate,
    int ConstantsEmpty,
    int Tables,
    int EmptyValueCells,
    int InactiveItems,
    int Variables = 0,
    bool ProductDefined = false,
    int Lines = 0,
    int RuleErrors = 0,
    int Checks = 0,
    int TestCases = 0,
    int Scenarios = 0);

/// <remarks><see cref="ImportOrigin"/> é <c>sample</c> (rascunho vindo de um exemplo embarcado, ainda sem gravação da pessoa: a tela mostra o chip "Exemplo"), <c>file</c> ou <c>null</c>.</remarks>
public sealed record RevisionView(
    Guid Id,
    Guid ConfiguratorId,
    int Revision,
    RevisionStatus Status,
    bool IsReadOnly,
    DefinitionDoc Definition,
    IReadOnlyList<TableDoc> Tables,
    string DefinitionHash,
    DateTimeOffset? ReleasedAt,
    string? ReleasedByName,
    DateTimeOffset UpdatedAt,
    uint Version,
    IReadOnlyDictionary<string, string> UserNames,
    IReadOnlyList<ItemLabel> Items,
    RevisionHealth Health,
    RuleInsights Insights,
    string? ImportOrigin = null,
    int? TestCasesPassed = null);

/// <summary>
/// Corpo do "Salvar rascunho" (CA 26): a definição completa e só as tabelas que mudaram (cada uma com a versão que o cliente leu; tabela nova vai sem
/// id). <see cref="RemovedTableIds"/> são as tabelas excluídas. A <see cref="Version"/> é a da revisão aberta. <see cref="RewriteFormulas"/> confirma o "Renomear" (CFG-02d CA 9):
/// as fórmulas livres que usam a chave antiga de um valor renomeado (casado pelo id) são reescritas na mesma gravação.
/// </summary>
public sealed record SaveRevisionInput(uint Version, DefinitionDoc Definition, IReadOnlyList<TableDoc> Tables, IReadOnlyList<Guid>? RemovedTableIds, bool RewriteFormulas = false);

public sealed record VersionInput(uint Version);

public sealed record ValidateConstantsInput(uint Version, IReadOnlyList<Guid> ConstantIds);

/// <summary>O que a confirmação de "Liberar revisão" mostra (CA 28): resumo, erros que impedem e o texto completo do aviso de responsabilidade.</summary>
public sealed record ReleasePreview(
    int Revision,
    int Questions,
    int ConstantsToValidate,
    int ConstantsEmpty,
    int InactiveItems,
    bool CanRelease,
    IReadOnlyList<string> Problems,
    string ResponsibilityNotice,
    IReadOnlyList<ReleaseFinding> Findings,
    IReadOnlyList<string> Warnings,
    int TestCases = 0,
    ReleaseChanges? Changes = null);

/// <summary>Corpo de "Excluir cálculo" (CFG-02a CA 6): sem <see cref="ConfirmUse"/>, um cálculo em uso é recusado com a lista de quem o usa.</summary>
public sealed record DeleteVariableInput(uint Version, bool ConfirmUse);

public sealed record ConfiguratorItemChoice(Guid Id, string Code, string Name, string UnitCode);

/// <summary>Códigos exatos para a colagem da planilha (até <see cref="ConfiguratorService.ResolveLimit"/> por chamada).</summary>
public sealed record ResolveItemsInput(IReadOnlyList<string> Codes);
