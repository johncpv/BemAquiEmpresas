using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>Situação do fechamento de competência do aplicativo (plano §5.2): chega "Aguardando aceite"; aceitar e recusar são da INT-09b.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<PartnerClosingStatus>))]
public enum PartnerClosingStatus
{
    AwaitingAcceptance,
    Accepted,
    Rejected,
}

/// <summary>
/// Fechamento de competência enviado pelo aplicativo parceiro (<c>finance.partner_period_closings</c>, INT-09a, ADR 0058 e plano §4.3): o resultado do mês por contrato,
/// já conferido pelo ERP na chegada. Só existe o fechamento <b>válido</b>; o recusado na entrada fica em <see cref="PartnerClosingRefusal"/>. Único por aplicativo e
/// <c>externalId</c> (uma tentativa por <c>externalId</c>). Nada daqui entra no DRE antes do aceite (INT-09b). Os valores são do aplicativo, com 2 casas.
/// </summary>
public sealed class PartnerPeriodClosing : Entity, IAuditable
{
    public const int MaxExternalIdLength = 80;

    /// <summary><c>connected_apps.id</c> do aplicativo que enviou (vem do token): a chave do isolamento entre aplicativos.</summary>
    public Guid AppId { get; init; }

    /// <summary><c>client_id</c> do aplicativo (o do mapa de contas, INT-13) e o nome dele na chegada, para a tela.</summary>
    public string ClientId { get; init; } = string.Empty;

    public string AppName { get; init; } = string.Empty;

    public Guid ConnectionId { get; init; }

    public string ExternalId { get; init; } = string.Empty;

    /// <summary>Primeiro dia do mês da competência (mês calendário).</summary>
    public DateOnly Competence { get; init; }

    public PartnerClosingStatus Status { get; set; } = PartnerClosingStatus.AwaitingAcceptance;

    /// <summary>SHA-256 do corpo normalizado: o mesmo <c>externalId</c> com outro corpo é 409.</summary>
    public string BodyHash { get; init; } = string.Empty;

    public DateTimeOffset ReceivedAt { get; init; }

    public int LineCount { get; init; }

    public int ContractCount { get; init; }

    public decimal Revenue { get; init; }

    public decimal TaxDeductions { get; init; }

    public decimal PassThroughCosts { get; init; }

    public decimal Fees { get; init; }

    /// <summary>Soma das linhas <c>ajuste</c>, com sinal.</summary>
    public decimal Adjustments { get; init; }

    /// <summary>Receita − deduções − repasses − taxas + ajustes.</summary>
    public decimal Result { get; init; }

    /// <summary>Saldo de adiantamentos (carteiras) no total, quando o aplicativo envia <c>totals.customerAdvances</c>.</summary>
    public decimal? AdvancesOpening { get; init; }

    public decimal? AdvancesTopups { get; init; }

    public decimal? AdvancesConsumed { get; init; }

    public decimal? AdvancesClosing { get; init; }

    /// <summary>True quando o saldo foi comparado com o acumulado dos lotes; false quando os lotes ainda não existiam para conferir.</summary>
    public bool AdvancesLedgerChecked { get; init; }

    /// <summary><c>cashCheck</c> do aplicativo: recebido, repassado e taxas do mês.</summary>
    public decimal? CashReceived { get; init; }

    public decimal? CashPassedThrough { get; init; }

    public decimal? CashFees { get; init; }

    /// <summary>Somas dos lotes do mês no ERP na chegada (null quando não havia lotes para conferir).</summary>
    public decimal? BatchReceived { get; init; }

    public decimal? BatchPassedThrough { get; init; }

    public decimal? BatchFees { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Totais de um contrato no fechamento (<c>finance.partner_period_closing_contracts</c>), com o contrato do ERP resolvido na chegada.</summary>
public sealed class PartnerPeriodClosingContract : Entity
{
    public Guid ClosingId { get; init; }

    public string ContractExternalId { get; init; } = string.Empty;

    public Guid ContractId { get; init; }

    public Guid? ProjectId { get; init; }

    /// <summary>Número legível do contrato no ERP (CTR-…) na chegada.</summary>
    public string ContractNumber { get; init; } = string.Empty;

    public int LineCount { get; init; }

    public decimal Revenue { get; init; }

    public decimal TaxDeductions { get; init; }

    public decimal PassThroughCosts { get; init; }

    public decimal Fees { get; init; }

    public decimal Adjustments { get; init; }

    public decimal Result { get; init; }

    public decimal? AdvancesOpening { get; init; }

    public decimal? AdvancesTopups { get; init; }

    public decimal? AdvancesConsumed { get; init; }

    public decimal? AdvancesClosing { get; init; }

    /// <summary>Saldo que o ERP calculou pelos lotes (null quando não havia lotes para conferir).</summary>
    public decimal? AdvancesLedger { get; init; }
}

/// <summary>
/// Linha do fechamento (<c>finance.partner_period_closing_lines</c>): contrato, tipo, valor e a conta e o centro de custo do mapa (INT-13) <b>na chegada</b>; mudar o
/// mapa depois não reclassifica o que já entrou. Sem dado pessoal: o <c>memo</c> é recusado com CPF, CNPJ, e-mail, telefone ou chave Pix.
/// </summary>
public sealed class PartnerPeriodClosingLine : Entity
{
    public Guid ClosingId { get; init; }

    public int Position { get; init; }

    public string ContractExternalId { get; init; } = string.Empty;

    public Guid ContractId { get; init; }

    public string LineType { get; init; } = string.Empty;

    /// <summary>Vazia quando a linha não tem categoria.</summary>
    public string Category { get; init; } = string.Empty;

    public decimal Amount { get; init; }

    /// <summary>Só em <c>ajuste</c>: primeiro dia do mês da competência corrigida.</summary>
    public DateOnly? AdjustsCompetence { get; init; }

    public Guid AccountId { get; init; }

    public Guid? CostCenterId { get; init; }

    public string? Memo { get; init; }
}

/// <summary>
/// Fechamento recusado na chegada (<c>finance.partner_closing_refusals</c>, INT-09a CA 2): nada dele vale como fechamento; fica a tentativa com os motivos por contrato,
/// para a tela e para a saúde da integração (INT-15). Os motivos são só códigos e <c>externalId</c> do aplicativo (sem valor de cliente, sem dado pessoal).
/// </summary>
public sealed class PartnerClosingRefusal : Entity, IAuditable
{
    public Guid AppId { get; init; }

    public string ClientId { get; init; } = string.Empty;

    public string AppName { get; init; } = string.Empty;

    public string ExternalId { get; init; } = string.Empty;

    public DateOnly Competence { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public int LineCount { get; init; }

    /// <summary>JSON <c>[{ "contractExternalId": "…" | null, "codes": ["…"] }]</c>.</summary>
    public string Reasons { get; init; } = "[]";
}
