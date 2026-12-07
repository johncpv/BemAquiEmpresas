using BemAqui.SharedKernel;

namespace BemAqui.Finance.Contracts;

/// <summary>Tipos dos avisos de título do aplicativo parceiro (INT-10, ADR 0058 §14, catálogo de avisos v1).</summary>
public static class PartnerReceivableNoticeTypes
{
    /// <summary>Título criado (cobrança do aplicativo) ou boleto emitido (cobrança do ERP); de novo quando a baixa é estornada.</summary>
    public const string Issued = "receivable.issued";

    /// <summary>Título quitado, pelo banco ou por baixa manual.</summary>
    public const string Settled = "receivable.settled";

    /// <summary>Passou do vencimento sem quitação: um por título, vencimento e ciclo (a baixa estornada abre outro ciclo).</summary>
    public const string Overdue = "receivable.overdue";

    /// <summary>Título cancelado, pelo aplicativo ou no ERP.</summary>
    public const string Cancelled = "receivable.cancelled";

    public static readonly IReadOnlyList<string> All = [Issued, Settled, Overdue, Cancelled];
}

/// <summary>
/// Mudança de um título de aplicativo que vira aviso <c>receivable.*</c> (INT-10 CA 1 a 3): publicado pelo Finance na mesma transação da mudança (outbox), com a foto
/// do título naquele momento. Só códigos, valores e datas: o <c>externalId</c> e o número são códigos, nunca texto livre ou dado pessoal (ADR 0037 §2).
/// <paramref name="AppId"/> é o aplicativo dono (<c>identity.connected_apps.id</c>): só a inscrição dele recebe.
/// </summary>
public sealed record PartnerReceivableNoticeRaised(
    string Type,
    Guid AppId,
    Guid ReceivableId,
    string ExternalId,
    string Number,
    string Status,
    decimal Amount,
    DateOnly? DueDate,
    DateOnly? PaidOn,
    Guid PartyId,
    DateTimeOffset OccurredAt) : IIntegrationEvent;

/// <summary>
/// Avisos da operação do aplicativo que esperou aprovação (INT-18 CA 9 e 29, D12 pendente de confirmação do PO): só a recusa e a "não executada" têm tipo novo; a
/// aprovada executa e emite os <c>receivable.*</c> de sempre.
/// </summary>
public static class PartnerOperationNoticeTypes
{
    public const string Rejected = "receivable.operation_rejected";

    public const string NotExecuted = "receivable.operation_not_executed";

    public static readonly IReadOnlyList<string> All = [Rejected, NotExecuted];
}

/// <summary>
/// A operação do aplicativo foi recusada por pessoa ou não pôde ser executada na aprovação (INT-18 CA 9): vai só ao aplicativo dono (<paramref name="AppId"/>), com o
/// <c>pendingOperationId</c>, o <c>externalId</c> do título, o resultado e um código (<c>not_recognized</c>, <c>duplicate</c>, <c>wrong_amount</c>, <c>other</c> na
/// recusa; o código do erro na não executada). Nunca o nome de quem decidiu nem o motivo livre.
/// </summary>
public sealed record PartnerOperationDecided(string Type, Guid AppId, Guid OperationId, string ExternalId, string Result, string? Reason, DateTimeOffset OccurredAt)
    : IIntegrationEvent;
