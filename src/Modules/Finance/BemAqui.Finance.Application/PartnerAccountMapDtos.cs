using BemAqui.Finance.Contracts;

namespace BemAqui.Finance.Application;

/// <summary>Situação de uma linha do mapa (INT-13 CA 1): o texto de cada uma é da tela.</summary>
public static class PartnerMapStatus
{
    /// <summary>Conta escolhida por uma pessoa.</summary>
    public const string Mapped = "mapped";

    /// <summary>Veio do plano padrão e ainda não foi conferido: "A confirmar com a contadora" (CA 8).</summary>
    public const string Suggested = "suggested";

    /// <summary>Proposta do plano padrão que ainda não foi salva; não vale para o aplicativo até alguém usá-la.</summary>
    public const string Proposal = "proposal";

    /// <summary>O aplicativo enviou e não havia mapa (CA 3).</summary>
    public const string Pending = "pending";

    /// <summary>Sem mapa e sem envio.</summary>
    public const string Empty = "empty";
}

/// <summary>Linha do mapa para a tela. <see cref="Id"/> existe quando a linha está salva; categoria nula é o mapa do tipo.</summary>
public sealed record PartnerMapRow(
    Guid? Id, PartnerMapPath Path, string LineType, string? Category, Guid? AccountId, string? AccountLabel, bool AccountInactive, Guid? CostCenterId, string? CostCenterLabel, bool CostCenterInactive,
    string Status, DateTimeOffset? PendingSince);

/// <summary>Chave de conta do aplicativo e a conta financeira ligada (CA 6b); <see cref="BankAccountId"/> nulo é chave pendente (o aplicativo enviou e não há conta).</summary>
public sealed record PartnerAccountKeyRow(Guid? Id, string AccountKey, Guid? BankAccountId, string? BankAccountLabel, bool BankAccountInactive, DateTimeOffset? PendingSince);

/// <summary>Categoria que aponta para conta de resultado em Título e em Fechamento (CA 5): o aviso "Risco de contar duas vezes".</summary>
public sealed record PartnerDoubleCount(string? Category);

/// <summary>O mapa inteiro de um aplicativo (INT-13 CA 1, 6, 6b e 8).</summary>
public sealed record PartnerAccountMapView(
    string ClientId, IReadOnlyList<PartnerMapRow> Rows, IReadOnlyList<PartnerAccountKeyRow> AccountKeys, Guid? DefaultCostCenterId, string? DefaultCostCenterLabel,
    bool HasProposals, bool NeedsConfirmation, DateTimeOffset? ConfirmedAt, IReadOnlyList<PartnerDoubleCount> DoubleCounts);

/// <summary>Salvar uma linha: <see cref="ConfirmDoubleCount"/> responde ao aviso do CA 5 (sem ele, a gravação que cria o risco é recusada).</summary>
public sealed record PartnerMapRuleInput(PartnerMapPath Path, string LineType, string? Category, Guid AccountId, Guid? CostCenterId, bool ConfirmDoubleCount = false);

public sealed record PartnerAccountKeyInput(string AccountKey, Guid BankAccountId);

public sealed record PartnerDefaultCostCenterInput(Guid CostCenterId);

/// <summary>Chave que faltou no mapa, como vai no 422 <c>account_mapping_missing</c> (CA 3).</summary>
public sealed record MissingMapKey(string Path, string Type, string? Category);
