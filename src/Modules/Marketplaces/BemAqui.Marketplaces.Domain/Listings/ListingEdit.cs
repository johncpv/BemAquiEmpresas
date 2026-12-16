using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Mudança de situação pedida ao canal (MKT-06f CA 7 a 9). Gravada como texto.</summary>
public enum ListingStatusChange
{
    Pause,
    Activate,
    Close,
}

/// <summary>Regras puras de pausar, reativar e encerrar (MKT-06f CA 7 a 9 e 13): o que cada situação aceita, o texto e as ações oferecidas.</summary>
public static class ListingStatusRules
{
    public const string InvalidCode = "listing_status_invalid";

    public const int NoteMax = 300;

    /// <summary>Teto de anúncios num pedido em lote (segurança do núcleo; o limite de lote da conta decide a retenção).</summary>
    public const int BatchMax = 200;

    public static ListingStatus Target(ListingStatusChange change) => change switch
    {
        ListingStatusChange.Pause => ListingStatus.Paused,
        ListingStatusChange.Activate => ListingStatus.Active,
        _ => ListingStatus.Closed,
    };

    /// <summary>Por que a situação não aceita o pedido, ou nulo. Encerrado nunca volta (encerrar é definitivo no canal).</summary>
    public static string? Refusal(ListingStatus status, bool removed, ListingStatusChange change)
    {
        if (removed)
        {
            return "O anúncio não está mais no canal.";
        }

        if (status == ListingStatus.Closed)
        {
            return "O anúncio está encerrado: não volta a ficar ativo. Crie outra ficha a partir desta.";
        }

        return change switch
        {
            ListingStatusChange.Pause when status != ListingStatus.Active => "Só o anúncio ativo pode ser pausado.",
            ListingStatusChange.Activate when status != ListingStatus.Paused => "Só o anúncio pausado pode ser reativado.",
            ListingStatusChange.Close when status == ListingStatus.UnderReview => "O anúncio está em revisão no canal: espere a revisão para encerrar.",
            _ => null,
        };
    }

    /// <summary>As ações da situação, na ordem da tela (CA 13): nunca "Reativar" em encerrado.</summary>
    public static IReadOnlyList<ListingStatusChange> Actions(ListingStatus status, bool removed) =>
        Enum.GetValues<ListingStatusChange>().Where(c => Refusal(status, removed, c) is null).ToList();

    /// <summary>O texto da situação (CA 7): "Pausado por você" quando o ERP pausou; o canal pode pausar por falta de estoque (volta sozinho).</summary>
    public static string Label(ListingStatus status, bool pausedByUser) => status switch
    {
        ListingStatus.Active => "Ativo",
        ListingStatus.Paused => pausedByUser ? "Pausado por você" : "Pausado",
        ListingStatus.Closed => "Encerrado",
        _ => "Em revisão no canal",
    };

    public static string Done(ListingStatusChange change) => change switch
    {
        ListingStatusChange.Pause => "Anúncio pausado",
        ListingStatusChange.Activate => "Anúncio reativado",
        _ => "Anúncio encerrado",
    };

    public static string Verb(ListingStatusChange change) => change switch
    {
        ListingStatusChange.Pause => "pausar",
        ListingStatusChange.Activate => "reativar",
        _ => "encerrar",
    };
}

/// <summary>Situação do pedido de mudança de situação (MKT-06f CA 10): na fila, retido para aprovação, aprovado ou recusado.</summary>
public enum ListingStatusRequestState
{
    Queued,
    Held,
    Approved,
    Refused,

    /// <summary>Retido por mais de <see cref="ListingStatusRequest.ExpiresAfter"/> sem decisão (revisão B3): não é mais aprovável; quem quiser pede de novo.</summary>
    Expired,
}

