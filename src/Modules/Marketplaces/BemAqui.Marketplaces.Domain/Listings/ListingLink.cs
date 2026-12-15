using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Situação do vínculo (MKT-00e2): <c>Suggested</c> é só proposta e não vale para nada; só <c>Confirmed</c> sem pendência aberta vale (estoque, preço e pedido).</summary>
public enum ListingLinkStatus
{
    Suggested,
    Confirmed,
}

/// <summary>
/// De onde veio o vínculo. As três primeiras são sugestões do sistema: SKU igual ao código do produto, código de barras igual e "Quase igual: confira" (o SKU só bate
/// ignorando maiúsculas, minúsculas e espaços, e nunca vem marcado no lote). <c>Manual</c> é o vínculo feito à mão; <c>Spreadsheet</c>, pela planilha.
/// </summary>
public enum ListingLinkSource
{
    SkuMatch,
    BarcodeMatch,
    SkuNormalized,
    Manual,
    Spreadsheet,

    /// <summary>MKT-06d CA 5: o anúncio nasceu da ficha (publicado pelo sistema) e o vínculo nasce confirmado, com 1 por unidade vendida.</summary>
    Published,
}

/// <summary>
/// Vínculo de um anúncio (ou de uma variação) a um produto vendável do Catálogo (<c>marketplaces.listing_links</c>, modelo §2.2, MKT-00e2). O produto é só um id, sem
/// chave para o Catálogo (ADR 0006). A quantidade por unidade vendida é <b>inteira e maior ou igual a 1</b> (S-4): um vínculo nunca multiplica o estoque publicado.
/// Único por (anúncio, variação) entre os não excluídos; um produto pode estar em vários anúncios. Auditado com antes e depois; desvincular é exclusão lógica (nada é
/// apagado). O último lote guarda o estado anterior para "Desfazer" por alguns minutos.
/// </summary>
[DocumentName("Vínculo do anúncio")]
public sealed class ListingLink : Entity, IAuditable, IConcurrencyVersioned, ISoftDeletable
{
    public const string TargetIndex = "ux_listing_links_target";

    public Guid AccountId { get; private set; }

    public Guid ListingId { get; private set; }

    /// <summary>Variação vinculada; nula = o anúncio inteiro (só para anúncio sem variações).</summary>
    public Guid? VariationId { get; private set; }

    public Guid ProductId { get; private set; }

    public int UnitsPerSale { get; private set; } = 1;

    public ListingLinkSource Source { get; private set; }

    public ListingLinkStatus Status { get; private set; }

