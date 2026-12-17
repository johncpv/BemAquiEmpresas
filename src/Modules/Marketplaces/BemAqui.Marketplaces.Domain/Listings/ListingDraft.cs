using System.Globalization;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Situação da ficha do anúncio (MKT-06a CA 6). Gravada como texto, conferida aqui, sem <c>CHECK</c> fechado no banco (A-10). Texto de tela: "Rascunho",
/// "Pronta para publicar", "Publicando", "Conferindo no canal", "Em revisão no canal", "Publicado", "Reprovado pelo canal", "Não publicado: erro" e "Encerrado".
/// </summary>
public enum ListingDraftStatus
{
    Draft,
    Ready,
    Publishing,
    Checking,
    UnderReview,
    Published,
    Rejected,
    Failed,
    Closed,
}

/// <summary>Condição do produto anunciado. A ficha nasce "Novo".</summary>
public enum ListingCondition
{
    New,
    Used,
    Refurbished,
}

/// <summary>De onde veio o anúncio guardado (MKT-06a): importado do canal (todos os de hoje) ou publicado pelo sistema a partir de uma ficha (MKT-06d).</summary>
public enum ListingOrigin
{
    Imported,
    PublishedBySystem,

    /// <summary>MKT-06i: importado e adotado (a ficha nasceu do conteúdo lido do canal; o conteúdo passa a ser editado pelo sistema).</summary>
    Adopted,
}

/// <summary>MKT-06i: as origens cujo conteúdo é editado pelo sistema (a ficha é a fonte): publicado pelo sistema e adotado.</summary>
public static class ListingOrigins
{
    public static bool IsSystemManaged(ListingOrigin origin) => origin is ListingOrigin.PublishedBySystem or ListingOrigin.Adopted;
}

/// <summary>Como a conta aceita variações hoje (08 §8): todas num anúncio, ou um anúncio por variação agrupado pela família.</summary>
public enum VariationShape
{
    InListing,
    ListingPerVariation,
}

/// <summary>
/// Perfil de publicação da conta (MKT-06a CA 9 e 10), lido do canal pelo conector, por conta: o formato das variações, se o canal monta o título e o teto do
/// título que o canal declara. Guardado na conta com a hora da leitura (<c>channel_accounts.publish_profile</c>, jsonb pequeno e conferido) e relido com mais de
/// 24 h antes de publicar (R-19).
/// </summary>
public sealed record PublishProfile(VariationShape VariationShape, bool ChannelAssignsTitle, int? MaxTitleLength)
{
    /// <summary>Perfil com mais disto é relido antes de publicar (R-19).</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    /// <summary>Maior teto de título aceito do canal (entrada não confiável): fora de 1 a este valor, o perfil é recusado.</summary>
    public const int MaxTitleCeiling = 1000;

    public const int JsonMax = 200;

    public bool IsValid => Enum.IsDefined(VariationShape) && MaxTitleLength is null or (> 0 and <= MaxTitleCeiling);

    /// <summary>Texto curto e fechado para a coluna jsonb (só os três campos).</summary>
    public string ToJson() =>
        "{\"variationShape\":\"" + VariationShape + "\",\"channelAssignsTitle\":" + (ChannelAssignsTitle ? "true" : "false") + ",\"maxTitleLength\":"
        + (MaxTitleLength?.ToString(CultureInfo.InvariantCulture) ?? "null") + "}";

    /// <summary>Lê o que foi gravado; ilegível ou fora da forma = nulo (relido na próxima abertura).</summary>
    public static PublishProfile? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > JsonMax)
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("variationShape", out var shapeElement) || !Enum.TryParse<VariationShape>(shapeElement.GetString(), false, out var shape)
                || !root.TryGetProperty("channelAssignsTitle", out var assigns) || assigns.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False))
            {
                return null;
            }

            int? max = root.TryGetProperty("maxTitleLength", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.Number && m.TryGetInt32(out var value) ? value : null;
            var profile = new PublishProfile(shape, assigns.GetBoolean(), max);
            return profile.IsValid ? profile : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public static bool IsStale(DateTimeOffset? readAt, DateTimeOffset now) => readAt is null || now - readAt.Value > MaxAge;
}

/// <summary>Limites neutros dos textos da ficha (MKT-06a CA 13): o limite de cada canal é conferido na 06b.</summary>
public static class ListingDraftLimits
{
    public const int TitleMax = 200;
    public const int DescriptionMax = 5000;
    public const int AttributeValueMax = 255;
    public const int SkuMax = ListingLimits.SkuMax;
    public const int ListingTypeMax = 40;
    public const int CategoryMax = 40;
    public const int WarrantyMonthsMax = 120;
    public const int ManufacturingDaysMax = 365;
}

/// <summary>
/// Limpeza dos textos da ficha (MKT-06a CA 13): sem caractere de controle nem invisível de formatação (U+202E, U+200B), espaços repetidos juntados e cortado no
/// limite sem partir par substituto. A descrição guarda as quebras de linha (texto simples, P6-11); o título, não. Vazio vira <c>null</c>.
/// </summary>
public static class ListingDraftText
{
    public static string? Line(string? value, int max) => Clean(value, max, keepLines: false);

    public static string? Multiline(string? value, int max) => Clean(value, max, keepLines: true);

    private static string? Clean(string? value, int max, bool keepLines)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var text = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var builder = new StringBuilder(Math.Min(text.Length, max + 2));
        var lastSpace = true;
        var newlines = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == '\n' && keepLines)
            {
                // Até uma linha em branco seguida; espaço antes da quebra sai.
                while (builder.Length > 0 && builder[^1] == ' ')
                {
                    builder.Length--;
                }

                if (newlines < 2 && builder.Length > 0)
                {
                    builder.Append('\n');
                }

                newlines++;
                lastSpace = true;
                continue;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
            {
                continue;
            }

            if (Rune.IsControl(rune) || Rune.IsWhiteSpace(rune))
            {
                if (!lastSpace)
                {
                    builder.Append(' ');
                    lastSpace = true;
                }

                continue;
            }

            if (builder.Length + rune.Utf16SequenceLength > max)
            {
                break;
            }

            builder.Append(rune.ToString());
            lastSpace = false;
            newlines = 0;
        }

        var result = builder.ToString().Trim();
        return result.Length == 0 ? null : result.Length > max ? result[..max].Trim() : result;
    }
}

/// <summary>
/// Ficha do anúncio (<c>marketplaces.listing_drafts</c>, MKT-06a): o que o ERP quer publicar numa conta de canal. Uma por (conta, produto, tipo de anúncio) enquanto
/// não "Encerrado" (P6-04). <b>Sem preço nem quantidade</b> (R-11): os dois são calculados na hora de publicar (06d). Auditada; excluir o rascunho é exclusão
/// lógica e só vale antes de "Publicando" (CA 14). O produto é só um id (ADR 0006), conferido pelo contrato do Catálogo.
/// </summary>
[DocumentName("Ficha do anúncio")]
public sealed class ListingDraft : Entity, IAuditable, IConcurrencyVersioned, ISoftDeletable
{
    public const string OpenIndex = "ux_listing_drafts_open";

    public const string InvalidTransitionCode = "invalid_transition";