/// <summary>
/// Pedido de pausar, reativar ou encerrar um ou vários anúncios (<c>marketplaces.listing_status_requests</c>, MKT-06f CA 7 a 10, R-04): quem pediu, quando, a
/// ação e os anúncios. Acima do limite de lote da conta, fica <b>retido</b> até alguém com <c>marketplaces.approve</c> confirmar (encerrar em lote pede 2FA de
/// quem pediu e de quem aprova). Auditado; nunca apagado.
/// </summary>
[DocumentName("Pedido de situação do anúncio")]
public sealed class ListingStatusRequest : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid AccountId { get; private set; }

    public ListingStatusChange Action { get; private set; }

    public Guid[] ListingIds { get; private set; } = [];

    public ListingStatusRequestState State { get; private set; }

    public Guid? RequestedBy { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public Guid? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public uint Version { get; set; }

    public static ListingStatusRequest Create(Guid accountId, ListingStatusChange action, IReadOnlyCollection<Guid> listingIds, bool held, Guid? by, DateTimeOffset at) => new()
    {
        AccountId = accountId, Action = action, ListingIds = listingIds.Distinct().ToArray(), State = held ? ListingStatusRequestState.Held : ListingStatusRequestState.Queued,
        RequestedBy = by, RequestedAt = at,
    };

    public const string ExpiredCode = "listing_request_expired";

    public const string SelfApprovalCode = "self_approval";

    /// <summary>Revisão B3: o pedido retido vale por 7 dias; depois, não é mais aprovável ("Expirado").</summary>
    public static readonly TimeSpan ExpiresAfter = TimeSpan.FromDays(7);

    /// <summary>Retido há mais de <see cref="ExpiresAfter"/> (ou já marcado como expirado).</summary>
    public bool IsExpired(DateTimeOffset now) =>
        State == ListingStatusRequestState.Expired || (State == ListingStatusRequestState.Held && now - RequestedAt > ExpiresAfter);

    /// <summary>
    /// Aprovar ou recusar o pedido retido (CA 10). Só o retido. Como no envio de estoque e de preço (MKT-00g2), o pedido de quem já tem <c>marketplaces.approve</c>
    /// nasce aprovado (a confirmação dele conta como aprovação). Revisão B3: quem pediu não aprova o próprio pedido (403), e o retido há mais de 7 dias expira
    /// (não aprovável; a situação passa a <c>Expired</c>, gravada por quem chamou). Recusar continua valendo para qualquer um com a ação.
    /// </summary>
    public Result Decide(bool approve, Guid? by, DateTimeOffset at)
    {
        if (State != ListingStatusRequestState.Held)
        {
            return Error.Conflict(ListingStatusRules.InvalidCode, State == ListingStatusRequestState.Expired
                ? "O pedido expirou: ficou mais de 7 dias sem aprovação. Peça de novo." : "Este pedido não está aguardando aprovação.");
        }

        if (approve && IsExpired(at))
        {
            State = ListingStatusRequestState.Expired;
            return Error.Conflict(ExpiredCode, "O pedido expirou: ficou mais de 7 dias sem aprovação. Peça de novo.");
        }

        if (approve && by is not null && by == RequestedBy)
        {
            return Error.Forbidden(SelfApprovalCode, "Quem pediu não aprova o próprio pedido: outra pessoa com Aprovar confirma.");
        }

        State = approve ? ListingStatusRequestState.Approved : ListingStatusRequestState.Refused;
        DecidedBy = by;
        DecidedAt = at;
        return Result.Success();
    }
}

/// <summary>Atributo da ficha técnica no conteúdo neutro (MKT-06f): o id do atributo no canal e o valor (id do valor ou texto).</summary>
public sealed record ListingContentFeature(string AttributeId, string? ValueId, string? Value);

/// <summary>
/// O conteúdo neutro de um anúncio (MKT-06f, R-22): título (ou nome do grupo), descrição, ids das fotos no canal, categoria, ficha técnica e tipo de anúncio. É o
/// que o ERP publicou e o que o canal mostra, para comparar campo a campo. Nunca vai a log.
/// </summary>
public sealed record ListingContent(
    string? Title, string? Description, IReadOnlyList<string> PictureIds, string? CategoryId, IReadOnlyList<ListingContentFeature> Attributes, string? ListingType)
{
    public override string ToString() => "ListingContent";
}

