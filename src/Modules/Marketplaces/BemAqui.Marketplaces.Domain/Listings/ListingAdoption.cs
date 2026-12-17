using System.Globalization;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// O conteúdo de um anúncio lido do canal para a adoção (MKT-06i CA 2 e 3), já limpo e cortado pelos limites neutros da 06a: título (ou nome do grupo, quando o
/// canal monta o título), descrição em texto simples, condição, categoria, tipo de anúncio, ids das fotos no canal (nunca URL, R-02), ficha técnica e os trechos
/// que o canal não deixou ler (403 em recurso secundário, CA 17). Nunca vai a log.
/// </summary>
public sealed record AdoptionRead(
    string? Title, bool GroupTitle, string? Description, ListingCondition? Condition, string? CategoryId, string? ListingType, IReadOnlyList<string> PictureIds,
    IReadOnlyList<ListingContentFeature> Attributes, IReadOnlyList<string> Unreadable)
{
    public override string ToString() => "AdoptionRead";

    /// <summary>O conteúdo neutro da 06f (para a impressão digital e o "O que muda no canal").</summary>
    public ListingContent ToContent() => new(Title, Description, PictureIds, CategoryId, Attributes, ListingType);
}

/// <summary>Trechos secundários do anúncio que podem não ser lidos (MKT-06i CA 17): a ficha nasce sem eles, com a observação.</summary>
public static class AdoptionParts
{
    public const string Description = "description";
    public const string Category = "category";
    public const string Attributes = "attributes";
    public const string Pictures = "pictures";

    public static readonly IReadOnlyList<string> All = [Description, Category, Attributes, Pictures];

    public static bool IsKnown(string? part) => part is not null && All.Contains(part, StringComparer.Ordinal);

    /// <summary>"Não foi possível ler a descrição".</summary>
    public static string Note(string part) => "Não foi possível ler " + part switch
    {
        Description => "a descrição",
        Category => "a categoria",
        Attributes => "a ficha técnica",
        _ => "as fotos",
    } + ": complete na ficha.";
}

/// <summary>Situação de um anúncio na adoção (MKT-06i): esperando aprovação do lote, lendo do canal, lido (prévia), adotado, não adotado ou desfeito.</summary>
public enum ListingAdoptionState
{
    Waiting,
    Reading,
    Ready,
    Adopted,
    NotAdopted,
    Undone,
}

/// <summary>Situação do lote de adoção (MKT-06i CA 14): na fila, retido para aprovação, aprovado, recusado ou expirado.</summary>
public enum ListingAdoptionBatchState
{
    Queued,
    Held,
    Approved,
    Refused,
    Expired,
}

/// <summary>Regras puras da adoção (MKT-06i): quem é elegível, os tetos e os textos.</summary>
public static class ListingAdoptionRules
{
    public const string NotEligibleCode = "listing_not_adoptable";
    public const string NotSupportedCode = "adoption_not_supported";
    public const string NotReadyCode = "adoption_not_ready";
    public const string CapCode = "adoption_cap";
    public const string BusyCode = "adoption_busy";
    public const string BusyMessage = "O anúncio já está em adoção (lendo do canal ou num lote aguardando aprovação). Aguarde terminar.";
    public const string ClosedBatchMessage = "Este lote foi recusado ou expirou: nada é lido de novo. Peça um lote novo.";
    public const string RefusedReason = "o lote foi recusado por quem aprova";
    public const string ExpiredReason = "o lote expirou sem aprovação";
    public const string SupersededReason = "a adoção foi pedida em lote";
    public const string NoLinkMessage = "Vincule o anúncio a um produto para poder adotá-lo.";
    public const string ConfirmMessage = "O anúncio no canal não muda agora. Você passa a poder editá-lo pelo sistema.";
    public const string AdoptedMessage = "Anúncio adotado: agora você edita por aqui";
    public const string ForbiddenReason = "o canal não deixou ler este anúncio";
    public const string IntegrationReason = "a resposta do canal veio fora do esperado";
    public const string NoAnswerReason = "o canal não respondeu; tente de novo mais tarde";
    public const int ReasonMax = 200;

