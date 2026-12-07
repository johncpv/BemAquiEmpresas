using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>
/// Consumo do teto de baixas automáticas do aplicativo num dia de São Paulo (<c>finance.partner_limit_usage</c>, INT-18 CA 12 e 13): uma linha por aplicativo e dia.
/// A conferência e a reserva são um <c>UPDATE … WHERE count + 1 &lt;= limite AND amount + valor &lt;= limite</c> na mesma transação da gravação da operação (nunca
/// leitura seguida de escrita): se a gravação falha, a reserva volta junto. O estorno não devolve consumo (CA 14). Alto volume: não é auditada linha a linha; a
/// própria linha é o resumo do dia.
/// </summary>
public sealed class PartnerLimitUsage : Entity
{
    public string ClientId { get; init; } = string.Empty;

    /// <summary>Dia de São Paulo.</summary>
    public DateOnly Day { get; init; }

    public int Count { get; set; }

    public decimal Amount { get; set; }

    /// <summary>O consumo passou de 80% do teto (contagem ou valor) neste dia (CA 19): os dias marcados no mês contam para o aviso.</summary>
    public bool Near { get; set; }
}

/// <summary>Tipo da operação do aplicativo que conta no teto (CA 2) ou que espera aprovação.</summary>
public static class PartnerOperationKinds
{
    /// <summary>Baixa de título (existente ou criado já liquidado, INT-08b CA 1 e 3).</summary>
    public const string Settle = "settle";

    /// <summary>Cancelamento de título (INT-08a D19).</summary>
    public const string Cancel = "cancel";

    /// <summary>Redução do valor do título (conta a diferença).</summary>
    public const string Reduce = "reduce";

    public static readonly IReadOnlyList<string> All = [Settle, Cancel, Reduce];
}

/// <summary>Situação da operação do aplicativo que espera uma pessoa (CA 7 e 8).</summary>
public static class PartnerOperationStatuses
{
    public const string Pending = "pending_approval";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string NotExecuted = "not_executed";

    public static readonly IReadOnlyList<string> All = [Pending, Approved, Rejected, NotExecuted];
}

/// <summary>Por que a operação ficou aguardando (contrato <c>reason</c>).</summary>
public static class PartnerOperationReasons
{
    public const string DailyCount = "daily_count";
    public const string DailyAmount = "daily_amount";
    public const string SingleAmount = "single_amount";

    /// <summary>Cancelamento acima da alçada do tenant (<c>finance.cancel_approval_amount</c>): sempre aguarda, com o teto ligado ou não (CA 3).</summary>
    public const string ApprovalThreshold = "approval_threshold";

    /// <summary>O título já tem outra operação aguardando (CA 26).</summary>
    public const string TitlePending = "title_pending";

    /// <summary>Recebimento diferente num título cujo recebimento anterior foi recusado (CA 23).</summary>
    public const string AfterRejection = "after_rejection";

    public static readonly IReadOnlyList<string> All = [DailyCount, DailyAmount, SingleAmount, ApprovalThreshold, TitlePending, AfterRejection];
}

/// <summary>Código da recusa que vai ao parceiro (CA 9); o texto livre fica interno.</summary>
public static class PartnerRejectCodes
{
    public const string NotRecognized = "not_recognized";
    public const string Duplicate = "duplicate";
    public const string WrongAmount = "wrong_amount";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [NotRecognized, Duplicate, WrongAmount, Other];
}

/// <summary>
/// Operação do aplicativo aguardando aprovação (<c>finance.partner_pending_operations</c>, INT-18 CA 7 a 10 e 23 a 27): a baixa, o cancelamento ou a redução que
/// passou do teto (ou o cancelamento acima da alçada) fica gravada com o corpo enviado; nada muda no título até uma pessoa com <c>finance.approve</c> aprovar, e então
/// a operação roda como se tivesse chegado agora. Uma pendente por aplicativo, título e tipo (índice único parcial). Guarda só códigos, valores e o corpo do
/// próprio aplicativo (que já não tem dado pessoal, INT-08a); o motivo livre da recusa é interno.
/// </summary>
[DocumentName("A operação do aplicativo")]
public sealed class PartnerPendingOperation : Entity, IAuditable, IConcurrencyVersioned
{
    public const int MaxNoteLength = 300;

    public Guid AppId { get; init; }

    public string ClientId { get; init; } = string.Empty;

    public string AppName { get; init; } = string.Empty;

    /// <summary>Conexão que enviou: a aprovação confere de novo se ela ainda vale (CA 24).</summary>
    public Guid ConnectionId { get; init; }

    public Guid GrantorId { get; init; }

    public string ExternalId { get; init; } = string.Empty;

    public Guid PartnerReceivableId { get; init; }

    public Guid ReceivableId { get; init; }

    /// <summary><see cref="PartnerOperationKinds"/>.</summary>
    public string Kind { get; init; } = PartnerOperationKinds.Settle;

    /// <summary>O título nasceu com esta baixa (INT-08b CA 1): o título foi criado em aberto e a baixa espera. Aprovar exige também <c>finance.create</c>.</summary>
    public bool CreatesTitle { get; init; }

    /// <summary><see cref="PartnerOperationStatuses"/>.</summary>
    public string Status { get; set; } = PartnerOperationStatuses.Pending;

    /// <summary><see cref="PartnerOperationReasons"/>.</summary>
    public string Reason { get; init; } = PartnerOperationReasons.DailyCount;

    /// <summary>Valor da operação: o da baixa, o do título cancelado ou a diferença da redução.</summary>
    public decimal Amount { get; init; }

    /// <summary>Conta financeira da baixa (do mapa do aplicativo, na chegada) e a data paga: o fechamento da conciliação confere (CA 28).</summary>
    public Guid? BankAccountId { get; init; }

    public DateOnly? PaidOn { get; init; }

    /// <summary>Competência do título: o aceite do fechamento confere (CA 28).</summary>
    public DateOnly Competence { get; init; }

    /// <summary>Corpo enviado (JSON), executado de novo na aprovação.</summary>
    public string Body { get; init; } = string.Empty;

    /// <summary>Impressão do corpo: o reenvio igual devolve a mesma operação (CA 10 e 23).</summary>
    public string BodyHash { get; init; } = string.Empty;

    public DateTimeOffset RequestedAt { get; init; }

    public DateTimeOffset? DecidedAt { get; set; }

    public Guid? DecidedBy { get; set; }

    /// <summary>Texto da trilha: "Aplicativo X, aprovado por Y" (CA 24).</summary>
    public string? DecisionText { get; set; }

    /// <summary>Código da recusa (<see cref="PartnerRejectCodes"/>), o único que vai ao parceiro.</summary>
    public string? RejectCode { get; set; }

    /// <summary>Motivo livre da recusa ou o erro da execução (não executada): interno, nunca vai ao parceiro.</summary>
    public string? Note { get; set; }

    /// <summary>Código do erro da regra que impediu a execução (não executada): vai ao parceiro (é um código do contrato).</summary>
    public string? NotExecutedCode { get; set; }

    public uint Version { get; set; }
}

/// <summary>Quem alterou o teto do aplicativo e quando (<c>finance.partner_limit_changes</c>, D13): base da segregação de 24 h e da tendência.</summary>
public sealed class PartnerLimitChange : Entity
{
    public string ClientId { get; init; } = string.Empty;

    public Guid ChangedBy { get; init; }

    public DateTimeOffset ChangedAt { get; init; }

    public string Summary { get; init; } = string.Empty;
}