/// <summary>Os campos do conteúdo que a comparação conhece (MKT-06f CA 1 e 4).</summary>
public static class ListingContentFields
{
    public const string Title = "title";
    public const string Description = "description";
    public const string Pictures = "pictures";
    public const string Category = "category";
    public const string Attributes = "attributes";
    public const string ListingType = "listingType";

    public static readonly IReadOnlyList<string> All = [Title, Description, Pictures, Category, Attributes, ListingType];

    public static string Label(string field) => field switch
    {
        Title => "Título",
        Description => "Descrição",
        Pictures => "Fotos",
        Category => "Categoria",
        Attributes => "Ficha técnica",
        _ => "Tipo de anúncio",
    };
}

/// <summary>Um campo comparado (CA 1): o campo, se mudou e o texto ("Fotos: 2 novas, 1 removida").</summary>
public sealed record ListingContentChange(string Field, bool Changed, string Text);

/// <summary>Regras puras do conteúdo (MKT-06f CA 1, 2 e 4): impressão digital neutra e "o que muda", campo a campo.</summary>
public static class ListingContentRules
{
    private const char Separator = '\u001f';

    /// <summary>
    /// Impressão digital neutra do conteúdo (o padrão do conector): título, descrição, fotos na ordem, categoria, ficha técnica (ordenada pelo atributo) e tipo.
    /// O conector pode deixar de fora o que o canal monta (título no modelo novo), para que a mudança feita pelo canal não vire divergência.
    /// </summary>
    public static string Hash(ListingContent content, bool includeTitle = true)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = new StringBuilder();
        void Add(string? value) => text.Append(value ?? "\u0000").Append(Separator);
        Add(includeTitle ? content.Title : "-");
        Add(Normalize(content.Description));
        Add(string.Join(',', content.PictureIds));
        Add(content.CategoryId);
        foreach (var a in content.Attributes.OrderBy(a => a.AttributeId, StringComparer.Ordinal))
        {
            Add(a.AttributeId + "=" + (a.ValueId ?? a.Value));
        }

        Add(content.ListingType);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>
    /// O que muda de <paramref name="before"/> para <paramref name="after"/>, campo a campo, na ordem da tela ("Descrição: alterada · Fotos: 2 novas, 1 removida ·
    /// Título: igual"). Fotos comparadas pelos ids (o que ainda vai subir conta como nova).
    /// </summary>
    public static IReadOnlyList<ListingContentChange> Diff(ListingContent before, ListingContent after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var result = new List<ListingContentChange>
        {
            Text(ListingContentFields.Title, before.Title, after.Title),
            Text(ListingContentFields.Description, Normalize(before.Description), Normalize(after.Description)),
        };
        var added = after.PictureIds.Except(before.PictureIds, StringComparer.Ordinal).Count();
        var removed = before.PictureIds.Except(after.PictureIds, StringComparer.Ordinal).Count();
        var reordered = added == 0 && removed == 0 && !before.PictureIds.SequenceEqual(after.PictureIds, StringComparer.Ordinal);
        result.Add(new ListingContentChange(ListingContentFields.Pictures, added + removed > 0 || reordered, added + removed == 0
            ? reordered ? "Fotos: ordem alterada" : "Fotos: iguais"
            : "Fotos: " + string.Join(", ", new[] { added > 0 ? Count(added, "nova", "novas") : null, removed > 0 ? Count(removed, "removida", "removidas") : null }
                .Where(p => p is not null))));
        result.Add(Text(ListingContentFields.Category, before.CategoryId, after.CategoryId));
        var beforeSheet = Sheet(before.Attributes);
        var afterSheet = Sheet(after.Attributes);
        var sheetChanged = beforeSheet.Count != afterSheet.Count || beforeSheet.Any(kv => !afterSheet.TryGetValue(kv.Key, out var v) || v != kv.Value);
        var changedCount = afterSheet.Keys.Union(beforeSheet.Keys).Count(k => beforeSheet.GetValueOrDefault(k) != afterSheet.GetValueOrDefault(k));
        result.Add(new ListingContentChange(ListingContentFields.Attributes, sheetChanged,
            sheetChanged ? "Ficha técnica: " + Count(changedCount, "campo alterado", "campos alterados") : "Ficha técnica: igual"));
        result.Add(Text(ListingContentFields.ListingType, before.ListingType, after.ListingType));
        return result;
    }

