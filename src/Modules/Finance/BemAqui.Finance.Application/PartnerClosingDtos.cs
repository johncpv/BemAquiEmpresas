using System.Text.Json.Serialization;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application;

/// <summary>Somas dos lotes de liquidação do aplicativo no mês (INT-14a): <c>recebimento</c>, <c>repasse_terceiros</c> e <c>taxa_gateway</c>.</summary>
public sealed record PartnerMonthCashTotals(decimal Received, decimal PassedThrough, decimal Fees);

/// <summary>
/// O que o fechamento confere com os lotes de liquidação (CA 5b e 6), implementado sobre os lotes da INT-14a (<see cref="PartnerSettlement.SettlementLedgerTotals"/>).
/// Sem lote do aplicativo no período, as duas conferências aparecem como "Sem lotes para conferir", sem recusar.
/// </summary>
public interface IPartnerSettlementTotals
{
    /// <summary>Somas do mês por tipo; null quando não há lotes para conferir.</summary>
    Task<PartnerMonthCashTotals?> MonthCashTotalsAsync(Guid appId, DateOnly competence, CancellationToken cancellationToken = default);

    /// <summary>Soma das recargas (<c>adiantamento_cliente</c>) de cada contrato, de sempre até o fim do mês da competência; null quando não há lotes para conferir.</summary>
    Task<IReadOnlyDictionary<string, decimal>?> AdvanceTopupsUntilAsync(Guid appId, IReadOnlyCollection<string> contractExternalIds, DateOnly competence,
        CancellationToken cancellationToken = default);
}

/// <summary>Resultado da entrada: o fechamento gravado (ou o mesmo, reenviado igual).</summary>
public sealed record PartnerClosingOutcome(Guid ClosingId, bool Created);

/// <summary>Somas por tipo (chave = tipo da linha), número de contratos e de linhas, e resultado.</summary>
public sealed record PartnerClosingTotalsView(IReadOnlyDictionary<string, decimal> ByType, int Contracts, int Lines, decimal Result);

public sealed record PartnerAdvancesView(decimal Opening, decimal Topups, decimal Consumed, decimal Closing, bool LedgerChecked);

/// <summary><c>cashCheck</c> informado e as somas dos lotes do mês na chegada (null quando não havia lotes para conferir).</summary>
public sealed record PartnerCashCheckView(decimal Received, decimal PassedThrough, decimal Fees, decimal? BatchReceived, decimal? BatchPassedThrough, decimal? BatchFees);

/// <summary>Aviso sem recusa (CA 6): <c>cash_in_transit</c> com o valor, <c>cash_check_unavailable</c> e <c>advances_ledger_unavailable</c>.</summary>
public sealed record PartnerClosingWarning(string Code, string Message, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null);

/// <summary>Totais de um contrato no fechamento, vistos pelo aplicativo: o <c>externalId</c> dele e o número legível do ERP.</summary>
public sealed record PartnerClosingContractView(string ContractExternalId, string Number, IReadOnlyDictionary<string, decimal> ByType, decimal Result, int Lines);

/// <summary>
/// Fechamento visto pelo aplicativo que o enviou (<c>GET /integration/period-closings/{externalId}</c>): nunca o id do ERP, conta, centro de custo nem nome. <c>Status</c>:
/// <c>awaiting_acceptance</c>, <c>accepted</c> ou <c>rejected</c>. <c>Outcome</c> só no <c>POST</c>: <c>created</c> ou <c>unchanged</c> (o mesmo corpo reenviado).
/// </summary>
public sealed record PartnerClosingView(
    string ExternalId, string Competence, string Status, DateTimeOffset ReceivedAt, PartnerClosingTotalsView Totals,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PartnerAdvancesView? CustomerAdvances,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PartnerCashCheckView? CashCheck,
    IReadOnlyList<PartnerClosingContractView> Contracts, IReadOnlyList<PartnerClosingWarning> Warnings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null);

// ---------- tela (Financeiro → Fechamentos do aplicativo) ----------

/// <summary>Uma linha da lista de fechamentos (CA 7): competência, situação e totais por tipo.</summary>
public sealed record PartnerClosingSummary(
    Guid Id, string ClientId, string AppName, string ExternalId, string Competence, PartnerClosingStatus Status, DateTimeOffset ReceivedAt, int LineCount, int ContractCount,
    decimal Revenue, decimal TaxDeductions, decimal PassThroughCosts, decimal Fees, decimal Adjustments, decimal Result, int WarningCount, bool AutoAccepted = false);

/// <summary>Tentativa recusada na chegada (CA 2), com os motivos por contrato.</summary>
public sealed record PartnerClosingRefusalView(Guid Id, string ClientId, string AppName, string ExternalId, string Competence, DateTimeOffset ReceivedAt, int LineCount,
    IReadOnlyList<PartnerClosingContractReasons> Reasons);

public sealed record PartnerClosingAppOption(string ClientId, string Name);

/// <summary>Lista da tela; <c>AutoAccept</c>: o parâmetro "Aceitar sozinho quando não há divergência" (INT-09b CA 3).</summary>
public sealed record PartnerClosingsPage(
    IReadOnlyList<PartnerClosingSummary> Closings, IReadOnlyList<PartnerClosingRefusalView> Refusals, IReadOnlyList<PartnerClosingAppOption> Apps, bool AutoAccept = false);

/// <summary>Situação de uma conferência do plano §5.3: <c>Ok</c>, <c>Warning</c> (aviso, sem recusa), <c>Unavailable</c> (ainda sem dado) ou <c>NotSent</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartnerClosingCheckState>))]
public enum PartnerClosingCheckState
{
    Ok,
    Warning,
    Unavailable,
    NotSent,
}

public sealed record PartnerClosingCheck(string Code, string Label, PartnerClosingCheckState State, string Message);

public sealed record PartnerClosingLineView(int Position, string Type, string? Category, decimal Amount, string? AdjustsCompetence, string AccountCode, string AccountName,
    string? CostCenterName, string? Memo);

public sealed record PartnerClosingContractDetail(
    string ContractExternalId, Guid ContractId, Guid? ProjectId, string ContractNumber, int LineCount, decimal Revenue, decimal TaxDeductions, decimal PassThroughCosts, decimal Fees,
    decimal Adjustments, decimal Result, decimal? AdvancesOpening, decimal? AdvancesTopups, decimal? AdvancesConsumed, decimal? AdvancesClosing, decimal? AdvancesLedger,
    IReadOnlyList<PartnerClosingLineView> Lines);

/// <summary>Detalhe do fechamento (CA 7): totais, conferências, adiantamentos, caixa e as linhas por contrato.</summary>
public sealed record PartnerClosingDetail(
    PartnerClosingSummary Summary, IReadOnlyList<PartnerClosingCheck> Checks, PartnerAdvancesView? CustomerAdvances, PartnerCashCheckView? CashCheck,
    IReadOnlyList<PartnerClosingWarning> Warnings, IReadOnlyList<PartnerClosingContractDetail> Contracts, PartnerClosingDecisionView? Decision = null,
    IReadOnlyList<PartnerClosingInactiveContract>? InactiveContracts = null);

/// <summary>
/// Decisão sobre o fechamento (INT-09b): quando, quem (nome do usuário; nulo no aceite automático), "Aceito automaticamente", o motivo da recusa, se o aceite confirmou
/// contrato não ativo e quantos lançamentos entraram no DRE.
/// </summary>
public sealed record PartnerClosingDecisionView(
    DateTimeOffset DecidedAt, string? DecidedByName, bool AutoAccepted, string? RejectionReason, bool InactiveContractsConfirmed, int Entries);