    /// <summary>P6-14: teto padrão de anúncios por adoção em lote.</summary>
    public const int DefaultPerBatch = 50;

    /// <summary>P6-14: teto padrão de anúncios adotados por dia, por conta.</summary>
    public const int DefaultPerDay = 200;

    /// <summary>A prévia de um anúncio só vale por um tempo: lida há mais disto, a adoção pede a leitura de novo (o canal pode ter mudado).</summary>
    public static readonly TimeSpan ReadValidFor = TimeSpan.FromHours(1);

    /// <summary>
    /// Por que o anúncio não pode ser adotado, ou nulo (elegível): da conta, vinculado (o anúncio inteiro) a um produto confirmado, ativo, pausado ou em revisão,
    /// sem ficha. Encerrado, sem vínculo, de catálogo e com variações ficam fora.
    /// </summary>
    public static string? Refusal(Listing listing, bool linked)
    {
        ArgumentNullException.ThrowIfNull(listing);
        if (listing.Origin != ListingOrigin.Imported || listing.DraftId is not null)
        {
            return "O anúncio já tem ficha no sistema.";
        }

        if (listing.RemovedAt is not null)
        {
            return "O anúncio não está mais no canal.";
        }

        if (listing.Status == ListingStatus.Closed)
        {
            return "O anúncio está encerrado: não dá para adotar.";
        }

        if (listing.IsCatalog)
        {
            return "Anúncio de catálogo do canal: a adoção não vale para ele.";
        }

        if (listing.HasVariations)
        {
            return "Anúncio com variações: a adoção ainda não vale para ele.";
        }

        return linked ? null : NoLinkMessage;
    }

    public static string Cut(string text) => text.Length > ReasonMax ? text[..ReasonMax] : text;

    /// <summary>"47 adotados · 2 não elegíveis · 1 com erro".</summary>
    public static string Summary(int adopted, int notEligible, int failed)
    {
        var parts = new List<string> { adopted.ToString(CultureInfo.InvariantCulture) + (adopted == 1 ? " adotado" : " adotados") };
        if (notEligible > 0)
        {
            parts.Add(notEligible.ToString(CultureInfo.InvariantCulture) + (notEligible == 1 ? " não elegível" : " não elegíveis"));
        }

        if (failed > 0)
        {
            parts.Add(failed.ToString(CultureInfo.InvariantCulture) + " com erro");
        }

        return string.Join(" · ", parts);
    }
}

/// <summary>
/// Um anúncio na adoção (<c>marketplaces.listing_adoptions</c>, MKT-06i): a leitura do canal (a prévia, saneada e sem foto), o resultado e a ficha criada. Uma
/// linha por tentativa; a do lote nasce "esperando" quando o lote fica retido. O conteúdo lido fica fora da auditoria (texto do canal).
/// </summary>
[DocumentName("Adoção do anúncio")]
public sealed class ListingAdoption : Entity, IAuditable, IConcurrencyVersioned
{
    public const int ContentMax = 64_000;

    /// <summary>Uma adoção aberta (esperando, lendo ou lida) por anúncio da conta (revisão M4).</summary>
    public const string OpenIndex = "ux_listing_adoptions_open";

    public Guid AccountId { get; private set; }

    public Guid ListingId { get; private set; }

    public Guid? BatchId { get; private set; }

    public ListingAdoptionState State { get; private set; }

    /// <summary>A adoção do lote cria a ficha assim que a leitura chega (a confirmação foi a do lote); a de um anúncio espera a pessoa ver a prévia.</summary>
    public bool AutoAdopt { get; private set; }

    /// <summary>Ficou fora do lote por não ser elegível (não leu o canal nem conta no teto do dia).</summary>
    public bool Skipped { get; private set; }

    /// <summary>
    /// Encerrado sem ler o canal (revisão B1 e M3): o lote foi recusado ou expirou, ou a prévia avulsa foi substituída por um lote. Não volta pelo "Tentar de
    /// novo" do lote; o anúncio fica livre para uma adoção nova.
    /// </summary>
    public bool Cancelled { get; private set; }