    public Guid? ConfirmedBy { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    /// <summary>Lote da última confirmação em lote (sugestões ou planilha): "Desfazer" volta todos os vínculos do lote ao estado anterior.</summary>
    public Guid? BatchId { get; private set; }

    public DateTimeOffset? BatchAt { get; private set; }

    /// <summary>Estado anterior ao lote (para "Desfazer"). <see cref="PreviousStatus"/> nulo = o vínculo nasceu no lote: desfazer o exclui.</summary>
    public ListingLinkStatus? PreviousStatus { get; private set; }

    public Guid? PreviousProductId { get; private set; }

    public int? PreviousUnitsPerSale { get; private set; }

    public ListingLinkSource? PreviousSource { get; private set; }

    public Guid? PreviousConfirmedBy { get; private set; }

    public DateTimeOffset? PreviousConfirmedAt { get; private set; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public uint Version { get; set; }

    /// <summary>
    /// O vínculo recebe estoque (MKT-00g1, modelo §2.2: padrão ligado). Desligado por "Deixar estes N fora por enquanto" na prévia (CA 13), com o motivo à vista no
    /// anúncio; volta por "Enviar estoque deste anúncio".
    /// </summary>
    public bool PublishStock { get; private set; } = true;

    public string? PublishStockOffReason { get; private set; }

    public const int PublishStockOffReasonMax = 120;

    /// <summary>Motivo gravado quando o anúncio fica fora na prévia por ir a zero.</summary>
    public const string HeldAtZeroReason = "Deixado fora ao ligar \"Enviar estoque\": iria a zero no canal.";

    /// <summary>Motivo gravado quando quem administra descarta um envio retido pelo disjuntor (MKT-00g2 CA 17).</summary>
    public const string DiscardedReason = "Envio retido descartado: o canal ficou com o publicado.";

    public bool IsConfirmed => Status == ListingLinkStatus.Confirmed;

    /// <summary>Liga ou desliga o envio de estoque deste vínculo. Devolve <c>true</c> quando mudou.</summary>
    public bool SetPublishStock(bool enabled, string? reason)
    {
        var clean = enabled ? null : string.IsNullOrWhiteSpace(reason) ? null : reason.Length > PublishStockOffReasonMax ? reason[..PublishStockOffReasonMax] : reason;
        if (PublishStock == enabled && PublishStockOffReason == clean)
        {
            return false;
        }

        PublishStock = enabled;
        PublishStockOffReason = clean;
        return true;
    }

    /// <summary>Sugestão do sistema (sempre com quantidade 1). Só as três origens de sugestão.</summary>
    public static ListingLink Suggest(Guid accountId, Guid listingId, Guid? variationId, Guid productId, ListingLinkSource source)
    {
        if (!ListingLinkRules.IsSuggestionSource(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), "Sugestão só nasce de SKU igual, código de barras igual ou quase igual.");
        }

        return new ListingLink { AccountId = accountId, ListingId = listingId, VariationId = variationId, ProductId = productId, Source = source, Status = ListingLinkStatus.Suggested };
    }

    /// <summary>Vínculo confirmado na hora (à mão ou pela planilha).</summary>
    public static ListingLink Confirm(Guid accountId, Guid listingId, Guid? variationId, Guid productId, int unitsPerSale, ListingLinkSource source, Guid by, DateTimeOffset at)
    {
        var link = new ListingLink { AccountId = accountId, ListingId = listingId, VariationId = variationId };
        link.SetConfirmed(productId, unitsPerSale, source, by, at);
        return link;
    }

    /// <summary>A sugestão é refeita (o produto sugerido mudou). Só sugestão muda por aqui; vínculo confirmado nunca é tocado pela importação.</summary>
    public bool Resuggest(Guid productId, ListingLinkSource source)
    {
        if (Status != ListingLinkStatus.Suggested || !ListingLinkRules.IsSuggestionSource(source))
        {
            return false;
        }

        if (ProductId == productId && Source == source)
        {
            return false;
        }

        ProductId = productId;
        Source = source;
        UnitsPerSale = 1;
        return true;
    }

    /// <summary>Confirma (sugestão aceita, vínculo à mão, troca de vínculo ou planilha). Sai de qualquer lote anterior.</summary>
    public void SetConfirmed(Guid productId, int unitsPerSale, ListingLinkSource source, Guid by, DateTimeOffset at)
    {
        if (!ListingLinkRules.IsValidUnits(unitsPerSale, int.MaxValue))
        {
            throw new ArgumentOutOfRangeException(nameof(unitsPerSale), ListingLinkRules.UnitsMessage);
        }

        ProductId = productId;
        UnitsPerSale = unitsPerSale;
        Source = source;
        Status = ListingLinkStatus.Confirmed;
        ConfirmedBy = by;
        ConfirmedAt = at;
        ClearBatch();
    }

    /// <summary>Entra num lote: guarda o estado de antes (<paramref name="before"/> nulo = nasceu no lote) para o "Desfazer".</summary>
    public void MarkBatch(Guid batchId, DateTimeOffset at, ListingLinkSnapshot? before)
    {
        BatchId = batchId;
        BatchAt = at;
        PreviousStatus = before?.Status;
        PreviousProductId = before?.ProductId;
        PreviousUnitsPerSale = before?.UnitsPerSale;
        PreviousSource = before?.Source;
        PreviousConfirmedBy = before?.ConfirmedBy;
        PreviousConfirmedAt = before?.ConfirmedAt;
    }

    public ListingLinkSnapshot Snapshot() => new(Status, ProductId, UnitsPerSale, Source, ConfirmedBy, ConfirmedAt);

    /// <summary>
    /// "Desfazer" o lote: volta ao estado de antes. Devolve <c>false</c> quando o vínculo nasceu no lote (quem chama o exclui, com auditoria).
    /// </summary>
    public bool Undo()
    {
        if (PreviousStatus is not { } status)
        {
            ClearBatch();
            return false;
        }

        Status = status;
        ProductId = PreviousProductId ?? ProductId;
        UnitsPerSale = PreviousUnitsPerSale ?? 1;
        Source = PreviousSource ?? Source;
        ConfirmedBy = PreviousConfirmedBy;
        ConfirmedAt = PreviousConfirmedAt;
        ClearBatch();
        return true;
    }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
    }

