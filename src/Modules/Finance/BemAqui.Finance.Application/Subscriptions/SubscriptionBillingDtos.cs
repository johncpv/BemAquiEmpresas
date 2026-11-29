using System.Text.Json.Serialization;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application;

/// <summary>Chip da tela "Cobranças de assinaturas" (REC-01b): Gerado, Boleto enviado, Sem boleto, Paga, Cortesia, Em atraso.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionInvoiceChip>))]
public enum SubscriptionInvoiceChip
{
    Generated,
    Billed,
    NoSlip,
    Paid,
    Courtesy,
    Overdue,

    /// <summary>REC-01c: competência coberta por título lançado à mão (o ERP não gera outro).</summary>
    Migrated,
}

/// <summary>"Gerar competência agora" (REC-01c CA 8): a assinatura ativa e o mês (qualquer dia do mês).</summary>
public sealed record GenerateCompetenceInput(Guid SubscriptionId, DateOnly Competence);

/// <summary>Cobrança gerada pelo "Gerar competência agora": a linha, o título (nulo na cortesia) e a confirmação.</summary>
public sealed record GeneratedCompetence(Guid InvoiceId, DateOnly Competence, Guid? ReceivableId, string Message);

/// <summary>Filtros da lista: cliente, mês da competência (qualquer dia do mês) e só as sem boleto.</summary>
public sealed record SubscriptionInvoiceQuery(Guid? PartyId, DateOnly? Competence, bool? PendingOnly);

/// <summary>
/// Linha da lista: a cobrança da competência, o título e o motivo da falha (sem documento nem e-mail do cliente). <c>ManualBilling</c>: cobrança automática
/// desligada e o título ainda sem boleto (a tela oferece "Emitir boleto").
/// </summary>
public sealed record SubscriptionInvoiceRow(
    Guid Id, Guid SubscriptionId, Guid PartyId, string? PartyName, DateOnly Competence, SubscriptionInvoiceKind Kind, SubscriptionInvoiceStatus Status, SubscriptionInvoiceChip Chip,
    decimal Amount, DateOnly DueDate, Guid? ReceivableId, string? ReceivableNumber, string? Description, ReceivableStatus? ReceivableStatus, decimal? Balance, string? BillingError,
    int Attempts, bool Exhausted, DateTimeOffset? NoticeSentAt, bool ManualBilling, uint Version);

/// <summary>
/// Alerta "N assinaturas sem boleto" (CA 8): sem boleto (todas), com as tentativas esgotadas, as que esperam "Emitir boleto" porque a cobrança automática
/// está desligada (revisão da REC-01b), e se o tenant já tem alguma cobrança (CA 13).
/// </summary>
public sealed record SubscriptionBillingSummary(int Pending, int Exhausted, int AwaitingManual, bool HasInvoices);

/// <summary>"Enviar sem boleto": só com <c>confirm = true</c> (a tela pergunta antes).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubscriptionNoticeInput(bool Confirm);

/// <summary>Resultado das ações da tela, com o verbo da confirmação ("Enviado", "Emissão pedida").</summary>
public sealed record SubscriptionInvoiceActionResult(SubscriptionInvoiceRow Invoice, string Message);
