using BemAqui.Finance.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>
/// Linha do mapa de contas do aplicativo parceiro (<c>finance.partner_account_rules</c>, INT-13): caminho + tipo + categoria → conta e centro de custo.
/// Categoria vazia é o mapa do tipo. Única por aplicativo, caminho, tipo e categoria. <see cref="IsSuggested"/> marca o que veio do plano padrão e ainda
/// não foi conferido (CA 8).
/// </summary>
public sealed class PartnerAccountRule : Entity, IAuditable
{
    public string ClientId { get; init; } = string.Empty;

    public PartnerMapPath Path { get; init; }

    public string LineType { get; init; } = string.Empty;

    /// <summary>Vazia no mapa do tipo (nunca nula, para o índice único).</summary>
    public string Category { get; init; } = string.Empty;

    public Guid AccountId { get; set; }

    public Guid? CostCenterId { get; set; }

    public bool IsSuggested { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Chave de conta do parceiro ligada a uma conta financeira do ERP (<c>finance.partner_account_keys</c>, CA 6b).</summary>
public sealed class PartnerAccountKey : Entity, IAuditable
{
    public string ClientId { get; init; } = string.Empty;

    public string AccountKey { get; init; } = string.Empty;

    public Guid BankAccountId { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Uma linha por aplicativo (<c>finance.partner_account_settings</c>): centro de custo padrão (CA 6) e a conferência do mapa sugerido (CA 8).</summary>
public sealed class PartnerAccountSettings : Entity, IAuditable
{
    public string ClientId { get; init; } = string.Empty;

    public Guid? DefaultCostCenterId { get; set; }

    /// <summary>Quando o mapa sugerido foi trazido do plano padrão; null se nunca foi.</summary>
    public DateTimeOffset? SuggestedAt { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }

    public Guid? ConfirmedBy { get; set; }

    /// <summary>
    /// Prazo, em dias úteis, para o lote de um dia chegar antes de virar "Falta o lote de dd/mm" na saúde e na pauta (INT-15 CA 2); null = o padrão (2).
    /// </summary>
    public int? MissingBatchBusinessDays { get; set; }

    /// <summary>
    /// Teto de baixas automáticas do aplicativo (INT-18 CA 1 e 6): ligado por padrão (falha fechada). Desligado, as baixas passam direto como antes; o cancelamento
    /// acima da alçada continua aguardando aprovação (CA 3).
    /// </summary>
    public bool LimitEnabled { get; set; } = true;

    /// <summary>Baixas por dia (dia de São Paulo); null = o teto ainda não nasceu (vale o padrão do tenant, D8).</summary>
    public int? LimitDailyCount { get; set; }

    /// <summary>Valor total por dia; null = o padrão do tenant.</summary>
    public decimal? LimitDailyAmount { get; set; }

    /// <summary>Valor máximo de uma baixa; null = o padrão do tenant.</summary>
    public decimal? LimitSingleAmount { get; set; }

    /// <summary>
    /// Aplicativo já conectado antes da INT-18 (CA 31): o teto só vale a partir deste dia (15 dias depois do aviso no CHANGELOG); null = vale já. Ao nascer, o teto
    /// desses aplicativos é o maior entre o padrão do tenant e 2 × p95 do histórico.
    /// </summary>
    public DateOnly? LimitStartsOn { get; set; }

    /// <summary>Última alteração do teto por pessoa.</summary>
    public DateTimeOffset? LimitChangedAt { get; set; }

    public Guid? LimitChangedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>O que o aplicativo enviou e não tinha mapa (<c>finance.partner_account_pending</c>, CA 3 e 6b): sem valor, sem dado pessoal, só as chaves.</summary>
public sealed class PartnerAccountPending : Entity
{
    public const string KindLine = "line";
    public const string KindAccountKey = "account_key";

    public string ClientId { get; init; } = string.Empty;

    public string Kind { get; init; } = KindLine;

    /// <summary>Caminho da linha; vazio na chave de conta.</summary>
    public string Path { get; init; } = string.Empty;

    public string LineType { get; init; } = string.Empty;

    public string Category { get; init; } = string.Empty;

    public string AccountKey { get; init; } = string.Empty;

    public DateTimeOffset FirstSeenAt { get; init; }

    public DateTimeOffset LastSeenAt { get; set; }
}