    /// <summary>Quando a leitura entrou na fila (revisão M2): é por esta data que a linha conta no teto do dia; a que espera aprovação ainda não conta.</summary>
    public DateTimeOffset? QueuedAt { get; private set; }

    /// <summary>"Não adotado: {motivo}" (texto do sistema).</summary>
    public string? Reason { get; private set; }

    /// <summary>O conteúdo lido, já limpo (JSON pequeno, sem URL). Fora da auditoria.</summary>
    [NotAudited]
    public string? Content { get; private set; }

    [NotAudited]
    public string? ContentHash { get; private set; }

    public Guid? DraftId { get; private set; }

    public Guid? RequestedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public DateTimeOffset? AdoptedAt { get; private set; }

    public Guid? AdoptedBy { get; private set; }

    public uint Version { get; set; }

    public bool IsOpen => State is ListingAdoptionState.Waiting or ListingAdoptionState.Reading or ListingAdoptionState.Ready;

    public static ListingAdoption Create(Guid accountId, Guid listingId, Guid? batchId, bool autoAdopt, bool waiting, Guid? by, DateTimeOffset at) => new()
    {
        AccountId = accountId, ListingId = listingId, BatchId = batchId, AutoAdopt = autoAdopt, State = waiting ? ListingAdoptionState.Waiting : ListingAdoptionState.Reading,
        RequestedBy = by, CreatedAt = at, QueuedAt = waiting ? null : at,
    };

    /// <summary>O lote foi aprovado: a leitura pode sair e a linha passa a contar no teto do dia da aprovação.</summary>
    public void Release(DateTimeOffset at)
    {
        if (State == ListingAdoptionState.Waiting)
        {
            State = ListingAdoptionState.Reading;
            QueuedAt = at;
        }
    }

    /// <summary>Encerra sem ler (lote recusado ou expirado, prévia avulsa substituída por um lote): "não adotado" com o motivo, fora do "Tentar de novo".</summary>
    public void Close(string reason)
    {
        if (State is ListingAdoptionState.Waiting or ListingAdoptionState.Ready)
        {
            State = ListingAdoptionState.NotAdopted;
            Reason = ListingAdoptionRules.Cut(reason);
            Cancelled = true;
        }
    }

    /// <summary>"Tentar de novo" (CA 15): o não adotado volta a ler.</summary>
    public Result Retry()
    {
        if (State != ListingAdoptionState.NotAdopted || Skipped || Cancelled)
        {
            return Error.Conflict(ListingAdoptionRules.NotReadyCode, "Só o anúncio não adotado tenta de novo.");
        }

        State = ListingAdoptionState.Reading;
        Reason = null;
        return Result.Success();
    }

    /// <summary>Ler de novo (a prévia velha ou a pessoa pediu).</summary>
    public void ReadAgain()
    {
        if (State is ListingAdoptionState.Ready or ListingAdoptionState.Reading)
        {
            State = ListingAdoptionState.Reading;
        }
    }

    public void Read(string content, string hash, DateTimeOffset at)
    {
        Content = content.Length > ContentMax ? null : content;
        ContentHash = hash;
        ReadAt = at;
        State = Content is null ? ListingAdoptionState.NotAdopted : ListingAdoptionState.Ready;
        Reason = Content is null ? ListingAdoptionRules.IntegrationReason : null;
    }

    public void Fail(string reason)
    {
        State = ListingAdoptionState.NotAdopted;
        Reason = ListingAdoptionRules.Cut(reason);
    }

    public void JoinBatch(Guid batchId) => BatchId ??= batchId;

    public void Adopted(Guid draftId, Guid? by, DateTimeOffset at)
    {
        State = ListingAdoptionState.Adopted;
        DraftId = draftId;
        AdoptedBy = by;
        AdoptedAt = at;
        Reason = null;
    }

    public void Undone() => State = ListingAdoptionState.Undone;

    /// <summary>A recusa ao abrir o lote (não elegível): nasce "não adotado" com o motivo, sem ler o canal.</summary>
    public static ListingAdoption Refused(Guid accountId, Guid listingId, Guid batchId, string reason, Guid? by, DateTimeOffset at)
    {
        var item = Create(accountId, listingId, batchId, true, false, by, at);
        item.Skipped = true;
        item.Fail(reason);
        return item;
    }
}

