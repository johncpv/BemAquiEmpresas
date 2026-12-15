using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

[JsonConverter(typeof(JsonStringEnumConverter<AmendmentStatus>))]
public enum AmendmentStatus
{
    Draft,
    PendingApproval,
    Approved,
    Rejected,
}

/// <summary>Tipo do aditivo: mudança de escopo, valor ou prazo (COM-07) ou reajuste anual da assinatura (REC-01d, já nasce aprovado).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AmendmentKind>))]
public enum AmendmentKind
{
    Change,
    Adjustment,

    /// <summary>Troca de plano ou de valor da assinatura (REC-01e), nasce aprovado na aprovação da troca.</summary>
    Subscription,
}

/// <summary>
/// Aditivo do contrato (<c>commercial.contract_amendments</c>, COM-07): muda valor, prazo e orçado sem tocar no contrato
/// original; aprovado, fica imutável. Número sequencial no contrato ("Aditivo 1").
/// </summary>
[DocumentName("O aditivo")]
public sealed class ContractAmendment : Entity, IAuditable, IConcurrencyVersioned, ITermsDocument
{
    public Guid ContractId { get; init; }

    public int Number { get; init; }

    public AmendmentKind Kind { get; init; } = AmendmentKind.Change;

    public string Description { get; set; } = string.Empty;

    /// <summary>Variação do valor (positiva acrescenta marcos; negativa reduz títulos futuros).</summary>
    public decimal ValueDelta { get; set; }

    public int DaysDelta { get; set; }

    public AmendmentStatus Status { get; set; } = AmendmentStatus.Draft;

    /// <summary>Variação do orçado por natureza, em JSON (<c>{"Material": 100.00}</c>); sigilo comercial.</summary>
    [ProtectedSecret]
    public string BudgetDeltas { get; set; } = "{}";

    public DateTimeOffset? SubmittedAt { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    /// <summary>Logo do cliente congelado na aprovação (CAD-07 CA 7 e 8): id do anexo <c>PartyLogo</c>; null = sem logo (ou aprovado antes da CAD-07).</summary>
    public Guid? PartyLogoId { get; set; }

    public Guid? ApprovedBy { get; set; }

    public bool SelfApproved { get; set; }

    public string? RejectionComment { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    /// <summary>Modelo de termos escolhido (COM-10b); nulo = texto sem modelo ou nenhum texto. O texto é a cópia do documento.</summary>
    public Guid? TermsTemplateId { get; set; }

    public int? TermsTemplateRevision { get; set; }

    /// <summary>Termos na marcação do <c>TermsMarkup</c> (com os campos). Nulo = sem termos (o documento sai como antes).</summary>
    public string? TermsText { get; set; }

    /// <summary>Termos montados e congelados na aprovação do aditivo (JSON dos blocos); depois disso o texto não muda.</summary>
    [AuditOnCreateOnly]
    public string? TermsFrozen { get; set; }

    public uint Version { get; set; }
}

/// <summary>Marco do acréscimo (<c>commercial.contract_amendment_milestones</c>): vira título a receber na aprovação.</summary>
public sealed class ContractAmendmentMilestone : Entity, IAuditable
{
    public Guid AmendmentId { get; init; }

    public int Sequence { get; init; }

    public string Description { get; init; } = string.Empty;

    public decimal Percent { get; init; }

    public decimal Amount { get; init; }

    public MilestoneTrigger Trigger { get; init; }

    public TriggerEvent? TriggerEvent { get; init; }

    /// <summary>Letra da etapa de Execução do gatilho <c>StageCompleted</c> (EXE-05a CA 1); nula nos outros gatilhos.</summary>
    public string? TriggerStageCode { get; init; }

    public DateOnly? DueDate { get; init; }

    public int? DaysAfterEvent { get; init; }
}

/// <summary>Redução de um título futuro (<c>commercial.contract_amendment_reductions</c>), revalidada no Finance.</summary>
public sealed class ContractAmendmentReduction : Entity, IAuditable
{
    public Guid AmendmentId { get; init; }

    public Guid ReceivableId { get; init; }

    public decimal NewAmount { get; init; }
}