    /// <summary>Junta o resumo dos campos que mudaram ("Descrição: alterada · Fotos: 2 novas"); nada mudou: nulo.</summary>
    public static string? Summary(IEnumerable<ListingContentChange> changes) =>
        changes.Where(c => c.Changed).Select(c => c.Text).ToList() is { Count: > 0 } list ? string.Join(" · ", list) : null;

    private static ListingContentChange Text(string field, string? before, string? after)
    {
        var changed = !string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.Ordinal);
        var feminine = field is ListingContentFields.Description or ListingContentFields.Category;
        return new ListingContentChange(field, changed, ListingContentFields.Label(field) + ": " + (changed ? feminine ? "alterada" : "alterado" : "igual"));
    }

    private static Dictionary<string, string?> Sheet(IReadOnlyList<ListingContentFeature> attributes) =>
        attributes.GroupBy(a => a.AttributeId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().ValueId ?? g.First().Value, StringComparer.Ordinal);

    private static string Count(int n, string one, string many) => n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many);

    private static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
}

/// <summary>
/// O que a ficha usa do produto (MKT-06f CA 6, R-21): nome, descrição de venda, galeria, marca e embalagem, cada um com a sua impressão digital. Guardado na
/// publicação; o produto que muda depois ganha "O produto mudou" com os campos, e nada é enviado sozinho.
/// </summary>
public sealed record ProductFingerprint(string Name, string Description, string Gallery, string Brand, string Package)
{
    public const string NameField = "name";
    public const string DescriptionField = "description";
    public const string GalleryField = "gallery";
    public const string BrandField = "brand";
    public const string PackageField = "package";

    public static ProductFingerprint Of(string? name, string? description, IEnumerable<string> gallery, string? brand, bool brandNone, string? package) =>
        new(H(name), H(description), H(string.Join(',', gallery)), H(brandNone ? "\u0000none" : brand), H(package));

    /// <summary>Os campos que mudaram de <paramref name="before"/> para este, na ordem da tela.</summary>
    public IReadOnlyList<string> ChangedFrom(ProductFingerprint before)
    {
        ArgumentNullException.ThrowIfNull(before);
        var fields = new List<string>();
        if (Name != before.Name)
        {
            fields.Add(NameField);
        }

        if (Description != before.Description)
        {
            fields.Add(DescriptionField);
        }

        if (Gallery != before.Gallery)
        {
            fields.Add(GalleryField);
        }

        if (Brand != before.Brand)
        {
            fields.Add(BrandField);
        }

        if (Package != before.Package)
        {
            fields.Add(PackageField);
        }

        return fields;
    }

    public static string Label(string field) => field switch
    {
        NameField => "nome",
        DescriptionField => "descrição de venda",
        GalleryField => "fotos da galeria",
        BrandField => "marca",
        _ => "embalagem",
    };

    /// <summary>"O produto mudou: nome e fotos da galeria".</summary>
    public static string Summary(IReadOnlyList<string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var labels = fields.Select(Label).ToList();
        return "O produto mudou: " + (labels.Count switch
        {
            0 => "confira a ficha",
            1 => labels[0],
            _ => string.Join(", ", labels.Take(labels.Count - 1)) + " e " + labels[^1],
        });
    }

    private static string H(string? value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value ?? "\u0000")))[..16];
}
