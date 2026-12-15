using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>
/// Ligação entre o <c>externalId</c> de um aplicativo parceiro e o contrato externo do ERP (<c>commercial.contract_external_refs</c>, INT-07b, ADR 0058 §8): única por
/// <b>aplicativo + externalId</b> (<c>connected_apps.id</c>, sobrevive a reconectar). Guarda só código, datas e a categoria padrão (nenhum nome, documento ou contato; o
/// cliente é o <c>party_id</c> do contrato). Quem não tem a ligação nunca enxerga o contrato.
/// </summary>
[DocumentName("A ligação do contrato com o aplicativo")]
public sealed class ContractExternalRef : Entity, IAuditable
{
    public const int MaxExternalIdLength = 80;
    public const int MaxCategoryLength = 60;

    public Guid AppId { get; init; }

    public string ExternalId { get; init; } = string.Empty;

    public Guid ContractId { get; init; }

    /// <summary>Cliente pagador do contrato (um contrato por cliente pagador): a troca de cliente é recusada.</summary>
    public Guid PartyId { get; init; }

    /// <summary>Conexão que criou a ligação (trilha; a unicidade é pelo aplicativo).</summary>
    public Guid ConnectionId { get; init; }

    /// <summary>Início da vigência informada pelo aplicativo.</summary>
    public DateOnly StartsOn { get; set; }

    public DateOnly? EndsOn { get; set; }

    /// <summary>Categoria padrão das linhas do contrato (chave do mapa de contas, INT-13); código do aplicativo.</summary>
    public string? Category { get; set; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Acordo comercial vigente do contrato externo (<c>commercial.contract_external_agreements</c>, INT-07b CA 0): referência (código do aplicativo), início e fim. Só inclusão:
/// o acordo novo vale dali em diante e o anterior fica no histórico, com a data em que foi substituído.
/// </summary>
[DocumentName("O acordo comercial do contrato")]
public sealed class ContractExternalAgreement : Entity, IAuditable
{
    public const int MaxReferenceLength = 80;

    public Guid RefId { get; init; }

    public int Sequence { get; init; }

    public string Reference { get; init; } = string.Empty;

    public DateOnly? StartsOn { get; init; }

    public DateOnly? EndsOn { get; init; }

    public DateTimeOffset RecordedAt { get; init; }

    /// <summary>Quando o acordo seguinte passou a valer; nulo = o vigente.</summary>
    public DateTimeOffset? SupersededAt { get; set; }
}
