using System.Globalization;
using System.Text;
using System.Text.Json;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Atributo de uma variação (cor, tamanho), já limpo.</summary>
public sealed record ListingProperty(string Name, string Value);

/// <summary>Variação como o ERP guarda, já conferida e cortada (MKT-00e1 CA 6).</summary>
public sealed record VariationSnapshot(
    string ExternalId, string? SellerSku, string? Barcode, IReadOnlyList<ListingProperty> Attributes, decimal? ChannelPrice, decimal? ChannelQuantity, string? ConnectorData);

/// <summary>
/// Anúncio como o ERP guarda, já conferido e cortado. <see cref="Hash"/> é o <c>raw_hash</c>: SHA-256 dos campos que o ERP usa; se o hash do que chegou é igual ao
/// guardado, nada é gravado (CA 10).
/// </summary>
public sealed record ListingSnapshot(
    string ExternalId, string Title, string? SellerSku, string? Barcode, ListingStatus Status, ListingFulfillment Fulfillment, bool IsCatalog, decimal? ChannelPrice,
    decimal? ChannelQuantity, string? Permalink, string? ConnectorData, IReadOnlyList<VariationSnapshot> Variations)
{
    private const char Separator = '\u001f';

    public string Hash()
    {
        var text = new StringBuilder();
        void Add(string? value) => text.Append(value ?? "\u0000").Append(Separator);
        string Num(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "\u0000";
        Add(ExternalId);
        Add(Title);
        Add(SellerSku);
        Add(Barcode);
        Add(Status.ToString());
        Add(Fulfillment.ToString());
        Add(IsCatalog ? "1" : "0");
        Add(Num(ChannelPrice));
        Add(Num(ChannelQuantity));
        Add(Permalink);
        Add(ConnectorData);
        foreach (var v in Variations.OrderBy(v => v.ExternalId, StringComparer.Ordinal))
        {
            Add("v");
            Add(v.ExternalId);
            Add(v.SellerSku);
            Add(v.Barcode);
            Add(Num(v.ChannelPrice));
            Add(Num(v.ChannelQuantity));
            Add(v.ConnectorData);
            foreach (var a in v.Attributes)
            {
                Add(a.Name);
                Add(a.Value);
            }
        }

        return ListingText.Hash(text.ToString());
    }
}

/// <summary>
/// Anúncio da conta no canal (<c>marketplaces.listings</c>, modelo §2.2): o que a conta já tem publicado, importado e mantido em dia. Nunca é apagado: o que some
/// do canal ganha <see cref="RemovedAt"/> e, se voltar, a marca sai. <b>Sem foto</b>: a política de conteúdo do site bloqueia imagem de fora. O título e o SKU
/// vêm de fora e nunca são mostrados como HTML. Não é auditado: é cópia do que o canal diz e muda a cada importação. Versionado pelo <c>xmin</c> (MKT-06f,
/// revisão M4): dois pedidos ao mesmo tempo no mesmo anúncio não se sobrescrevem calados; o que perde recebe 409 "O anúncio mudou desde que você abriu.".
/// </summary>
[DocumentName("O anúncio")]
public sealed class Listing : Entity, IConcurrencyVersioned
{
    public const string AccountExternalIndex = "ux_listings_account_external";

    /// <summary>O <c>xmin</c> do PostgreSQL (ADR 0019).</summary>
    public uint Version { get; set; }

    public Guid AccountId { get; private set; }

    /// <summary>Id do anúncio no canal.</summary>
    public string ExternalId { get; private set; } = string.Empty;

    public string Title { get; private set; } = string.Empty;

    /// <summary>SKU que o lojista pôs no anúncio, no canal.</summary>
    public string? SellerSku { get; private set; }

    public string? Barcode { get; private set; }

    public ListingStatus Status { get; private set; }

    public ListingFulfillment Fulfillment { get; private set; }

    public bool IsCatalog { get; private set; }

    public bool HasVariations { get; private set; }

    /// <summary>Preço que o canal informou (não o preço do ERP).</summary>
    public decimal? ChannelPrice { get; private set; }

    /// <summary>Quantidade que o canal informou (não o saldo do ERP).</summary>
    public decimal? ChannelQuantity { get; private set; }

    /// <summary>"Ver no canal": só <c>https</c> e no endereço do canal (S-11), senão nulo.</summary>
    public string? Permalink { get; private set; }

    /// <summary>O que só o conector daquele canal entende (objeto JSON, sem dado pessoal).</summary>
    public string? ConnectorData { get; private set; }

    public string RawHash { get; private set; } = string.Empty;

    /// <summary>Apareceu numa importação depois da primeira e ainda não foi tratado (U-15): chip "Novo".</summary>
    public bool IsNew { get; private set; }

    public DateTimeOffset FirstSeenAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    public DateTimeOffset ImportedAt { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    /// <summary>
    /// De onde veio (MKT-06a): <c>Imported</c> para todos os de hoje; <c>PublishedBySystem</c> quando nasce de uma ficha (06d); <c>Adopted</c> quando o importado
    /// ganhou a ficha pela adoção (MKT-06i).
    /// </summary>
    public ListingOrigin Origin { get; private set; } = ListingOrigin.Imported;

    /// <summary>A ficha que publicou este anúncio (06d); nula no importado.</summary>
    public Guid? DraftId { get; private set; }

    public List<ListingVariation> Variations { get; private set; } = [];

    /// <summary>
    /// MKT-06f: impressão digital do conteúdo que o ERP sabe estar no canal (o último publicado, enviado ou trazido para a ficha), calculada pelo conector sobre
    /// campos neutros. Nula até a primeira publicação ou leitura do anúncio publicado pelo sistema.
    /// </summary>
    public string? ChannelContentHash { get; private set; }

    /// <summary>MKT-06f CA 4 (R-22): o conteúdo lido do canal difere do conhecido ("Alterado no canal"). Nada é enviado até a pessoa escolher.</summary>
    public DateTimeOffset? ChangedInChannelAt { get; private set; }

    /// <summary>MKT-06f CA 7: o anúncio foi pausado pelo ERP ("Pausado por você"): no canal, não volta sozinho quando entra estoque.</summary>
    public bool PausedByUser { get; private set; }

    /// <summary>MKT-06f: a mudança de situação pedida e ainda não aceita pelo canal (a fila lê daqui; o pedido repetido só troca o que vai).</summary>
    public ListingStatusChange? RequestedStatus { get; private set; }

    public DateTimeOffset? StatusRequestedAt { get; private set; }

    /// <summary>MKT-06f: o motivo da última recusa do canal para pausar, reativar ou encerrar (texto limpo), ou nulo.</summary>
    public string? StatusNote { get; private set; }

    public static Listing Create(Guid accountId, ListingSnapshot snapshot, string hash, bool isNew, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var listing = new Listing { AccountId = accountId, ExternalId = snapshot.ExternalId, IsNew = isNew, FirstSeenAt = now };
        listing.Fill(snapshot, hash, now);
        return listing;
    }

    /// <summary>
    /// O anúncio nasceu de uma ficha (MKT-06d CA 5): origem "publicado pelo sistema" e a ficha. Vale também para o anúncio que o aviso do canal trouxe antes da
    /// resposta da criação (o mesmo id no canal). Já marcado por outra ficha: não muda (falso).
    /// </summary>
    public bool MarkPublishedBy(Guid draftId)
    {
        if (DraftId is { } other && other != draftId)
        {
            return false;
        }

        Origin = ListingOrigin.PublishedBySystem;
        DraftId = draftId;
        IsNew = false;
        return true;
    }

    /// <summary>
    /// Aplica o que o canal informou. Devolve <c>false</c> quando nada mudou (mesmo hash e não estava removido): nada é gravado. Se o anúncio estava removido e
    /// voltou, a marca sai.
    /// </summary>
    public bool Apply(ListingSnapshot snapshot, string hash, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (hash == RawHash && RemovedAt is null)
        {
            return false;
        }

        if (hash != RawHash)
        {
            Fill(snapshot, hash, now);
        }

        LastSeenAt = now;
        RemovedAt = null;
        return true;
    }

    public void MarkRemoved(DateTimeOffset now) => RemovedAt ??= now;

    public const string AdoptRefusedCode = "listing_not_adoptable";

    /// <summary>
    /// MKT-06i CA 3: o importado ganha a ficha adotada e o conteúdo lido do canal passa a ser o conhecido (a divergência da 06f compara com ele). O anúncio, o
    /// vínculo, as vendas e o histórico continuam os mesmos; nada vai ao canal.
    /// </summary>
    public Result Adopt(Guid draftId, string contentHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        if (Origin != ListingOrigin.Imported || DraftId is not null)
        {
            return Error.Conflict(AdoptRefusedCode, "O anúncio já tem ficha no sistema.");
        }

        Origin = ListingOrigin.Adopted;
        DraftId = draftId;
        IsNew = false;
        ContentKnown(contentHash);
        return Result.Success();
    }

    /// <summary>MKT-06i CA 16: "Desfazer adoção": o anúncio volta a importado, sem ficha e sem conteúdo conhecido. Nada vai ao canal.</summary>
    public bool Unadopt(Guid draftId)
    {
        if (Origin != ListingOrigin.Adopted || DraftId != draftId)
        {
            return false;
        }

        Origin = ListingOrigin.Imported;
        DraftId = null;
        ChannelContentHash = null;
        ChangedInChannelAt = null;
        return true;
    }

    /// <summary>MKT-06f: o conteúdo no canal é o que o ERP conhece (publicado, enviado ou trazido para a ficha): a marca "Alterado no canal" sai.</summary>
    public void ContentKnown(string hash)
    {
        ChannelContentHash = hash;
        ChangedInChannelAt = null;
    }

    /// <summary>MKT-06f CA 4: o conteúdo lido difere do conhecido. Já marcado: nada muda (falso).</summary>
    public bool MarkChangedInChannel(DateTimeOffset now)
    {
        if (ChangedInChannelAt is not null)
        {
            return false;
        }

        ChangedInChannelAt = now;
        return true;
    }

    /// <summary>MKT-06f CA 7 a 9: pede ao canal pausar, reativar ou encerrar. Situação que não aceita o pedido: recusa com o motivo.</summary>
    public Result RequestStatus(ListingStatusChange change, DateTimeOffset now)
    {
        if (ListingStatusRules.Refusal(Status, RemovedAt is not null, change) is { } refusal)
        {
            return Error.Conflict(ListingStatusRules.InvalidCode, refusal);
        }

        RequestedStatus = change;
        StatusRequestedAt = now;
        StatusNote = null;
        return Result.Success();
    }

    /// <summary>MKT-06f: o canal aceitou a mudança: a situação passa a ser a pedida e "Pausado por você" fica marcado só quando o ERP pausou.</summary>
    public void StatusAccepted(ListingStatusChange change)
    {
        Status = ListingStatusRules.Target(change);
        PausedByUser = change == ListingStatusChange.Pause;
        RequestedStatus = null;
        StatusRequestedAt = null;
        StatusNote = null;
        // A próxima leitura do canal regrava (o hash guardado não descreve mais o anúncio).
        RawHash = string.Empty;
    }

    /// <summary>MKT-06f: o canal recusou a mudança: o pedido sai e o motivo fica para a tela.</summary>
    public void StatusRejected(string reason)
    {
        RequestedStatus = null;
        StatusRequestedAt = null;
        StatusNote = reason.Length > ListingStatusRules.NoteMax ? reason[..ListingStatusRules.NoteMax] : reason;
    }

    private void Fill(ListingSnapshot s, string hash, DateTimeOffset now)
    {
        // MKT-06f: o canal diz que não está pausado (reativado lá ou encerrado): "Pausado por você" sai.
        if (s.Status != ListingStatus.Paused)
        {
            PausedByUser = false;
        }

        Title = s.Title;
        SellerSku = s.SellerSku;
        Barcode = s.Barcode;
        Status = s.Status;
        Fulfillment = s.Fulfillment;
        IsCatalog = s.IsCatalog;
        HasVariations = s.Variations.Count > 0;
        ChannelPrice = s.ChannelPrice;
        ChannelQuantity = s.ChannelQuantity;
        Permalink = s.Permalink;
        ConnectorData = s.ConnectorData;
        RawHash = hash;
        LastSeenAt = now;
        ImportedAt = now;
        var incoming = s.Variations.ToDictionary(v => v.ExternalId, StringComparer.Ordinal);
        foreach (var existing in Variations)
        {
            if (incoming.Remove(existing.ExternalId, out var data))
            {
                existing.Apply(data);
            }
            else
            {
                existing.MarkRemoved(now);
            }
        }

        foreach (var data in incoming.Values)
        {
            Variations.Add(ListingVariation.Create(Id, data));
        }
    }
}

/// <summary>Variação de um anúncio (<c>marketplaces.listing_variations</c>, modelo §2.2): uma linha por cor ou tamanho. Nunca apagada.</summary>
public sealed class ListingVariation : Entity
{
    public const string ListingExternalIndex = "ux_listing_variations_listing_external";

    public Guid ListingId { get; private set; }

    public string ExternalId { get; private set; } = string.Empty;

    public string? SellerSku { get; private set; }

    public string? Barcode { get; private set; }

    /// <summary>Atributos como JSON <c>[{ "name", "value" }]</c>, sempre texto lido como texto.</summary>
    public string Attributes { get; private set; } = "[]";

    public decimal? ChannelPrice { get; private set; }

    public decimal? ChannelQuantity { get; private set; }

    public string? ConnectorData { get; private set; }

    public DateTimeOffset? RemovedAt { get; private set; }

    public static ListingVariation Create(Guid listingId, VariationSnapshot snapshot)
    {
        var variation = new ListingVariation { ListingId = listingId, ExternalId = snapshot.ExternalId };
        variation.Apply(snapshot);
        return variation;
    }

    public void Apply(VariationSnapshot s)
    {
        SellerSku = s.SellerSku;
        Barcode = s.Barcode;
        Attributes = JsonSerializer.Serialize(s.Attributes.Select(a => new { name = a.Name, value = a.Value }));
        ChannelPrice = s.ChannelPrice;
        ChannelQuantity = s.ChannelQuantity;
        ConnectorData = s.ConnectorData;
        RemovedAt = null;
    }

    public void MarkRemoved(DateTimeOffset now) => RemovedAt ??= now;
}

/// <summary>Tipos do cursor de varredura de anúncios (<c>sync_cursors</c>, A-10): cada tipo é uma linha por conta.</summary>
public static class ListingCursorKinds
{
    /// <summary>Última importação completa: <c>LastRunAt</c> é quando terminou.</summary>
    public const string Completed = "Listings";

    /// <summary>Importação em andamento: <c>LastRunAt</c> é quando começou e <c>Cursor</c> é de onde retomar. Sem linha, não há importação em andamento.</summary>
    public const string Run = "ListingsRun";

    /// <summary>Marca de importação incompleta (página cortada ou cursor que não anda): ao terminar, nada é marcado como removido.</summary>
    public const string Incomplete = "ListingsIncomplete";
}

/// <summary>Tipos de pedido da fila e de evento de saúde desta história.</summary>
public static class ListingSyncKinds
{
    public const string Import = "listings.import";
    public const string Fetch = "listings.fetch";

    /// <summary>Chave do pedido de importação: um por conta.</summary>
    public const string ImportKey = "all";

    public const string Subject = "listings";

    /// <summary>Eventos de saúde da importação (referência <c>import</c>): sem dado do canal na mensagem.</summary>
    public const string HealthRejected = "listing_rejected";
    public const string HealthForeign = "listing_foreign";
    public const string HealthCap = "listing_cap";
    public const string HealthIncomplete = "listing_incomplete";

    /// <summary>MKT-01c CA 4: situação do canal que o conector não conhece (referência = o código, em forma de id). Informativo: o anúncio fica em revisão.</summary>
    public const string HealthUnknownStatus = "listing_status_unknown";

    /// <summary>MKT-01c (moeda e país): anúncio com preço em moeda diferente do real, importado sem preço. Informativo.</summary>
    public const string HealthCurrency = "listing_currency";

    /// <summary>MKT-06h2 CA 8: anúncios com observação de qualidade do canal (fotos, ficha técnica, correção pedida). Informativo ("Atenção"); referência = o tipo.</summary>
    public const string HealthQuality = "listing_quality";
}
