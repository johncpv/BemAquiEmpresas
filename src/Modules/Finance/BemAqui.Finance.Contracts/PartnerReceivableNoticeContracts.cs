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
