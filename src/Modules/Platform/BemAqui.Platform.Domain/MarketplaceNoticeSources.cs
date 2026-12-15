using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>
/// Origens confiáveis dos avisos de um canal (<c>catalog.marketplace_notice_sources</c>, MKT-00c3): a lista de IPs e faixas (IPv4, IPv6 ou CIDR) de onde o
/// canal manda os avisos. Vale para todas as empresas daquele canal. Só o operador da plataforma edita, com o 2FA no ato; cada mudança é auditada no catálogo.
/// Lista vazia (ou ausente) mantém a recepção dos avisos do canal desligada em produção. Sem dado pessoal: só endereços do canal.
/// </summary>
public sealed class MarketplaceNoticeSourceList : Entity
{
    /// <summary>Teto de entradas por canal (o Mercado Livre publicava 92 endereços em 04/12/2026).</summary>
    public const int MaxEntries = 500;

    /// <summary>Tamanho máximo de uma entrada já normalizada (o maior IPv6 com prefixo tem 43 caracteres).</summary>
    public const int EntryMax = 49;

    public const string Pasted = "pasted";
    public const string Synced = "synced";

    public required string Channel { get; init; }

    /// <summary>Entradas normalizadas e ordenadas: IP sozinho (<c>203.0.113.7</c>) ou faixa (<c>203.0.113.0/24</c>).</summary>
    public string[] Entries { get; set; } = [];

    /// <summary>Como a lista atual chegou: colada à mão (<see cref="Pasted"/>) ou trazida pelo "Sincronizar" (<see cref="Synced"/>), sempre confirmada pelo operador.</summary>
    public string Method { get; set; } = Pasted;

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedByAdminId { get; set; }

    /// <summary>Versão da linha (<c>xmin</c>).</summary>
    public uint Version { get; set; }
}
