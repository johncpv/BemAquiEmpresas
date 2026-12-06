using System.Text.Json.Serialization;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application.PartnerSettlement;

/// <summary>
/// Linha do lote de liquidação (INT-14a, plano 4.3): tipo, valor somado e quantos movimentos ele resume. Contrato, categoria e <c>memo</c> (até 80 caracteres, sem dado
/// pessoal) são opcionais; <c>adiantamento_cliente</c> exige contrato. <c>receivableExternalIds</c> só em <c>recebimento</c>; <c>counterAccountKey</c> só em
/// <c>transferencia</c>. Campo desconhecido é recusado.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerSettlementLineBody(
    string? Type, decimal Amount, int? Count = null, string? ContractExternalId = null, string? Category = null, string? Memo = null,
    IReadOnlyList<string>? ReceivableExternalIds = null, string? CounterAccountKey = null);

/// <summary>Totais informados pelo aplicativo (CA 2): entradas, saídas (positivo), líquido e quantidade de linhas.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerSettlementTotals(decimal In, decimal Out, decimal Net, int Lines);

/// <summary>Lote de liquidação de um dia numa conta (<c>POST /integration/settlement-batches</c>, INT-14a).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerSettlementBatchBody(
    string? ExternalId, string? AccountKey, DateOnly? Date, IReadOnlyList<PartnerSettlementLineBody>? Lines, PartnerSettlementTotals? Totals);

/// <summary>Linha vista pelo aplicativo: o que ele mandou e se o lançamento dela já foi conciliado com o extrato.</summary>
public sealed record PartnerSettlementLineView(
    string Type, decimal Amount, int Count, string? ContractExternalId, string? Category, string? Memo, IReadOnlyList<string> ReceivableExternalIds, string? CounterAccountKey,
    bool Reconciled);

/// <summary>
/// Lote visto pelo aplicativo (sem id do ERP nem conta do plano). <c>Status</c>: <c>received</c>, <c>partially_reconciled</c> ou <c>reconciled</c>. <c>Result</c> só vem na
/// resposta do POST: <c>created</c>, <c>replaced</c> ou <c>unchanged</c>.
/// </summary>
public sealed record PartnerSettlementBatchView(
    string ExternalId, string AccountKey, DateOnly Date, string Status, int Revision, DateTimeOffset ReceivedAt, DateTimeOffset? ReplacedAt, PartnerSettlementTotals Totals,
    IReadOnlyList<PartnerSettlementLineView> Lines, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Result = null);

/// <summary>Resultado do recebimento do lote.</summary>
public enum SettlementBatchOutcome
{
    Created,
    Replaced,
    Unchanged,
}

/// <summary>
/// Lote na tela Financeiro → Liquidações do aplicativo (CA 8). INT-14b CA 6: <see cref="GatewayWithoutStatement"/> diz que a conta é de gateway e não tem extrato no dia
/// (o lote pode ser "Conferido sem extrato" por quem aprova); a conferência, com o motivo.
/// </summary>
public sealed record SettlementBatchRow(
    Guid Id, string AppName, string ExternalId, Guid BankAccountId, string BankAccountName, DateOnly Date, decimal TotalIn, decimal TotalOut, decimal Net, int LineCount,
    SettlementBatchStatus Status, int Revision, DateTimeOffset ReceivedAt, DateTimeOffset? ReplacedAt, DateTimeOffset? CheckedWithoutStatementAt, string? CheckedWithoutStatementReason,
    bool GatewayWithoutStatement, uint Version);

/// <summary>
/// Linha do lote na tela: tipo, valor, efeito na conta, contrato, categoria, conta do plano e centro de custo, se já foi conciliada e se mudou na última substituição
/// (<see cref="Changed"/>: voltou a pendente, CA 5). INT-14b: <see cref="Partial"/> quando parte das linhas do extrato já foi ligada ao lançamento (grupo parcial).
/// </summary>
public sealed record SettlementBatchLineRow(
    Guid Id, int Sequence, string Type, string TypeLabel, decimal Amount, decimal Effect, int Count, string? ContractExternalId, string? Category, string? Memo,
    string? AccountName, string? CostCenterName, string? CounterAccountName, bool Reconciled, bool Changed, bool Partial);

public sealed record SettlementBatchDetail(SettlementBatchRow Batch, IReadOnlyList<SettlementBatchLineRow> Lines);

/// <summary>Saldo de adiantamentos (recargas pré-pagas) por contrato, acumulado dos lotes vigentes (CA 2b; conferido pelo fechamento, INT-09b).</summary>
public sealed record PartnerAdvanceBalance(string ContractExternalId, decimal Balance);

/// <summary>INT-14b CA 6: "Conferido sem extrato" com o motivo (até 200 caracteres) e a versão do lote que a tela abriu.</summary>
public sealed record CheckWithoutStatementInput(string? Reason, uint Version);

/// <summary>INT-14b: desfazer a conferência sem extrato, com a versão do lote que a tela abriu.</summary>
public sealed record UncheckWithoutStatementInput(uint Version);