    private void ClearBatch()
    {
        BatchId = null;
        BatchAt = null;
        PreviousStatus = null;
        PreviousProductId = null;
        PreviousUnitsPerSale = null;
        PreviousSource = null;
        PreviousConfirmedBy = null;
        PreviousConfirmedAt = null;
    }
}

/// <summary>O estado de um vínculo antes de entrar num lote.</summary>
public sealed record ListingLinkSnapshot(ListingLinkStatus Status, Guid ProductId, int UnitsPerSale, ListingLinkSource Source, Guid? ConfirmedBy, DateTimeOffset? ConfirmedAt);

/// <summary>
/// Pendência de um vínculo (<c>marketplaces.listing_link_issues</c>, A-10): linha de tabela, não coluna <c>jsonb</c>. O tipo é texto conferido no domínio
/// (<see cref="ListingLinkIssueKinds"/>). Aberta, o vínculo aparece em "Com erro" e deixa de valer para estoque, preço e pedido até ser resolvida. Uma aberta por
/// (vínculo, tipo). Dado de máquina: não é auditado (o vínculo é).
/// </summary>
public sealed class ListingLinkIssue : Entity
{
    public const string OpenIndex = "ux_listing_link_issues_open";

    public Guid LinkId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public static ListingLinkIssue Open(Guid linkId, string kind, DateTimeOffset at)
    {
        if (!ListingLinkIssueKinds.IsKnown(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Tipo de pendência desconhecido.");
        }

        return new ListingLinkIssue { LinkId = linkId, Kind = kind, OpenedAt = at };
    }

    public void Resolve(DateTimeOffset at) => ResolvedAt ??= at;
}

/// <summary>Tipos de pendência do vínculo: texto conferido aqui, sem <c>CHECK</c> fechado no banco (A-10). As próximas histórias acrescentam os seus.</summary>
public static class ListingLinkIssueKinds
{
    public const int KindMax = 40;

    /// <summary>O produto vinculado foi desativado ou excluído no Catálogo.</summary>
    public const string ProductInactive = "ProductInactive";

    /// <summary>
    /// O anúncio mudou no canal e o vínculo não bate mais com ele (MKT-01c CA 9 e 11): a variação vinculada sumiu, ou o anúncio ganhou ou perdeu variações. O
    /// vínculo antigo nunca é reaproveitado: só sai desvinculando (e vinculando de novo).
    /// </summary>
    public const string ListingChanged = "ListingChanged";

    public const string ListingChangedMessage = "O anúncio mudou no canal e não bate com o vínculo";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal) { ProductInactive, ListingChanged };

    public static bool IsKnown(string? kind) => kind is not null && Known.Contains(kind);

    /// <summary>
    /// O vínculo confirmado ainda bate com o anúncio? Anúncio com variações só se vincula por variação ativa; anúncio sem variações, só inteiro (MKT-01c CA 9 e 11).
    /// </summary>
    public static bool Matches(bool listingHasVariations, Guid? linkVariationId, bool variationRemoved) =>
        listingHasVariations ? linkVariationId is not null && !variationRemoved : linkVariationId is null;

    /// <summary>Motivo legível na tela.</summary>
    public static string Describe(string kind) => kind switch
    {
        ProductInactive => "Produto vinculado está inativo",
        ListingChanged => ListingChangedMessage,
        _ => "Vínculo com pendência",
    };
}
