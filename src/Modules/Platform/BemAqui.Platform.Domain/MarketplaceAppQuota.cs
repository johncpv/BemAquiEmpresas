using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>
/// Cota do aplicativo do ERP num canal (<c>catalog.marketplace_app_quotas</c>, MKT-00d1 CA 11): bloco de chamadas da janela de um minuto que uma conta de
/// qualquer empresa reservou para uso próximo; a soma dos blocos de uma janela nunca passa do limite do aplicativo. A linha de janela <see cref="ControlWindow"/>
/// guarda a pausa do aplicativo (muitas chamadas ou credencial do aplicativo recusada) até a tabela de aplicativos do catálogo (MKT-00b2) existir.
/// Sem dado de empresa nem credencial: só canal, janela e contagem. Dado da plataforma, sem auditoria por linha.
/// </summary>
public sealed class MarketplaceAppQuota : Entity
{
    public static readonly DateTimeOffset ControlWindow = DateTimeOffset.UnixEpoch;

    public required string Channel { get; init; }

    public required DateTimeOffset WindowStart { get; init; }

    public int Reserved { get; set; }

    public DateTimeOffset? PausedUntil { get; set; }

    public string? PauseReason { get; set; }

    /// <summary>Degrau da pausa escalonada do aplicativo (só na linha de controle): 0 = primeira pausa; cada repetição dentro do prazo sobe um degrau e dobra a duração.</summary>
    public int PauseLevel { get; set; }
}

/// <summary>
/// Recusa da credencial do aplicativo vista por uma empresa (<c>catalog.marketplace_app_refusals</c>, MKT-00d1 I-2): só canal, empresa e hora, nunca resposta do canal
/// nem credencial. O aplicativo só é pausado para todas quando empresas distintas em número suficiente recusam dentro da janela (corroboração).
/// </summary>
public sealed class MarketplaceAppRefusal : Entity
{
    public required string Channel { get; init; }

    public required Guid TenantId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }
}

/// <summary>
/// Erro da conta na renovação, visto por uma empresa (<c>catalog.marketplace_account_failures</c>, MKT-00b2 CA 11, disjuntor): só canal, empresa, conta e hora.
/// Muitas contas <b>diferentes</b> com erro num canal dentro da janela param as renovações daquele canal (o erro provavelmente não é das contas).
/// </summary>
public sealed class MarketplaceAccountFailure : Entity
{
    public required string Channel { get; init; }

    public required Guid TenantId { get; init; }

    /// <summary>Vendedor no canal (o disjuntor conta vendedores distintos, não contas: a mesma conta reconectada não conta duas vezes).</summary>
    public required string SellerId { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }
}