    public Guid AccountId { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary>Item de estoque do produto (para o aviso de disponível chegar à ficha).</summary>
    public Guid ItemId { get; private set; }

    /// <summary>Tipo de anúncio no canal (id do conector, ex.: o do Clássico); nulo = ainda não escolhido.</summary>
    public string? ListingType { get; private set; }

    public ListingDraftStatus Status { get; private set; } = ListingDraftStatus.Draft;

    public string? Title { get; private set; }

    /// <summary>Nome do grupo, quando o canal monta o título (perfil com <c>ChannelAssignsTitle</c>).</summary>
    public string? GroupName { get; private set; }

    public ListingCondition Condition { get; private set; } = ListingCondition.New;

    public int? WarrantyMonths { get; private set; }

    public int? ManufacturingDays { get; private set; }

    public string Sku { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary>
    /// A descrição é "Própria deste anúncio" (MKT-06c CA 8): editada na ficha. Falso: a descrição do anúncio é a de venda do produto, lida na hora (a coluna
    /// <see cref="Description"/> guarda só a cópia de quando a ficha nasceu).
    /// </summary>
    public bool DescriptionOwn { get; private set; }

    /// <summary>A pessoa escolheu as fotos (MKT-06c CA 1): vale o que está em <c>listing_draft_pictures</c>. Falso: as que servem, na ordem da galeria.</summary>
    public bool PicturesChosen { get; private set; }

    /// <summary>Uma foto escolhida saiu ou foi trocada na galeria do produto (CA 3): "A galeria do produto mudou: confira as fotos" até a pessoa salvar as fotos.</summary>
    public bool PicturesReview { get; private set; }

    /// <summary>Quando a descrição foi enviada ao canal (CA 10). Marca técnica, fora da auditoria.</summary>
    [NotAudited]
    public DateTimeOffset? DescriptionSentAt { get; private set; }

    /// <summary>Motivo da recusa da descrição pelo canal ("Descrição não enviada: {motivo}"), já limpo. Nulo depois de enviada.</summary>
    [NotAudited]
    public string? DescriptionError { get; private set; }

    /// <summary>A última resposta do canal sobre a descrição (enviada ou recusada): o freio do "Reenviar descrição" (achado B3 da 06c).</summary>
    [NotAudited]
    public DateTimeOffset? DescriptionTriedAt { get; private set; }

    public static readonly TimeSpan DescriptionResendWait = TimeSpan.FromMinutes(10);

    /// <summary>"Reenviar descrição" só quando o canal recusou e depois de <see cref="DescriptionResendWait"/> da última resposta (B3).</summary>
    public bool CanResendDescription(DateTimeOffset now) => DescriptionError is not null && (DescriptionTriedAt is null || DescriptionTriedAt <= now - DescriptionResendWait);

    /// <summary>Categoria do canal (06b).</summary>
    public string? CategoryId { get; private set; }

    /// <summary>MKT-06e: o produto da ficha é o pai de uma grade; publica-se com as variações (preço, estoque e vínculo por variação).</summary>
    public bool HasGrade { get; private set; }

    /// <summary>MKT-06e (R-19): o formato de variações da conta visto na prévia confirmada; relido antes de criar, diferente para sem chamar o canal.</summary>
    public VariationShape? PreviewShape { get; private set; }

    /// <summary>MKT-06e: o formato da conta já foi relido no canal nesta tentativa (só uma vez por tentativa). Marca técnica, fora da auditoria.</summary>
    [NotAudited]
    public DateTimeOffset? ShapeCheckedAt { get; private set; }

    /// <summary>Já passou por "Publicando": não é mais excluída, só encerrada (06f).</summary>
    public bool PublishStarted { get; private set; }

    /// <summary>
    /// Chave da tentativa de criar (MKT-06d CA 4, R-05): id único gravado <b>antes</b> da chamada; o conector a leva ao canal quando ele aceita uma referência e a
    /// procura do "Conferindo no canal" usa para reconhecer o anúncio. "Tentar de novo" troca a chave.
    /// </summary>
    public Guid? PublishAttemptKey { get; private set; }

    /// <summary>Quando "Publicar" foi confirmado neste ciclo (a procura só aceita anúncio criado depois disto, CA 7). "Tentar de novo" mantém.</summary>
    public DateTimeOffset? PublishStartedAt { get; private set; }

    /// <summary>
    /// Quando a tentativa atual começou ("Publicar" ou "Tentar de novo"; revisão M2 da 06d): as esperas da tentativa (fotos, perfil, teto do "em dobro") contam
    /// daqui. O <see cref="PublishStartedAt"/> fica só como o "desde" da procura.
    /// </summary>
    public DateTimeOffset? PublishAttemptAt { get; private set; }

    /// <summary>
    /// Última vez que a conferência diária pôs esta ficha na fila (revisão B3 da 06d): a rodada pega primeiro as que estão há mais tempo sem conferir, para que as
    /// fichas além do teto da rodada também sejam relidas. Marca técnica, fora da auditoria.
    /// </summary>
    [NotAudited]
    public DateTimeOffset? FollowUpAt { get; private set; }

    /// <summary>
    /// A chamada de criar saiu para o canal e a resposta ainda não foi gravada (CA 7). Gravada antes da chamada: uma nova execução que encontra a marca nunca cria
    /// de novo, vai para "Conferindo no canal". Marca técnica, fora da auditoria.
    /// </summary>
    [NotAudited]
    public DateTimeOffset? CreateSentAt { get; private set; }

    /// <summary>A próxima execução procura o anúncio antes de criar ("Tentar de novo", CA 8). Marca técnica, fora da auditoria.</summary>
    [NotAudited]
    public bool PublishSearchFirst { get; private set; }

    /// <summary>A versão da prévia confirmada por quem publicou (CA 3).</summary>
    public string? PreviewVersion { get; private set; }

    /// <summary>O preço da prévia confirmada (R$ por unidade vendida, 2 casas): a execução nunca publica outro (CA 6).</summary>
    public decimal? PreviewPrice { get; private set; }

    /// <summary>A quantidade da prévia confirmada: a execução para se o estoque publicado ficou menor (CA 6).</summary>
    public int? PreviewQuantity { get; private set; }

    /// <summary>Quem confirmou "Publicar" (ou "Tentar de novo"): recebe o aviso da pendência (CA 10) e fica no vínculo nascido (CA 5).</summary>
    public Guid? PublishedBy { get; private set; }

    /// <summary>Impressão digital do conteúdo publicado (CA 5): a 06f compara para saber o que mudou.</summary>
    public string? PublishedContentHash { get; private set; }

    /// <summary>MKT-06f CA 6 (R-21): o produto mudou depois da publicação em algo que a ficha usa ("O produto mudou"). Nada é enviado sozinho.</summary>
    public DateTimeOffset? ProductChangedAt { get; private set; }

    /// <summary>MKT-06f CA 6: os campos do produto que mudaram (códigos separados por vírgula: <c>name,gallery</c>), ou nulo.</summary>
    public string? ChangedFields { get; private set; }

    /// <summary>
    /// MKT-06f CA 5 (R-02): "Trazer para a ficha" deixou as fotos como estão no canal ("do canal"), sem baixar imagem: as fotos não vão no "Enviar alterações"
    /// até a pessoa escolher as fotos de novo.
    /// </summary>
    public bool PicturesFromChannel { get; private set; }

    /// <summary>MKT-06f CA 2: "Enviar alterações" confirmado e ainda sem resposta do canal (a fila envia o último conteúdo). Marca técnica, fora da auditoria.</summary>
    [NotAudited]
    public DateTimeOffset? ChannelUpdateAt { get; private set; }

    /// <summary>
    /// MKT-06f (revisão M2): a impressão digital do conteúdo que quem tem <c>marketplaces.publish</c> confirmou no "Enviar alterações". Na execução, a ficha
    /// diferente desta não vai ao canal ("A ficha mudou depois da confirmação: envie de novo"). Marca técnica, fora da auditoria.
    /// </summary>
    [NotAudited]
    public string? ChannelUpdateFingerprint { get; private set; }

    /// <summary>MKT-06f CA 2: "Alteração recusada pelo canal: {motivo}", já limpo; nulo depois de aceita. Marca técnica, fora da auditoria.</summary>
    [NotAudited]
    public string? ChannelUpdateError { get; private set; }

    /// <summary>MKT-06f: quando o canal aceitou as últimas alterações ("Alterações enviadas"). Marca técnica, fora da auditoria.</summary>
    [NotAudited]
    public DateTimeOffset? ChannelUpdatedAt { get; private set; }

    /// <summary>
    /// MKT-06f CA 1: a ficha publicada (no ar, com um anúncio só) também é editada; o que muda vai pelo "Enviar alterações". A família de anúncios (um por
    /// variação) fica fora desta história.
    /// </summary>
    public bool IsPublishedEditable => Status == ListingDraftStatus.Published && !(HasGrade && PreviewShape == VariationShape.ListingPerVariation);

    /// <summary>O conteúdo da ficha pode ser alterado: em Rascunho, Pronta ou publicada (CA 1).</summary>
    public bool CanEditContent => IsEditable || IsPublishedEditable;

    /// <summary>Motivo da revisão do canal (CA 10), já limpo: sem HTML, sem link, até 500.</summary>
    public string? ModerationReason { get; private set; }

    /// <summary>Como corrigir, segundo o canal (CA 10), já limpo.</summary>
    public string? ModerationRemedy { get; private set; }

    /// <summary>A seção da ficha que o canal apontou (<c>product</c>, <c>category</c>, <c>media</c>), quando ele indica.</summary>
    public string? ModerationSection { get; private set; }

    /// <summary>Por que a publicação parou ou não terminou (texto do sistema, nunca do canal sem limpeza): "A prévia mudou: confira de novo".</summary>
    public string? PublishNote { get; private set; }

    public Guid? CreatedBy { get; private set; }

    /// <summary>MKT-06g: o lote de publicação que criou a ficha (nulo na ficha feita uma a uma).</summary>
    public Guid? BatchId { get; private set; }

    /// <summary>MKT-06i: o anúncio importado que a ficha adotou (nulo na ficha feita pelo sistema).</summary>
    public Guid? AdoptedFromListingId { get; private set; }

    /// <summary>MKT-06i: quando a ficha nasceu da adoção. Enquanto <see cref="UpdatedAt"/> for igual a ele, a ficha não foi editada e a adoção pode ser desfeita.</summary>
    public DateTimeOffset? AdoptedAt { get; private set; }

    /// <summary>MKT-06i: quem adotou.</summary>
    public Guid? AdoptedBy { get; private set; }

    /// <summary>
    /// MKT-06g CA 2 e 4: a categoria veio da 1ª sugestão do canal pelo título, sem ninguém conferir ("Sugerida: confira"). Enquanto verdadeiro, a ficha não fica
    /// "Pronta" (nada aceito em silêncio); aceitar ou trocar a categoria desmarca.
    /// </summary>
    public bool CategorySuggested { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Quando a lista de pendências ou a situação mudou pela última vez. Fora da auditoria: é marca técnica do recálculo.</summary>
    [NotAudited]
    public DateTimeOffset? IssuesAt { get; private set; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public uint Version { get; set; }

    public bool IsEditable => Status is ListingDraftStatus.Draft or ListingDraftStatus.Ready;

    public bool IsOpen => Status != ListingDraftStatus.Closed;

    /// <summary>Nasce em Rascunho, com o que o produto já sabe (CA 3): título = nome de venda, prazo, descrição, garantia do item e SKU = código do produto.</summary>
    public static ListingDraft Create(
        Guid accountId, Guid productId, Guid itemId, string? listingType, string? title, int? manufacturingDays, string? description, int? warrantyMonths, string sku,
        Guid? by, DateTimeOffset at, bool grade = false) => new()
        {
            HasGrade = grade,
            AccountId = accountId,
            ProductId = productId,
            ItemId = itemId,
            ListingType = ListingDraftText.Line(listingType, ListingDraftLimits.ListingTypeMax),
            Title = ListingDraftText.Line(title, ListingDraftLimits.TitleMax),
            ManufacturingDays = manufacturingDays is >= 0 and <= ListingDraftLimits.ManufacturingDaysMax ? manufacturingDays : null,
            Description = ListingDraftText.Multiline(description, ListingDraftLimits.DescriptionMax),
            WarrantyMonths = warrantyMonths is > 0 and <= ListingDraftLimits.WarrantyMonthsMax ? warrantyMonths : null,
            Sku = ListingDraftText.Line(sku, ListingDraftLimits.SkuMax) ?? string.Empty,
            CreatedBy = by,
            CreatedAt = at,
            UpdatedAt = at,
        };

    /// <summary>
    /// MKT-06i CA 3: a ficha nasce do conteúdo lido do canal (já limpo e cortado pelos limites neutros), direto em "Publicado", ligada ao anúncio adotado, com a
    /// impressão digital do conteúdo lido. O título que o canal monta (modelo novo) vira "Nome do grupo". A descrição lida é "Própria deste anúncio"; sem descrição
    /// lida, fica a do produto. As fotos ficam "do canal" (referência pelo id, sem baixar imagem, R-02). Nada aqui chama o canal.
    /// </summary>
    public static ListingDraft FromAdoption(
        Guid accountId, Guid productId, Guid itemId, Guid listingId, AdoptionRead read, string contentHash, string sku, int? warrantyMonths, int? manufacturingDays,
        string? productDescription, Guid? by, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        var title = ListingDraftText.Line(read.Title, ListingDraftLimits.TitleMax);
        var description = ListingDraftText.Multiline(read.Description, ListingDraftLimits.DescriptionMax);
        var type = ListingDraftText.Line(read.ListingType, ListingDraftLimits.ListingTypeMax);
        var category = ListingDraftText.Line(read.CategoryId, ListingDraftLimits.CategoryMax);
        return new ListingDraft
        {
            AccountId = accountId,
            ProductId = productId,
            ItemId = itemId,
            ListingType = ChannelValues.IsExternalId(type) ? type : null,
            Status = ListingDraftStatus.Published,
            Title = read.GroupTitle ? null : title,
            GroupName = read.GroupTitle ? title : null,
            Condition = read.Condition is { } c && Enum.IsDefined(c) ? c : ListingCondition.New,
            WarrantyMonths = warrantyMonths is > 0 and <= ListingDraftLimits.WarrantyMonthsMax ? warrantyMonths : null,
            ManufacturingDays = manufacturingDays is >= 0 and <= ListingDraftLimits.ManufacturingDaysMax ? manufacturingDays : null,
            Sku = ListingDraftText.Line(sku, ListingDraftLimits.SkuMax) ?? string.Empty,
            Description = description ?? ListingDraftText.Multiline(productDescription, ListingDraftLimits.DescriptionMax),
            DescriptionOwn = description is not null,
            CategoryId = ChannelValues.IsExternalId(category) ? category : null,
            PicturesFromChannel = true,
            PublishStarted = true,
            PublishedBy = by,
            PublishedContentHash = contentHash,
            AdoptedFromListingId = listingId,
            AdoptedAt = at,
            AdoptedBy = by,
            CreatedBy = by,
            CreatedAt = at,
            UpdatedAt = at,
        };
    }

    public const string UndoNotAllowedCode = "adoption_undo_not_allowed";

    /// <summary>MKT-06i CA 16: a ficha adotada ainda não foi editada nem enviou nada ao canal: "Desfazer adoção" vale.</summary>
    public bool CanUndoAdoption => AdoptedAt is { } adopted && UpdatedAt == adopted && !IsDeleted && Status == ListingDraftStatus.Published && ChannelUpdateAt is null
        && ChannelUpdatedAt is null;

    /// <summary>MKT-06i CA 16: "Desfazer adoção" apaga a ficha (exclusão lógica); depois da primeira edição não vale (a ficha é encerrada pela 06f).</summary>
    public Result UndoAdoption(DateTimeOffset at)
    {
        if (!CanUndoAdoption)
        {
            return Error.Conflict(UndoNotAllowedCode, "A ficha já foi editada: não dá para desfazer a adoção. Para parar de editar por aqui, encerre o anúncio pela ficha.");
        }

        MarkDeleted(at);
        return Result.Success();
    }

    /// <summary>Salvar a ficha (CA 7): só em Rascunho ou Pronta; os textos são limpos e cortados aqui (CA 13).</summary>
    public Result Edit(
        string? title, string? groupName, ListingCondition condition, int? warrantyMonths, int? manufacturingDays, string? listingType, string? description, DateTimeOffset at)
    {
        if (!CanEditContent)
        {
            return Error.Conflict(InvalidTransitionCode, "A ficha só pode ser alterada em Rascunho, Pronta para publicar ou publicada.");
        }

        var fields = new Dictionary<string, string[]>();
        if (!Enum.IsDefined(condition))
        {
            fields["condition"] = ["Escolha a condição."];
        }

        if (warrantyMonths is < 0 or > ListingDraftLimits.WarrantyMonthsMax)
        {
            fields["warrantyMonths"] = [$"Informe de 0 a {ListingDraftLimits.WarrantyMonthsMax} meses, ou deixe vazio."];
        }

        if (manufacturingDays is < 0 or > ListingDraftLimits.ManufacturingDaysMax)
        {
            fields["manufacturingDays"] = [$"Informe de 0 a {ListingDraftLimits.ManufacturingDaysMax} dias, ou deixe vazio."];
        }

        var type = ListingDraftText.Line(listingType, ListingDraftLimits.ListingTypeMax);
        if (type is not null && !ChannelValues.IsExternalId(type))
        {
            fields["listingType"] = ["Escolha um tipo de anúncio da lista."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os campos da ficha.", fields);
        }

        Title = ListingDraftText.Line(title, ListingDraftLimits.TitleMax);
        GroupName = ListingDraftText.Line(groupName, ListingDraftLimits.TitleMax);
        Condition = condition;
        WarrantyMonths = warrantyMonths is 0 ? null : warrantyMonths;
        ManufacturingDays = manufacturingDays;
        ListingType = type;
        // MKT-06c: a descrição tem salvar próprio na seção "Fotos e descrição"; nula aqui mantém a que está.
        if (description is not null)
        {
            Description = ListingDraftText.Multiline(description, ListingDraftLimits.DescriptionMax);
        }

        UpdatedAt = at;
        return Result.Success();
    }

    /// <summary>
    /// Escolher a categoria do canal (MKT-06b CA 6): só em Rascunho ou Pronta; o id tem a forma conferida (letras, dígitos, <c>_</c> e <c>-</c>, até 40). Quem
    /// confere que a categoria é folha com publicação permitida é o serviço, pelo cache da plataforma. A mesma de antes não muda nada (falso).
    /// </summary>
    public Result<bool> SetCategory(string categoryId, DateTimeOffset at)
    {
        if (!IsEditable)
        {
            return Error.Conflict(InvalidTransitionCode, "A ficha só pode ser alterada em Rascunho ou Pronta para publicar.");
        }

        if (!ChannelValues.IsExternalId(categoryId))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha uma categoria da lista.",
                new Dictionary<string, string[]> { ["categoryId"] = ["Escolha uma categoria da lista."] });
        }

        if (CategoryId == categoryId)
        {
            // MKT-06g: escolher a mesma categoria sugerida é conferir (aceitar).
            if (!CategorySuggested)
            {
                return false;
            }

            CategorySuggested = false;
            UpdatedAt = at;
            return true;
        }

        CategoryId = categoryId;
        CategorySuggested = false;
        UpdatedAt = at;
        return true;
    }

    /// <summary>MKT-06g: a ficha nasce do lote de publicação (só na criação, antes de gravar).</summary>
    public void JoinBatch(Guid batchId) => BatchId ??= batchId;

    /// <summary>
    /// MKT-06g CA 2: a 1ª sugestão do canal vira a categoria da ficha do lote, marcada "Sugerida: confira". Só em ficha editável sem categoria (nunca troca a que
    /// alguém escolheu); o id tem a forma conferida. Falso quando nada muda.
    /// </summary>
    public bool SuggestCategory(string categoryId, DateTimeOffset at)
    {
        if (!IsEditable || CategoryId is not null || !ChannelValues.IsExternalId(categoryId))
        {
            return false;
        }

        CategoryId = categoryId;
        CategorySuggested = true;
        UpdatedAt = at;
        return true;
    }

    /// <summary>MKT-06g CA 3: "Aceitar as categorias sugeridas" (só as selecionadas): a categoria fica conferida. Falso quando não havia sugestão.</summary>
    public bool AcceptSuggestedCategory(DateTimeOffset at)
    {
        if (!IsEditable || !CategorySuggested)
        {
            return false;
        }

        CategorySuggested = false;
        UpdatedAt = at;
        return true;
    }

    /// <summary>Uma mudança na ficha técnica conta como alteração da ficha (a data de alteração anda).</summary>
    public void Touch(DateTimeOffset at) => UpdatedAt = at;

    /// <summary>Salvar as fotos (MKT-06c CA 1): a escolha passa a valer e o aviso "a galeria mudou" sai. Só em Rascunho ou Pronta.</summary>
    public Result ChoosePictures(DateTimeOffset at)
    {
        if (!CanEditContent)
        {
            return Error.Conflict(InvalidTransitionCode, "A ficha só pode ser alterada em Rascunho, Pronta para publicar ou publicada.");
        }

        PicturesChosen = true;
        PicturesReview = false;
        PicturesFromChannel = false;
        UpdatedAt = at;
        return Result.Success();
    }

    /// <summary>Uma foto escolhida saiu ou foi trocada na galeria (CA 3). Já marcada: nada muda (falso, nada a gravar).</summary>
    public bool MarkGalleryChanged(DateTimeOffset at)
    {
        if (PicturesReview || !IsEditable)
        {
            return false;
        }

        PicturesReview = true;
        UpdatedAt = at;
        return true;
    }

    /// <summary>
    /// A descrição do anúncio (CA 8): <paramref name="own"/> verdadeiro guarda o texto como "Própria deste anúncio"; falso volta à do produto (a coluna guarda a
    /// cópia atual). Texto simples com quebras de linha, limpo e cortado no limite neutro. Sem mudança: nada (falso).
    /// </summary>
    public Result<bool> SetDescription(string? text, bool own, DateTimeOffset at)
    {
        if (!CanEditContent)
        {
            return Error.Conflict(InvalidTransitionCode, "A ficha só pode ser alterada em Rascunho, Pronta para publicar ou publicada.");
        }

        var clean = ListingDraftText.Multiline(text, ListingDraftLimits.DescriptionMax);
        if (Description == clean && DescriptionOwn == own)
        {
            return false;
        }

        Description = clean;
        DescriptionOwn = own;
        UpdatedAt = at;
        return true;
    }

    /// <summary>A descrição foi aceita pelo canal (CA 10).</summary>
    public void DescriptionSent(DateTimeOffset at)
    {
        DescriptionSentAt = at;
        DescriptionTriedAt = at;
        DescriptionError = null;
    }

    /// <summary>O canal recusou a descrição (CA 10): o anúncio continua publicado com "Descrição não enviada: {motivo}".</summary>
    public void DescriptionRejected(string reason, DateTimeOffset at)
    {
        DescriptionSentAt = null;
        DescriptionTriedAt = at;
        DescriptionError = reason.Length > ListingMediaLimits.ReasonMax ? reason[..ListingMediaLimits.ReasonMax] : reason;
    }

    /// <summary>
    /// Rascunho ⇄ Pronta é calculada pelas pendências (CA 7): sem pendência, Pronta; com, Rascunho. Fora dessas duas, nada muda. Só mexe na ficha quando a lista
    /// de pendências (<paramref name="listChanged"/>) ou a situação muda: recálculo sem mudança não grava, não troca a versão e não gera auditoria.
    /// </summary>
    public bool ApplyIssues(int openIssues, bool listChanged, DateTimeOffset at)
    {
        var next = ComputedStatus(openIssues);
        var statusChanged = next != Status;
        if (!listChanged && !statusChanged)
        {
            return false;
        }

        Status = next;
        IssuesAt = at;
        return statusChanged;
    }

    /// <summary>A situação que a ficha teria com estas pendências, sem mudar nada (a leitura da ficha calcula em memória).</summary>
    public ListingDraftStatus ComputedStatus(int openIssues) =>
        !IsEditable ? Status : openIssues == 0 ? ListingDraftStatus.Ready : ListingDraftStatus.Draft;

    /// <summary>
    /// "Corrigir" (Reprovado pelo canal ou Não publicado: erro): a ficha volta a Rascunho para ser corrigida; as pendências são recalculadas em seguida.
    /// </summary>
    public Result Reopen(DateTimeOffset at) => IsStuck
        ? TransitionTo(ListingDraftStatus.Draft, at)
        : Error.Conflict(InvalidTransitionCode, "Só a ficha reprovada pelo canal ou com erro ao publicar volta por Corrigir.");

    /// <summary>Reprovada pelo canal ou com erro ao publicar: precisa de uma saída (Corrigir, Encerrar ou Excluir), senão prende o produto no índice único.</summary>
    public bool IsStuck => Status is ListingDraftStatus.Rejected or ListingDraftStatus.Failed;

    /// <summary>Transição pedida pelas histórias de publicar (06d, 06f); a que não está na máquina dá 409 <c>invalid_transition</c> (CA 6).</summary>
    public Result TransitionTo(ListingDraftStatus next, DateTimeOffset at)
    {
        if (!ListingDraftTransitions.IsAllowed(Status, next))
        {
            return Error.Conflict(InvalidTransitionCode, $"A ficha não pode ir de \"{ListingDraftTransitions.Label(Status)}\" para \"{ListingDraftTransitions.Label(next)}\".");
        }

        Status = next;
        PublishStarted |= next == ListingDraftStatus.Publishing;
        UpdatedAt = at;
        return Result.Success();
    }

    /// <summary>
    /// "Publicar no {canal}" confirmado (MKT-06d CA 4): Pronta → Publicando, com a chave da tentativa, a prévia vista (versão, preço e quantidade) e quem publicou.
    /// </summary>
    public Result StartPublish(Guid attemptKey, string previewVersion, decimal price, int quantity, Guid? by, DateTimeOffset at, VariationShape? shape = null)
    {
        var moved = TransitionTo(ListingDraftStatus.Publishing, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        PublishAttemptKey = attemptKey;
        // Revisão A1: na ficha de grade que já tentou, o início do ciclo fica (a procura cobre as tentativas anteriores).
        PublishStartedAt = HasGrade && PublishStartedAt is not null ? PublishStartedAt : at;
        PublishAttemptAt = at;
        FollowUpAt = null;
        CreateSentAt = null;
        PublishSearchFirst = false;
        PreviewVersion = previewVersion;
        PreviewPrice = price;
        PreviewQuantity = quantity;
        PreviewShape = HasGrade ? shape : null;
        ShapeCheckedAt = null;
        PublishedBy = by;
        PublishNote = null;
        ClearModeration();
        return Result.Success();
    }

    /// <summary>
    /// "Tentar de novo só as que faltam" (MKT-06e CA 8): a ficha "Publicado em parte" (formato família) volta a "Publicando" só para as variações com erro; nada
    /// do que já foi publicado é repetido (cada variação tem a sua chave).
    /// </summary>
    public Result RetryMissing(Guid? by, DateTimeOffset at)
    {
        if (!HasGrade || PreviewShape != VariationShape.ListingPerVariation || Status != ListingDraftStatus.Published)
        {
            return Error.Conflict(InvalidTransitionCode, "Só a ficha publicada em parte, com um anúncio por variação, tenta de novo as que faltam.");
        }

        var moved = TransitionTo(ListingDraftStatus.Publishing, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        PublishAttemptAt = at;
        FollowUpAt = null;
        CreateSentAt = null;
        ShapeCheckedAt = null;
        PublishedBy = by;
        PublishNote = null;
        return Result.Success();
    }

    /// <summary>O formato da conta foi relido no canal e é o da prévia (R-19): não relê de novo nesta tentativa.</summary>
    public void ShapeChecked(DateTimeOffset at) => ShapeCheckedAt = at;

    /// <summary>
    /// A publicação em família terminou (MKT-06e CA 7 e 8): nenhuma publicada vira "Não publicado: erro"; todas, "Publicado" (ou "Em revisão no canal"); parte,
    /// "Publicado" com a nota "Publicado em parte: 4 de 5" e o motivo da que falhou.
    /// </summary>
    public Result FinishFamily(int published, int total, bool underReview, string? failure, string contentHash, DateTimeOffset at)
    {
        if (published <= 0)
        {
            return MarkFailed(failure ?? "Nenhuma variação foi publicada. Confira no canal e use Tentar de novo.", at);
        }

        var moved = MarkCreated(underReview, contentHash, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        PublishNote = published < total ? Cut(ListingVariationRules.Partial(published, total) + (failure is null ? string.Empty : " " + failure), ListingDraftRules.MessageMax) : null;
        return Result.Success();
    }

    /// <summary>
    /// "Tentar de novo" (CA 8): "Não publicado: erro" → Publicando, com <b>nova</b> chave e procura antes de criar. O início do ciclo fica (a procura cobre as
    /// tentativas anteriores).
    /// </summary>
    public Result RetryPublish(Guid attemptKey, Guid? by, DateTimeOffset at)
    {
        if (Status != ListingDraftStatus.Failed)
        {
            return Error.Conflict(InvalidTransitionCode, "Só a ficha \"Não publicado: erro\" é publicada de novo por Tentar de novo.");
        }

        var moved = TransitionTo(ListingDraftStatus.Publishing, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        ShapeCheckedAt = null;

        PublishAttemptKey = attemptKey;
        PublishStartedAt ??= at;
        PublishAttemptAt = at;
        FollowUpAt = null;
        CreateSentAt = null;
        PublishSearchFirst = true;
        PublishedBy = by;
        PublishNote = null;
        return Result.Success();
    }

    /// <summary>A chamada de criar vai sair agora (CA 7): a marca é gravada antes dela, com a impressão digital do conteúdo enviado (a conferência usa).</summary>
    public void MarkCreateSent(string contentHash, DateTimeOffset at)
    {
        CreateSentAt = at;
        PublishedContentHash = contentHash;
    }

    /// <summary>O erro veio antes do envio (sem acesso, limite de taxa): a criação não saiu e pode ser repetida pela fila (CA 9).</summary>
    public void CreateNotSent() => CreateSentAt = null;

    /// <summary>A conferência diária pôs a ficha na fila agora (revisão B3): a próxima rodada começa pelas que estão há mais tempo sem conferir.</summary>
    public void FollowedUp(DateTimeOffset at) => FollowUpAt = at;

    /// <summary>A procura antes de criar terminou sem achar: a criação segue.</summary>
    public void SearchDone() => PublishSearchFirst = false;

    /// <summary>
    /// A publicação parou antes de chamar o canal (CA 4a e 4c): algo saiu da regra ou o canal apontou o que corrigir. Volta a Rascunho com o motivo (as pendências,
    /// recalculadas em seguida, fazem a ficha voltar a Pronta quando nada falta). Nada foi criado: a ficha volta a poder ser excluída.
    /// </summary>
    public Result StopPublish(string note, DateTimeOffset at)
    {
        var moved = TransitionTo(ListingDraftStatus.Draft, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        PublishNote = Cut(note, ListingDraftRules.MessageMax);
        PublishStarted = false;
        PublishAttemptKey = null;
        PublishStartedAt = null;
        PublishAttemptAt = null;
        CreateSentAt = null;
        PublishSearchFirst = false;
        PreviewVersion = null;
        PreviewPrice = null;
        PreviewQuantity = null;
        PreviewShape = null;
        ShapeCheckedAt = null;
        return Result.Success();
    }

    /// <summary>Sem resposta certa da criação (CA 7): "Conferindo no canal"; a criação não é repetida pela fila.</summary>
    public Result MarkChecking(DateTimeOffset at) => Status == ListingDraftStatus.Checking ? Result.Success() : TransitionTo(ListingDraftStatus.Checking, at);

    /// <summary>A criação foi aceita, ou a procura achou o anúncio (CA 5): situação lida do canal e a impressão digital do conteúdo publicado.</summary>
    public Result MarkCreated(bool underReview, string contentHash, DateTimeOffset at)
    {
        var moved = TransitionTo(underReview ? ListingDraftStatus.UnderReview : ListingDraftStatus.Published, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        PublishedContentHash = contentHash;
        CreateSentAt = null;
        PublishSearchFirst = false;
        PublishNote = null;
        return Result.Success();
    }

    /// <summary>
    /// "Reprovado pelo canal" (CA 9 e 10): recusa da criação ou revisão que pede correção, esconde ou cancela. Motivo e como corrigir já limpos. Mesma situação e
    /// mesmo motivo: nada muda (falso).
    /// </summary>
    public Result<bool> MarkRejected(string reason, string? remedy, string? section, DateTimeOffset at)
    {
        if (Status == ListingDraftStatus.Rejected && ModerationReason == reason && ModerationRemedy == remedy && ModerationSection == section)
        {
            return false;
        }

        if (Status != ListingDraftStatus.Rejected)
        {
            var moved = TransitionTo(ListingDraftStatus.Rejected, at);
            if (moved.IsFailure)
            {
                return moved.Error!;
            }
        }

        ModerationReason = Cut(reason, ListingModerationLimits.TextMax);
        ModerationRemedy = remedy is null ? null : Cut(remedy, ListingModerationLimits.TextMax);
        ModerationSection = section;
        CreateSentAt = null;
        UpdatedAt = at;
        return true;
    }

    /// <summary>A revisão do canal: aguardando (Em revisão) ou aprovado (Publicado). Mesma situação: nada muda (falso).</summary>
    public Result<bool> MarkModeration(bool approved, DateTimeOffset at)
    {
        var next = approved ? ListingDraftStatus.Published : ListingDraftStatus.UnderReview;
        if (Status == next)
        {
            return false;
        }

        var moved = TransitionTo(next, at);
        if (moved.IsFailure)
        {
            return moved.Error!;
        }

        ClearModeration();
        return true;
    }

    /// <summary>"Não publicado: erro" (CA 8): as conferências não acharam o anúncio, ou o canal não respondeu do jeito esperado.</summary>
    public Result MarkFailed(string note, DateTimeOffset at)
    {
        var moved = TransitionTo(ListingDraftStatus.Failed, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        PublishNote = Cut(note, ListingDraftRules.MessageMax);
        CreateSentAt = null;
        PublishSearchFirst = false;
        return Result.Success();
    }

    /// <summary>Reprovado sem volta (CA 12): o canal cancelou e não aceita correção. A ficha vai a "Encerrado" com o motivo.</summary>
    public Result CloseByChannel(string reason, DateTimeOffset at)
    {
        var moved = TransitionTo(ListingDraftStatus.Closed, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        ModerationReason = Cut(reason, ListingModerationLimits.TextMax);
        ModerationRemedy = null;
        return Result.Success();
    }

    /// <summary>
    /// MKT-06f CA 2: "Enviar alterações" confirmado: a fila envia o conteúdo da ficha, que precisa ser o confirmado (<paramref name="fingerprint"/>, revisão M2).
    /// A recusa anterior sai.
    /// </summary>
    public Result RequestChannelUpdate(DateTimeOffset at, string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        if (!IsPublishedEditable)
        {
            return Error.Conflict(InvalidTransitionCode, "Só a ficha publicada envia alterações ao canal.");
        }

        ChannelUpdateAt = at;
        ChannelUpdateFingerprint = fingerprint;
        ChannelUpdateError = null;
        return Result.Success();
    }

    public const string ChangedAfterConfirmationMessage = "A ficha mudou depois da confirmação: confira o que muda no canal e envie de novo.";

    /// <summary>MKT-06f (revisão M2): o conteúdo de agora é o confirmado no "Enviar alterações".</summary>
    public bool IsConfirmedContent(string fingerprint) => string.Equals(ChannelUpdateFingerprint, fingerprint, StringComparison.Ordinal);

    /// <summary>MKT-06f (revisão M2): o envio confirmado não vai (a ficha mudou depois da confirmação); o motivo fica na ficha e o publicado continua o de antes.</summary>
    public void ChannelUpdateCancelled(string message)
    {
        ChannelUpdateAt = null;
        ChannelUpdateFingerprint = null;
        ChannelUpdateError = Cut(message, ListingDraftRules.MessageMax);
    }

    /// <summary>MKT-06f CA 2: o canal aceitou as alterações: a impressão digital publicada é a do conteúdo enviado ("Alterações enviadas").</summary>
    public void ChannelUpdateAccepted(string contentHash, DateTimeOffset at)
    {
        PublishedContentHash = contentHash;
        ChannelUpdateAt = null;
        ChannelUpdateFingerprint = null;
        ChannelUpdateError = null;
        ChannelUpdatedAt = at;
    }

    /// <summary>MKT-06f CA 2: "Alteração recusada pelo canal: {motivo}", sem nova tentativa; o publicado continua o de antes.</summary>
    public void ChannelUpdateRejected(string reason)
    {
        ChannelUpdateAt = null;
        ChannelUpdateFingerprint = null;
        ChannelUpdateError = Cut("Alteração recusada pelo canal: " + reason, ListingDraftRules.MessageMax);
    }

    /// <summary>MKT-06f CA 6: o produto mudou em algo que a ficha usa. Os mesmos campos de novo: nada muda (falso).</summary>
    public bool MarkProductChanged(IReadOnlyCollection<string> fields, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var text = Cut(string.Join(',', fields), ListingDraftRules.MessageMax);
        if (fields.Count == 0 || (ProductChangedAt is not null && ChangedFields == text))
        {
            return false;
        }

        ProductChangedAt ??= at;
        ChangedFields = text;
        return true;
    }

    /// <summary>MKT-06f CA 6: "Atualizar a ficha com o produto": o nome do produto vira o título, a descrição volta à do produto e as fotos à galeria.</summary>
    public Result TakeFromProduct(string? name, string? description, DateTimeOffset at)
    {
        if (!CanEditContent)
        {
            return Error.Conflict(InvalidTransitionCode, "A ficha só pode ser alterada em Rascunho, Pronta para publicar ou publicada.");
        }

        var fields = (ChangedFields ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Contains(ProductFingerprint.NameField) && ListingDraftText.Line(name, ListingDraftLimits.TitleMax) is { } title)
        {
            if (GroupName is not null && Title is null)
            {
                GroupName = title;
            }
            else
            {
                Title = title;
            }
        }

        if (fields.Contains(ProductFingerprint.DescriptionField))
        {
            Description = ListingDraftText.Multiline(description, ListingDraftLimits.DescriptionMax);
            DescriptionOwn = false;
        }

        if (fields.Contains(ProductFingerprint.GalleryField))
        {
            PicturesChosen = false;
            PicturesReview = false;
            PicturesFromChannel = false;
        }

        ProductChangedAt = null;
        ChangedFields = null;
        UpdatedAt = at;
        return Result.Success();
    }

    /// <summary>A marca "O produto mudou" sai sem mudar a ficha (a impressão digital do produto foi regravada).</summary>
    public void ClearProductChanged()
    {
        ProductChangedAt = null;
        ChangedFields = null;
    }

    /// <summary>
    /// MKT-06f CA 5: "Trazer para a ficha": o título (ou o nome do grupo), a descrição ("Própria deste anúncio") passam a ser os do canal; as fotos ficam "do
    /// canal" (sem baixar imagem, R-02). A ficha técnica é trazida pelo serviço.
    /// </summary>
    public Result TakeFromChannel(string? title, string? description, DateTimeOffset at)
    {
        if (!IsPublishedEditable)
        {
            return Error.Conflict(InvalidTransitionCode, "Só a ficha publicada traz o conteúdo do canal.");
        }

        if (ListingDraftText.Line(title, ListingDraftLimits.TitleMax) is { } clean)
        {
            if (GroupName is not null && Title is null)
            {
                GroupName = clean;
            }
            else
            {
                Title = clean;
            }
        }

        // MKT-06h2: canal que não traz a descrição na leitura do anúncio (nula) não apaga a da ficha.
        if (description is not null)
        {
            Description = ListingDraftText.Multiline(description, ListingDraftLimits.DescriptionMax);
            DescriptionOwn = true;
        }

        PicturesFromChannel = true;
        PicturesReview = false;
        UpdatedAt = at;
        return Result.Success();
    }

    /// <summary>MKT-06f CA 9: o canal encerrou o anúncio a pedido de quem tem <c>marketplaces.publish</c>: a ficha vai a "Encerrado".</summary>
    public Result CloseByUser(DateTimeOffset at)
    {
        if (Status == ListingDraftStatus.Closed)
        {
            return Result.Success();
        }

        var moved = TransitionTo(ListingDraftStatus.Closed, at);
        if (moved.IsFailure)
        {
            return moved;
        }

        ChannelUpdateAt = null;
        ChannelUpdateFingerprint = null;
        return Result.Success();
    }

    private void ClearModeration()
    {
        ModerationReason = null;
        ModerationRemedy = null;
        ModerationSection = null;
    }

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;

    /// <summary>
    /// "Criar outra ficha a partir desta" (CA 12): copia tudo da ficha encerrada, sem o id do canal nem nada da publicação. Nasce em Rascunho.
    /// </summary>
    public ListingDraft CopyAsNew(Guid? by, DateTimeOffset at) => new()
    {
        AccountId = AccountId,
        ProductId = ProductId,
        ItemId = ItemId,
        ListingType = ListingType,
        Title = Title,
        GroupName = GroupName,
        Condition = Condition,
        WarrantyMonths = WarrantyMonths,
        ManufacturingDays = ManufacturingDays,
        Sku = Sku,
        Description = Description,
        DescriptionOwn = DescriptionOwn,
        PicturesChosen = PicturesChosen,
        CategoryId = CategoryId,
        HasGrade = HasGrade,
        CreatedBy = by,
        CreatedAt = at,
        UpdatedAt = at,
    };

    /// <summary>
    /// Excluir (CA 14): Rascunho ou Pronta que nunca passou por "Publicando", ou ficha reprovada ou com erro ao publicar (nada ficou no ar). A publicada é encerrada (06f).
    /// </summary>
    public bool CanDelete => (!PublishStarted && IsEditable) || IsStuck;

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
    }
}

/// <summary>Limites dos textos da revisão do canal (MKT-06d CA 10).</summary>
public static class ListingModerationLimits
{
    public const int TextMax = 500;

    public const int SectionMax = 16;
}

/// <summary>A parte da ficha que o canal apontou na revisão (MKT-06d CA 10): "Corrigir" abre a ficha nela.</summary>
public enum ListingModerationSection
{
    Pictures,
    Category,
    Attributes,
    Title,
    Description,
    Other,
}

/// <summary>Situação neutra da revisão do canal (MKT-06d CA 10, R-20): o conector traduz as subsituações do canal para estas.</summary>
public enum ChannelModerationState
{
    /// <summary>Aguardando o canal ("Em revisão no canal").</summary>
    Pending,

    /// <summary>Aprovado: o anúncio está no ar.</summary>
    Approved,

    /// <summary>O canal pede correção.</summary>
    NeedsChange,

    /// <summary>O canal escondeu o anúncio.</summary>
    Hidden,

    /// <summary>O canal cancelou e não aceita correção (sem volta, CA 12).</summary>
    Cancelled,
}

/// <summary>Regras puras da revisão do canal (MKT-06d CA 10): a seção da ficha que "Corrigir" abre.</summary>
public static class ListingModerationRules
{
    public static string? SectionOf(ListingModerationSection? section) => section switch
    {
        ListingModerationSection.Pictures or ListingModerationSection.Description => "media",
        ListingModerationSection.Category or ListingModerationSection.Attributes => "category",
        ListingModerationSection.Title => "product",
        _ => null,
    };
}

/// <summary>A máquina de estados da ficha (MKT-06a CA 6), no domínio. Rascunho ⇄ Pronta é calculada pelas pendências, não pedida.</summary>
public static class ListingDraftTransitions
{
    private static readonly (ListingDraftStatus From, ListingDraftStatus To)[] Allowed =
    [
        (ListingDraftStatus.Draft, ListingDraftStatus.Ready),
        (ListingDraftStatus.Ready, ListingDraftStatus.Draft),
        (ListingDraftStatus.Ready, ListingDraftStatus.Publishing),
        (ListingDraftStatus.Publishing, ListingDraftStatus.Checking),
        (ListingDraftStatus.Publishing, ListingDraftStatus.UnderReview),
        (ListingDraftStatus.Publishing, ListingDraftStatus.Published),
        (ListingDraftStatus.Publishing, ListingDraftStatus.Failed),
        // MKT-06d: a publicação para antes de chamar o canal (algo saiu da regra, o canal apontou o que corrigir) ou o canal recusa a criação.
        (ListingDraftStatus.Publishing, ListingDraftStatus.Draft),
        (ListingDraftStatus.Publishing, ListingDraftStatus.Rejected),
        // "Conferindo no canal" termina como a publicação terminaria (achou o anúncio, em revisão, ou não achou).
        (ListingDraftStatus.Checking, ListingDraftStatus.UnderReview),
        (ListingDraftStatus.Checking, ListingDraftStatus.Published),
        (ListingDraftStatus.Checking, ListingDraftStatus.Failed),
        (ListingDraftStatus.Checking, ListingDraftStatus.Rejected),
        (ListingDraftStatus.UnderReview, ListingDraftStatus.Published),
        (ListingDraftStatus.UnderReview, ListingDraftStatus.Rejected),
        // MKT-06d CA 12: reprovado sem volta (o canal cancelou) vai a Encerrado.
        (ListingDraftStatus.UnderReview, ListingDraftStatus.Closed),
        (ListingDraftStatus.Published, ListingDraftStatus.Closed),
        // MKT-06d CA 11: o canal pode pôr o anúncio publicado em revisão de novo, ou reprovar; o reprovado corrigido no canal volta.
        (ListingDraftStatus.Published, ListingDraftStatus.UnderReview),
        (ListingDraftStatus.Published, ListingDraftStatus.Rejected),
        // MKT-06e CA 8: "Tentar de novo só as que faltam" na ficha publicada em parte (formato família).
        (ListingDraftStatus.Published, ListingDraftStatus.Publishing),
        (ListingDraftStatus.Rejected, ListingDraftStatus.UnderReview),
        (ListingDraftStatus.Rejected, ListingDraftStatus.Published),
        (ListingDraftStatus.Failed, ListingDraftStatus.Publishing),
        (ListingDraftStatus.Failed, ListingDraftStatus.Draft),
        (ListingDraftStatus.Failed, ListingDraftStatus.Closed),
        (ListingDraftStatus.Rejected, ListingDraftStatus.Draft),
        (ListingDraftStatus.Rejected, ListingDraftStatus.Closed),
    ];

    public static bool IsAllowed(ListingDraftStatus from, ListingDraftStatus to) => Allowed.Contains((from, to));

    public static string Label(ListingDraftStatus status) => status switch
    {
        ListingDraftStatus.Draft => "Rascunho",
        ListingDraftStatus.Ready => "Pronta para publicar",
        ListingDraftStatus.Publishing => "Publicando",
        ListingDraftStatus.Checking => "Conferindo no canal",
        ListingDraftStatus.UnderReview => "Em revisão no canal",
        ListingDraftStatus.Published => "Publicado",
        ListingDraftStatus.Rejected => "Reprovado pelo canal",
        ListingDraftStatus.Failed => "Não publicado: erro",
        ListingDraftStatus.Closed => "Encerrado",
        _ => status.ToString(),
    };
}

/// <summary>
/// Pendência da ficha (<c>marketplaces.listing_draft_issues</c>, MKT-06a CA 7): o que impede publicar, com o campo, o código, a mensagem e a ação que leva ao
/// lugar de corrigir. Calculada: a cada recálculo as linhas da ficha são trocadas.
/// </summary>
public sealed class ListingDraftIssue : Entity
{
    public Guid DraftId { get; private set; }

    public string Field { get; private set; } = string.Empty;

    public string Code { get; private set; } = string.Empty;

    public string Message { get; private set; } = string.Empty;

    public string Action { get; private set; } = string.Empty;

    public string ActionLabel { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public static ListingDraftIssue From(Guid draftId, DraftIssue issue, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return new ListingDraftIssue
        {
            DraftId = draftId, Field = issue.Field, Code = issue.Code, Message = issue.Message, Action = issue.Action, ActionLabel = issue.ActionLabel, CreatedAt = at,
        };
    }
}

/// <summary>Uma pendência calculada: campo, código, mensagem e a ação (código e rótulo).</summary>
public sealed record DraftIssue(string Field, string Code, string Message, string Action, string ActionLabel);

/// <summary>
/// O que as regras do núcleo precisam saber da ficha, do produto e da conta (MKT-06a CA 7). Preço e mínimo da tabela da conta; o estoque publicado é o disponível
/// menos a reserva de segurança (nulo sem local de estoque).
/// </summary>
public sealed record DraftFacts(
    string? Title, string? GroupName, bool ChannelAssignsTitle, bool ProductActive, bool HasPriceList, bool PriceListAvailable, decimal? Price, decimal? Minimum,
    bool HasStockLocation, decimal? PublishedStock, bool ImportOrders, bool PublishStock, decimal? Available = null, bool Grade = false);

/// <summary>As pendências do núcleo (MKT-06a CA 7, P6-02). Categoria, atributos, fotos e descrição entram com 06b e 06c pelo mesmo mecanismo.</summary>
public static class ListingDraftRules
{
    public const int FieldMax = 40;
    public const int CodeMax = 40;
    public const int MessageMax = 200;
    public const int ActionMax = 40;
    public const int ActionLabelMax = 80;

    public static class Actions
    {
        public const string EditTitle = "edit_title";
        public const string OpenProduct = "open_product";
        public const string OpenAccount = "open_account";
        public const string OpenPriceList = "open_price_list";
        public const string OpenStock = "open_stock";
        public const string OpenPricing = "open_pricing";
    }

    public static IReadOnlyList<DraftIssue> Core(DraftFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var issues = new List<DraftIssue>();
        if (facts.ChannelAssignsTitle ? string.IsNullOrWhiteSpace(facts.GroupName) : string.IsNullOrWhiteSpace(facts.Title))
        {
            issues.Add(facts.ChannelAssignsTitle
                ? new DraftIssue("groupName", "group_name_missing", "Falta o nome do grupo.", Actions.EditTitle, "Preencher o nome do grupo")
                : new DraftIssue("title", "title_missing", "Falta o título.", Actions.EditTitle, "Preencher o título"));
        }

        if (!facts.ProductActive)
        {
            issues.Add(new DraftIssue("product", "product_inactive", "O produto está inativo ou foi excluído.", Actions.OpenProduct, "Abrir o produto"));
        }

        if (!facts.HasPriceList || !facts.PriceListAvailable)
        {
            issues.Add(new DraftIssue("price", "price_list_missing", facts.HasPriceList ? "A tabela de preço da conta não vale hoje." : "A conta não tem tabela de preço.",
                Actions.OpenAccount, "Escolher a tabela da conta"));
        }
        else if (facts.Price is null && !facts.Grade)
        {
            issues.Add(new DraftIssue("price", "price_missing", "O produto não tem preço na tabela da conta.", Actions.OpenPriceList, "Definir o preço"));
        }

        // MKT-06e: produto com grade tem preço, mínimo e estoque por variação (as pendências da seção Variações).
        if (!facts.Grade && facts.Minimum is null)
        {
            issues.Add(new DraftIssue("price", "minimum_missing", "O produto não tem preço mínimo: nada é publicado sem mínimo.", Actions.OpenPricing, "Definir o mínimo"));
        }
        else if (!facts.Grade && facts.Price is { } price && price < facts.Minimum!.Value)
        {
            issues.Add(new DraftIssue("price", "below_minimum", "O preço da tabela da conta está abaixo do mínimo.", Actions.OpenPriceList, "Ver tabela de preço"));
        }

        if (!facts.HasStockLocation)
        {
            issues.Add(new DraftIssue("stock", "stock_location_missing", "A conta não tem local de estoque.", Actions.OpenAccount, "Escolher o local da conta"));
        }
        else if (facts.PublishedStock is not > 0 && !facts.Grade)
        {
            issues.Add(new DraftIssue("stock", "stock_missing", "Sem estoque para publicar: o disponível, menos a reserva de segurança, é zero.", Actions.OpenStock, "Ver estoque"));
        }

        if (!facts.ImportOrders)
        {
            issues.Add(new DraftIssue("account", "orders_import_off", "Ligue \"Importar pedidos\" nesta conta: sem isso o canal vende o que o sistema não reservou.",
                Actions.OpenAccount, "Abrir a conta"));
        }

        if (!facts.PublishStock)
        {
            issues.Add(new DraftIssue("account", "stock_publish_off", "Ligue \"Enviar estoque\" nesta conta: sem isso o anúncio vende além do disponível.",
                Actions.OpenAccount, "Abrir a conta"));
        }

        return issues;
    }

    /// <summary>A seção da ficha em que a pendência aparece (CA 15): Produto, Categoria e ficha técnica, Fotos e descrição, Tipo de anúncio e condições, Prévia.</summary>
    public static string SectionOf(string field) => field switch
    {
        "title" or "groupName" or "product" => "product",
        "category" or "attributes" => "category",
        "pictures" or "description" => "media",
        "listingType" or "condition" or "warranty" or "manufacturing" => "terms",
        ListingVariationRules.Field => "variations",
        _ => "preview",
    };
}
