using BemAqui.SharedKernel;

namespace BemAqui.Parties.Domain;

/// <summary>Como o <c>externalId</c> do aplicativo chegou ao cadastro: o ERP criou o terceiro ou ligou a um que já existia pelo documento.</summary>
public enum PartyLinkOrigin
{
    Created,
    Matched,
}

/// <summary>
/// Ligação entre o <c>externalId</c> de um aplicativo e o terceiro do ERP (INT-07a, ADR 0058 §8): única por <b>aplicativo + externalId</b>
/// (<c>connected_apps.id</c>, sobrevive a reconectar). Guarda só a ligação: nenhum nome, documento ou contato vai para esta tabela, então o dado pessoal
/// continua num lugar só (o cadastro) e a anonimização do terceiro vale para a ligação também. Quem não tem a ligação nunca enxerga o cadastro.
/// </summary>
public sealed class PartyExternalRef : Entity, IAuditable
{
    public const int MaxExternalIdLength = 80;

    public Guid AppId { get; init; }

    public string ExternalId { get; init; } = string.Empty;

    public Guid PartyId { get; init; }

    public PartyLinkOrigin Origin { get; init; }

    /// <summary>Conexão que criou a ligação (trilha; a unicidade é pelo aplicativo).</summary>
    public Guid ConnectionId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