/// <summary>
/// O lote de adoção (<c>marketplaces.adoption_batches</c>, MKT-06i CA 14, R-04): quem criou, quem aprovou, a prévia vista e os anúncios. Acima do limite de lote
/// da conta (MKT-00g2), fica <b>retido</b> até alguém com <c>marketplaces.approve</c> confirmar (quem pediu não aprova o próprio). Auditado; nunca apagado. A
/// adoção de um anúncio só também vira um lote de um (para o "Desfazer adoção").
/// </summary>
[DocumentName("Lote de adoção")]
public sealed class ListingAdoptionBatch : Entity, IAuditable, IConcurrencyVersioned
{
    public const int PreviewMax = 300;

    public Guid AccountId { get; private set; }

    public ListingAdoptionBatchState State { get; private set; }

    /// <summary>Lote de um anúncio só (a adoção pelo detalhe).</summary>
    public bool OneListing { get; private set; }

    public Guid[] ListingIds { get; private set; } = [];

    /// <summary>A prévia vista na confirmação ("12 elegíveis · 2 não elegíveis · 1 abaixo do mínimo").</summary>
    public string Preview { get; private set; } = string.Empty;

    public Guid? RequestedBy { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public Guid? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public uint Version { get; set; }

    /// <summary>O retido vale por 7 dias (como o pedido de situação da 06f).</summary>
    public static readonly TimeSpan ExpiresAfter = TimeSpan.FromDays(7);

    public static ListingAdoptionBatch Create(Guid accountId, IReadOnlyCollection<Guid> listingIds, bool oneListing, bool held, string preview, Guid? by, DateTimeOffset at) => new()
    {
        AccountId = accountId, ListingIds = listingIds.Distinct().ToArray(), OneListing = oneListing,
        State = held ? ListingAdoptionBatchState.Held : ListingAdoptionBatchState.Queued, Preview = preview.Length > PreviewMax ? preview[..PreviewMax] : preview,
        RequestedBy = by, RequestedAt = at,
    };

    public bool IsExpired(DateTimeOffset now) =>
        State == ListingAdoptionBatchState.Expired || (State == ListingAdoptionBatchState.Held && now - RequestedAt > ExpiresAfter);

    /// <summary>Só o lote na fila ou aprovado lê de novo pelo "Tentar de novo" (revisão B1).</summary>
    public bool CanRetry => State is ListingAdoptionBatchState.Queued or ListingAdoptionBatchState.Approved;

    /// <summary>Grava a expiração do retido vencido (revisão M3); devolve se expirou agora.</summary>
    public bool Expire(DateTimeOffset now)
    {
        if (State != ListingAdoptionBatchState.Held || !IsExpired(now))
        {
            return false;
        }

        State = ListingAdoptionBatchState.Expired;
        return true;
    }

    /// <summary>Aprovar ou recusar o lote retido (CA 14). Quem pediu não aprova o próprio (403); o retido há mais de 7 dias expira.</summary>
    public Result Decide(bool approve, Guid? by, DateTimeOffset at)
    {
        if (State != ListingAdoptionBatchState.Held)
        {
            return Error.Conflict(ListingStatusRules.InvalidCode, State == ListingAdoptionBatchState.Expired
                ? "O lote expirou: ficou mais de 7 dias sem aprovação. Peça de novo." : "Este lote não está aguardando aprovação.");
        }

        if (approve && IsExpired(at))
        {
            State = ListingAdoptionBatchState.Expired;
            return Error.Conflict(ListingStatusRequest.ExpiredCode, "O lote expirou: ficou mais de 7 dias sem aprovação. Peça de novo.");
        }

        if (approve && by is not null && by == RequestedBy)
        {
            return Error.Forbidden(ListingStatusRequest.SelfApprovalCode, "Quem pediu não aprova o próprio lote: outra pessoa com Aprovar confirma.");
        }

        State = approve ? ListingAdoptionBatchState.Approved : ListingAdoptionBatchState.Refused;
        DecidedBy = by;
        DecidedAt = at;
        return Result.Success();
    }
}
