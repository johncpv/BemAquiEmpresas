using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>
/// Um usuário de teste criado pela plataforma na conta do dono do aplicativo (<c>catalog.marketplace_test_users</c>, MKT-000b1). O canal devolve a senha uma
/// única vez e não lista os usuários depois: aqui fica só o que a lista "usuários de teste criados" mostra (canal, id e apelido no canal, tipo, quando e quem).
/// <b>A senha nunca é gravada.</b> O limite do canal é contado por aqui; "Tirar da lista" (o canal removeu o usuário) só marca <see cref="RemovedAt"/>.
/// </summary>
public sealed class MarketplaceTestUser : Entity
{
    public const string Seller = "seller";
    public const string Buyer = "buyer";

    /// <summary>Tamanho do id no canal (o mesmo do vendedor no índice).</summary>
    public const int ExternalIdMax = 40;

    /// <summary>Tamanho do apelido (o mesmo do apelido do vendedor).</summary>
    public const int NicknameMax = 80;

    public const string ChannelUserIndex = "ux_marketplace_test_users_channel_user";
    public const string StartIndex = "ux_marketplace_test_users_start";

    public static bool IsKind(string? value) => value is Seller or Buyer;

    public required string Channel { get; init; }

    /// <summary>Id do usuário de teste no canal; nulo enquanto a criação está reservada (antes da resposta do canal).</summary>
    public string? ExternalUserId { get; set; }

    public string? Nickname { get; set; }

    /// <summary>Id, no canal, da conta dona do aplicativo que criou o usuário: o limite do canal é contado por dona. Nulo só na reserva da primeira criação.</summary>
    public string? OwnerId { get; set; }

    /// <summary>Quando o canal confirmou a criação; nulo = reservada (a vaga já conta no limite).</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Vendedor (<see cref="Seller"/>) ou comprador (<see cref="Buyer"/>): escolhido por quem criou; o canal não distingue.</summary>
    public required string Kind { get; init; }

    /// <summary>SHA-256 do início da autorização que criou o usuário (uso único: um início cria no máximo um usuário de teste).</summary>
    public required string StartHash { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid CreatedByAdminId { get; init; }

    /// <summary>Tirado da lista (o canal removeu o usuário por falta de uso): deixa de contar no limite. Nunca apagado.</summary>
    public DateTimeOffset? RemovedAt { get; set; }

    public Guid? RemovedByAdminId { get; set; }
}
