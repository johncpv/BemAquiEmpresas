using System.Text.Json.Serialization;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>Parte do título por natureza (INT-08a CA 1b): <c>receita_propria</c> ou <c>repasse_terceiros</c>, com valor positivo de até 2 casas.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerReceivablePartBody(string? Nature, decimal Amount);

/// <summary>
/// Título a receber do aplicativo parceiro (<c>PUT /integration/receivables/{externalId}</c>, INT-08a, plano 4.3). Cliente obrigatório (já enviado por
/// <c>PUT /parties</c>); contrato opcional (já enviado por <c>PUT /contracts</c>). <c>Competence</c> em <c>AAAA-MM</c> (sem ela, o mês da emissão).
/// <c>Collection</c>: <c>erp</c> (o ERP emite boleto com Pix e aplica a régua) ou <c>none</c> (só o título). <c>Description</c> até 80 caracteres, sem dado pessoal.
/// Campo desconhecido é recusado; título já liquidado (<c>settlement</c>) não é aceito por esta versão da rota.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerReceivableBody(
    string? PartyExternalId, string? ContractExternalId, string? Category, string? Description, string? Competence, DateOnly? IssueDate, DateOnly? DueDate, decimal Amount,
    IReadOnlyList<PartnerReceivablePartBody>? Composition, string? Collection);

/// <summary>Cancelamento do título pelo aplicativo (<c>POST …/cancel</c>, CA 4): motivo obrigatório, até 200 caracteres, sem dado pessoal.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerReceivableCancelBody(string? Reason);

/// <summary>Parte vigente do título (natureza e valor), como o aplicativo mandou.</summary>
public sealed record PartnerReceivablePartView(string Nature, decimal Amount);

/// <summary>
/// Boleto com Pix mais recente do título (CA 1c): situação (<c>requested</c>, <c>issued</c>, <c>failed</c>, <c>paid</c>, <c>cancelled</c>, <c>expired</c>), valor,
/// vencimento, linha digitável, Pix copia e cola e o link do PDF (só com o boleto emitido). Sem o retorno do banco.
/// </summary>
public sealed record PartnerReceivableSlipView(string Status, decimal Amount, DateOnly DueDate, string? DigitableLine, string? PixCopyPaste, string? PdfUrl);

/// <summary>Nota fiscal ligada ao título (CA 1c). Sempre nula até a nota consolidada (FIS-07).</summary>
public sealed record PartnerReceivableInvoiceView(string Number, string Status);

/// <summary>
/// Título visto pelo aplicativo (CA 1c), sem id do ERP nem conta do plano. <c>Status</c>: <c>open</c>, <c>partially_paid</c>, <c>paid</c> ou <c>cancelled</c>.
/// <c>CollectionStatus</c>: <c>not_collected</c> (cobrança do aplicativo), <c>pending_setup</c> (pendente de configuração no ERP, com <c>CollectionMessage</c>),
/// <c>reissuing</c> (boleto antigo sendo cancelado para sair o novo) ou a situação do boleto. <c>Result</c> só vem na resposta do PUT: <c>created</c>, <c>updated</c>
/// ou <c>unchanged</c>.
/// </summary>
public sealed record PartnerReceivableView(
    string ExternalId, string Number, string PartyExternalId, string? ContractExternalId, string? Category, string Description, string Competence, DateOnly IssueDate,
    DateOnly DueDate, decimal Amount, IReadOnlyList<PartnerReceivablePartView> Composition, string Collection, string Status, bool Overdue, decimal PaidAmount, DateOnly? PaidOn,
    string CollectionStatus, string? CollectionMessage, PartnerReceivableSlipView? Slip, PartnerReceivableInvoiceView? Invoice, int Revision, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? CancelledAt, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Result = null);

/// <summary>Resultado do PUT.</summary>
public enum PartnerReceivableOutcome
{
    Created,
    Updated,
    Unchanged,
}
