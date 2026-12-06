using BemAqui.Configurator.Domain.Engine;
using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>
/// Configurador de produto (<c>configurator.configurators</c>): o modelo de uma família de produto. Código, nome, descrição e aviso de
/// responsabilidade; o conteúdo vive nas revisões. Cadastro com exclusão lógica: com revisão liberada só se inativa.
/// </summary>
[DocumentName("O configurador")]
public sealed class ProductConfigurator : Entity, IAuditable, ISoftDeletable, IConcurrencyVersioned
{
    public string Code { get; init; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    /// <summary>Texto completo mostrado ao liberar a revisão (e, depois, ao validar o memorial e no PDF).</summary>
    public string ResponsibilityNotice { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public uint Version { get; set; }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
    }
}

/// <summary>
/// Revisão do configurador (<c>configurator.configurator_revisions</c>): a definição como documento (revisão A-1), o hash do conteúdo e o ciclo
/// <c>Draft</c> → <c>Released</c> → <c>Superseded</c>. Só o rascunho muda; a liberada nunca é regravada. As tabelas técnicas ficam em
/// <see cref="ConfiguratorTable"/>. A gravação do rascunho é auditada por resumo (<see cref="LastChangeSummary"/> e os hashes), nunca pelo documento inteiro.
/// </summary>
[DocumentName("A revisão do configurador")]
public sealed class ConfiguratorRevision : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid ConfiguratorId { get; init; }

    /// <summary>0 na primeira; + 1 a cada "Revisar".</summary>
    public int Revision { get; init; }

    public RevisionStatus Status { get; private set; } = RevisionStatus.Draft;

    /// <summary>O documento. Fora da auditoria: o que mudou vai no resumo, e o antes e o depois inteiros não são gravados (revisão A-3).</summary>
    [NotAudited]
    public DefinitionDoc Definition { get; private set; } = DefinitionDoc.Empty;

    public int SchemaVersion { get; private set; } = DefinitionDoc.CurrentSchemaVersion;

    /// <summary>SHA-256 do conteúdo (definição e tabelas), recalculado a cada gravação do rascunho e fixado na liberação.</summary>
    public string DefinitionHash { get; private set; } = string.Empty;

    /// <summary>Versão do motor na liberação (<see cref="EngineLimits.EngineVersion"/>).</summary>
    public int? EngineVersion { get; private set; }

    public DateTimeOffset? ReleasedAt { get; private set; }

    public Guid? ReleasedBy { get; private set; }

    /// <summary>Cópia do aviso de responsabilidade do configurador no momento da liberação; o memorial e o PDF usam esta cópia, não o texto atual do cabeçalho.</summary>
    public string? ResponsibilityNoticeAccepted { get; private set; }

    /// <summary>A revisão de onde este rascunho partiu ("Revisar"); é a referência da chave travada.</summary>
    public Guid? CopiedFromRevisionId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public int QuestionCount { get; private set; }

    public int ConstantCount { get; private set; }

    public int TableCount { get; private set; }

    /// <summary>Resumo da última gravação ou do último ato (JSON), a entrada que o "Histórico de alterações" mostra.</summary>
    public string? LastChangeSummary { get; private set; }

    /// <summary>Quantos casos de teste passaram na liberação (CFG-02c CA 10). <c>null</c> na revisão liberada antes da trava: "liberada sem casos de teste" (CA 12).</summary>
    public int? TestCasesPassed { get; private set; }

    public uint Version { get; set; }

    public bool IsDraft => Status == RevisionStatus.Draft;

    /// <summary>Grava o conteúdo do rascunho (a única forma de mudá-lo). Sempre atualiza a linha, então a versão sobe a cada gravação.</summary>
    public void Replace(DefinitionDoc definition, string hash, int tableCount, string? summary, DateTimeOffset at, Guid? by)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!IsDraft)
        {
            throw new InvalidOperationException("Só o rascunho da revisão é alterado.");
        }

        Definition = definition;
        SchemaVersion = definition.SchemaVersion;
        DefinitionHash = hash;
        QuestionCount = definition.Questions.Count;
        ConstantCount = definition.Constants.Count;
        TableCount = tableCount;
        LastChangeSummary = summary;
        UpdatedAt = at;
        UpdatedBy = by;
    }

    /// <summary>Marca o rascunho como liberado (a quem e quando); o hash e a versão do motor ficam fixos.</summary>
    public void Release(string hash, int engineVersion, string? summary, string responsibilityNotice, DateTimeOffset at, Guid? by, int? testCasesPassed = null)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Só o rascunho é liberado.");
        }

        Status = RevisionStatus.Released;
        DefinitionHash = hash;
        EngineVersion = engineVersion;
        ResponsibilityNoticeAccepted = responsibilityNotice;
        ReleasedAt = at;
        ReleasedBy = by;
        TestCasesPassed = testCasesPassed;
        LastChangeSummary = summary;
        UpdatedAt = at;
        UpdatedBy = by;
    }

    /// <summary>A revisão liberada depois desta passa a valer.</summary>
    public void Supersede(DateTimeOffset at, Guid? by)
    {
        if (Status != RevisionStatus.Released)
        {
            throw new InvalidOperationException("Só a revisão liberada é substituída.");
        }

        Status = RevisionStatus.Superseded;
        UpdatedAt = at;
        UpdatedBy = by;
    }

    /// <summary>Copia o conteúdo para a revisão seguinte (rascunho), com os ids estáveis preservados.</summary>
    public ConfiguratorRevision Revise(DateTimeOffset at, Guid? by) =>
        new()
        {
            ConfiguratorId = ConfiguratorId,
            Revision = Revision + 1,
            CopiedFromRevisionId = Id,
            CreatedAt = at,
            CreatedBy = by,
            Definition = Definition,
            SchemaVersion = SchemaVersion,
            DefinitionHash = DefinitionHash,
            QuestionCount = QuestionCount,
            ConstantCount = ConstantCount,
            TableCount = TableCount,
            UpdatedAt = at,
            UpdatedBy = by,
            LastChangeSummary = null,
        };

}

/// <summary>
/// Tabela técnica de uma revisão (<c>configurator.configurator_tables</c>): uma linha por tabela, com as colunas e todas as linhas em jsonb.
/// <see cref="TableId"/> é o id estável, igual em todas as revisões. Não é auditada por entidade: a gravação entra no resumo da revisão.
/// </summary>
public sealed class ConfiguratorTable : Entity, IConcurrencyVersioned
{
    public Guid RevisionId { get; init; }

    public Guid TableId { get; init; }

    public string Key { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public TableKind Kind { get; set; }

    public string? Notes { get; set; }

    public List<ColumnDoc> Columns { get; set; } = [];

    /// <summary>Todas as linhas, na ordem das colunas (texto invariável; <c>null</c> = "Valor não cadastrado").</summary>
    public List<List<string?>> Rows { get; set; } = [];

    public int RowCount { get; set; }

    public uint Version { get; set; }
}

/// <summary>
/// Relatório da conferência na troca de versão do motor (<c>configurator.engine_checks</c>, CFG-02c CA 14): uma linha por revisão liberada e versão do motor,
/// com quantos casos de teste passaram e falharam e a diferença resumida em jsonb (nome do caso e a mensagem; nunca custo). O tenant é o banco.
/// </summary>
public sealed class EngineCheck : Entity
{
    public Guid ConfiguratorId { get; init; }

    public Guid RevisionId { get; init; }

    public int FromVersion { get; set; }

    public int ToVersion { get; init; }

    public int Passed { get; set; }

    public int Failed { get; set; }

    /// <summary>Lista (JSON) dos casos que falharam, com o nome, a mensagem e quantas linhas diferem.</summary>
    public string Summary { get; set; } = "[]";

    public DateTimeOffset RanAt { get; set; }
}

/// <summary>A última versão do motor conferida no tenant (<c>configurator.engine_check_state</c>, uma linha só): evita enfileirar a conferência sem mudança de versão.</summary>
public sealed class EngineCheckState : Entity
{
    /// <summary>Sempre verdadeiro: o índice único em cima dele garante a linha única por tenant.</summary>
    public bool OnlyRow { get; init; } = true;

    public int LastCheckedVersion { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
