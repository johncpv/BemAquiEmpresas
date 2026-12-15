using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// As regras de fotos e descrição que o conector declara (MKT-06c CA 2 e 8, R-18): quantidade mínima, quantidade padrão quando a categoria não diz, menor lado
/// em pixels, tamanho máximo do arquivo, formatos aceitos, tipos de anúncio que exigem foto, tamanho e obrigatoriedade da descrição e os termos proibidos no
/// título. Todo número do canal mora aqui ou na categoria em cache, nunca no núcleo. <see cref="UsesPictures"/> falso: o canal não recebe foto pelo sistema.
/// </summary>
public sealed record ListingMediaRules(
    int MinPictures,
    int DefaultMaxPictures,
    int MinSidePx,
    long MaxPictureBytes,
    IReadOnlyList<string> ContentTypes,
    IReadOnlyList<string> ListingTypesRequiringPicture,
    int DescriptionMax,
    bool DescriptionRequired,
    IReadOnlyList<string> TitleForbiddenTerms)
{
    public static ListingMediaRules None { get; } = new(0, 0, 0, 0, [], [], 0, false, []);

    public bool UsesPictures => DefaultMaxPictures > 0 && MaxPictureBytes > 0 && ContentTypes.Count > 0;

    /// <summary>O teto de fotos da ficha: o da categoria (06b), senão o padrão do conector, sempre dentro do teto de segurança do núcleo.</summary>
    public int MaxPicturesFor(int? categoryMax) =>
        Math.Clamp(categoryMax is > 0 ? categoryMax.Value : DefaultMaxPictures, 0, ListingMediaLimits.MaxPicturesCeiling);

    /// <summary>O tamanho da descrição: o do conector, dentro do limite neutro da ficha.</summary>
    public int DescriptionLimit => DescriptionMax > 0 ? Math.Min(DescriptionMax, ListingDraftLimits.DescriptionMax) : ListingDraftLimits.DescriptionMax;

    /// <summary>Copia sem as fotos (canal sem <c>PictureUpload</c>): só as regras da descrição continuam valendo.</summary>
    public ListingMediaRules WithoutPictures() => this with { MinPictures = 0, DefaultMaxPictures = 0, ListingTypesRequiringPicture = [] };
}

/// <summary>Tetos de segurança do núcleo para fotos e descrição (não são números de canal).</summary>
public static class ListingMediaLimits
{
    /// <summary>A galeria do produto tem no máximo 30 fotos (CAT-10b).</summary>
    public const int MaxPicturesCeiling = 30;

    public const int Sha256Length = 64;

    public const int ReasonMax = 200;

    public const int ContentTypeMax = 40;

    /// <summary>Teto de bytes aceito do conector, para nenhum conector pedir para ler um arquivo enorme para a memória.</summary>
    public const long MaxPictureBytesCeiling = 20L * 1024 * 1024;

    public static bool IsSha256(string? value) => value is { Length: Sha256Length } && value.All(char.IsAsciiHexDigitLower);
}

/// <summary>Foto da galeria como a ficha usa (vinda do contrato do Catálogo): anexo, formato, dimensões, hash e se ainda está no antivírus.</summary>
public sealed record MediaPhoto(Guid AttachmentId, string ContentType, int? Width, int? Height, string Sha256, bool Pending, bool ChannelFormat);

/// <summary>Uma foto escolhida e gravada na ficha (anexo, hash e posição).</summary>
public sealed record MediaChoice(Guid AttachmentId, string Sha256, int Position);

/// <summary>A situação da foto no canal desta conta (por hash): enviada (com o id do canal) ou recusada (com o motivo).</summary>
public enum ChannelPictureStatus
{
    Sent,
    Rejected,
}

/// <summary>Por que a foto não serve para o canal: o código (<c>pending</c>, <c>format</c>, <c>unreadable</c>, <c>small</c>) e o texto da tela.</summary>
public sealed record PictureProblem(string Code, string Message);

/// <summary>Uma foto da galeria na seção "Fotos e descrição": se serve para o canal (senão, o motivo) e se está escolhida (com a posição no anúncio).</summary>
public sealed record MediaPhotoView(MediaPhoto Photo, PictureProblem? Problem, int? SelectedPosition);

/// <summary>A escolha das fotos da ficha: a galeria com os motivos e as escolhidas, na ordem do anúncio (a primeira é a principal).</summary>
public sealed record MediaSelection(IReadOnlyList<MediaPhotoView> Gallery, IReadOnlyList<MediaPhoto> Selected, int MaxPictures);

/// <summary>
/// Escolha das fotos (MKT-06c CA 1), pura: cada foto da galeria ganha o motivo local que a impede ("Pequena", "Formato não aceito", "Em verificação"); sem
/// escolha gravada, vão as que servem, na ordem da galeria, até o teto; com escolha gravada, vão as gravadas que continuam na galeria, com o mesmo arquivo e
/// servindo.
/// </summary>
public static class ListingPictureChoice
{
    public static PictureProblem? Problem(MediaPhoto photo, ListingMediaRules rules)
    {
        ArgumentNullException.ThrowIfNull(photo);
        ArgumentNullException.ThrowIfNull(rules);
        if (photo.Pending)
        {
            return new("pending", "Em verificação");
        }

        if (!photo.ChannelFormat || !rules.ContentTypes.Contains(photo.ContentType, StringComparer.Ordinal))
        {
            return new("format", "Formato não aceito: reenvie pela tela do produto");
        }

        if (photo.Width is not { } width || photo.Height is not { } height)
        {
            return new("unreadable", "Não deu para ler o tamanho: reenvie pela tela do produto");
        }

        return Math.Min(width, height) < rules.MinSidePx
            ? new("small", string.Create(CultureInfo.InvariantCulture, $"Pequena: {width} × {height} px, o canal pede {rules.MinSidePx} px"))
            : null;
    }

    public static MediaSelection Select(IReadOnlyList<MediaPhoto> gallery, IReadOnlyList<MediaChoice>? chosen, ListingMediaRules rules, int maxPictures)
    {
        ArgumentNullException.ThrowIfNull(gallery);
        ArgumentNullException.ThrowIfNull(rules);
        var problems = gallery.ToDictionary(p => p.AttachmentId, p => Problem(p, rules));
        List<MediaPhoto> selected;
        if (chosen is null)
        {
            selected = gallery.Where(p => problems[p.AttachmentId] is null).Take(maxPictures).ToList();
        }
        else
        {
            var byId = gallery.ToDictionary(p => p.AttachmentId);
            selected = chosen.OrderBy(c => c.Position)
                .Select(c => byId.TryGetValue(c.AttachmentId, out var p) && p.Sha256 == c.Sha256 && problems[p.AttachmentId] is null ? p : null)
                .Where(p => p is not null).Select(p => p!).DistinctBy(p => p.AttachmentId).ToList();
        }

        var positions = selected.Select((p, i) => (p.AttachmentId, i)).ToDictionary(x => x.AttachmentId, x => x.i);
        var views = gallery.Select(p => new MediaPhotoView(p, problems[p.AttachmentId], positions.TryGetValue(p.AttachmentId, out var i) ? i : null)).ToList();
        return new MediaSelection(views, selected, maxPictures);
    }
}

/// <summary>O que as pendências de fotos e descrição precisam saber da ficha (CA 2, 6 e 8).</summary>
public sealed record MediaFacts(
    ListingMediaRules Rules, int SelectedCount, int MaxPictures, string? ListingType, IReadOnlyList<string> RejectedReasons, bool GalleryChanged, string? Description);

/// <summary>As pendências de "Fotos e descrição" (MKT-06c CA 2, 3, 6 e 8), pelo mesmo mecanismo da 06a. Os números vêm das regras do conector ou da categoria.</summary>
public static class ListingMediaIssues
{
    public static class Actions
    {
        public const string EditPictures = "edit_pictures";
        public const string EditDescription = "edit_description";
    }

    public static IReadOnlyList<DraftIssue> Compute(MediaFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var issues = new List<DraftIssue>();
        var rules = facts.Rules;
        if (rules.UsesPictures)
        {
            if (facts.SelectedCount < rules.MinPictures)
            {
                issues.Add(new DraftIssue("pictures", "pictures_missing",
                    rules.MinPictures == 1 ? "Escolha pelo menos 1 foto." : string.Create(CultureInfo.InvariantCulture, $"Escolha pelo menos {rules.MinPictures} fotos."),
                    Actions.EditPictures, "Escolher as fotos"));
            }
            else if (facts.SelectedCount == 0 && facts.ListingType is { } type && rules.ListingTypesRequiringPicture.Contains(type, StringComparer.Ordinal))
            {
                issues.Add(new DraftIssue("pictures", "pictures_required_by_type", "Este tipo de anúncio exige foto.", Actions.EditPictures, "Escolher as fotos"));
            }

            if (facts.SelectedCount > facts.MaxPictures)
            {
                issues.Add(new DraftIssue("pictures", "pictures_too_many",
                    string.Create(CultureInfo.InvariantCulture, $"Esta categoria aceita até {facts.MaxPictures} fotos."), Actions.EditPictures, "Escolher as fotos"));
            }

            if (facts.RejectedReasons.Count > 0)
            {
                var message = "Recusada pelo canal: " + facts.RejectedReasons[0];
                issues.Add(new DraftIssue("pictures", "picture_rejected", message.Length > ListingDraftRules.MessageMax ? message[..ListingDraftRules.MessageMax] : message,
                    Actions.EditPictures, "Trocar a foto"));
            }

            if (facts.GalleryChanged)
            {
                issues.Add(new DraftIssue("pictures", "gallery_changed", "A galeria do produto mudou: confira as fotos.", Actions.EditPictures, "Conferir as fotos"));
            }
        }

        if (rules.DescriptionRequired && string.IsNullOrWhiteSpace(facts.Description))
        {
            issues.Add(new DraftIssue("description", "description_missing", "Falta a descrição.", Actions.EditDescription, "Escrever a descrição"));
        }

        return issues;
    }
}

/// <summary>Um aviso que não bloqueia ("Atenção", CA 9): o campo e a mensagem.</summary>
public sealed record ContentWarning(string Field, string Code, string Message);

/// <summary>
/// Detector de contato e de termo proibido no título e na descrição (MKT-06c CA 9, R-16): telefone, e-mail, link e os termos que o conector declara proibidos no
/// título. Só avisa, nunca bloqueia. Puro.
/// </summary>
public static partial class ListingContentWarnings
{
    public static IReadOnlyList<ContentWarning> Detect(string? title, string? description, IReadOnlyList<string> forbiddenTitleTerms)
    {
        ArgumentNullException.ThrowIfNull(forbiddenTitleTerms);
        var warnings = new List<ContentWarning>();
        Check(warnings, "title", "O título", title);
        Check(warnings, "description", "A descrição", description);
        if (!string.IsNullOrWhiteSpace(title))
        {
            var normalized = Normalize(title);
            foreach (var term in forbiddenTitleTerms.Where(t => !string.IsNullOrWhiteSpace(t)))
            {
                var wanted = Normalize(term);
                if (Regex.IsMatch(normalized, @"(?<![\p{L}\p{N}])" + Regex.Escape(wanted) + @"(?![\p{L}\p{N}])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                {
                    warnings.Add(new ContentWarning("title", "forbidden_term", $"O título tem \"{term.Trim()}\": o canal não aceita essa palavra no título."));
                    break;
                }
            }
        }

        return warnings;
    }

    private static void Check(List<ContentWarning> warnings, string field, string label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (Email().IsMatch(text))
        {
            warnings.Add(new ContentWarning(field, "email", label + " tem um e-mail: o canal pode moderar o anúncio."));
        }

        if (Link().IsMatch(Email().Replace(text, " ")))
        {
            warnings.Add(new ContentWarning(field, "link", label + " tem um link: o canal pode moderar o anúncio, e o link não vai no texto enviado."));
        }

        if (Phone().IsMatch(text))
        {
            warnings.Add(new ContentWarning(field, "phone", label + " tem um telefone: o canal pode moderar o anúncio."));
        }
    }

    /// <summary>Minúsculas e sem acento, para casar "Estoque" com "estoque" e "ÉSTOQUE".</summary>
    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Email();

    [GeneratedRegex(ChannelLinks.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Link();

    /// <summary>Telefone brasileiro: +55 opcional, DDD (entre parênteses ou não) e 8 ou 9 dígitos com separador opcional; código de barras (13 dígitos) não casa.</summary>
    [GeneratedRegex(@"(?<!\d)(?:\+?55\s?)?\(?\d{2}\)?\s?9?\d{4}[-.\s]?\d{4}(?!\d)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Phone();
}

/// <summary>
/// Texto da descrição que vai ao canal (MKT-06c CA 8, P6-11): texto simples com as quebras de linha, sem HTML nem link (R-03), sem caractere de controle e
/// cortado no limite do conector. Vazio vira <c>null</c>.
/// </summary>
public static partial class ChannelText
{
    public static string? Multiline(string? value, int max)
    {
        if (string.IsNullOrEmpty(value) || max <= 0)
        {
            return null;
        }

        var text = value.Length > max * 4 ? value[..(max * 4)] : value;
        text = Tag().Replace(text, " ");
        text = Link().Replace(text, " ");
        text = text.Replace('<', ' ').Replace('>', ' ');
        return ListingDraftText.Multiline(text, max);
    }
}

/// <summary>
/// Foto escolhida na ficha (<c>marketplaces.listing_draft_pictures</c>, MKT-06c CA 1): o anexo da galeria do produto, o hash do arquivo e a posição no anúncio (a
/// primeira é a principal). Só existe quando a pessoa escolheu; sem escolha, a ficha usa as fotos que servem, na ordem da galeria. Auditada.
/// </summary>
[DocumentName("Foto do anúncio")]
public sealed class ListingDraftPicture : Entity, IAuditable
{
    public const string DraftAttachmentIndex = "ux_listing_draft_pictures_draft_attachment";

    public Guid DraftId { get; private set; }

    public Guid AttachmentId { get; private set; }

    public string Sha256 { get; private set; } = string.Empty;

    public int Position { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static ListingDraftPicture Create(Guid draftId, Guid attachmentId, string sha256, int position, DateTimeOffset at) =>
        new() { DraftId = draftId, AttachmentId = attachmentId, Sha256 = sha256, Position = position, CreatedAt = at };

    public MediaChoice ToChoice() => new(AttachmentId, Sha256, Position);
}

/// <summary>
/// Foto no canal (<c>marketplaces.channel_pictures</c>, MKT-06c CA 4 a 6): por conta e por hash do arquivo, o id que o canal devolveu (enviada) ou o motivo da
/// recusa (recusada, sem nova tentativa). A mesma foto em outra ficha da mesma conta não sobe de novo; em outra conta, sobe. Cópia do canal: não auditada.
/// </summary>
public sealed class ChannelPicture : Entity
{
    public const string AccountHashIndex = "ux_channel_pictures_account_sha256";

    public Guid AccountId { get; private set; }

    public string Sha256 { get; private set; } = string.Empty;

    public string? ExternalId { get; private set; }

    public ChannelPictureStatus Status { get; private set; }

    public string? Reason { get; private set; }

    public DateTimeOffset At { get; private set; }

    public static ChannelPicture Sent(Guid accountId, string sha256, string externalId, DateTimeOffset at) =>
        new() { AccountId = accountId, Sha256 = sha256, ExternalId = externalId, Status = ChannelPictureStatus.Sent, At = at };

    public static ChannelPicture Rejected(Guid accountId, string sha256, string reason, DateTimeOffset at) =>
        new() { AccountId = accountId, Sha256 = sha256, Status = ChannelPictureStatus.Rejected, Reason = reason, At = at };

    /// <summary>
    /// A recusa vale por <see cref="RejectedFor"/> (MKT-06d, achado B1 da 06c): depois disso a foto pode subir de novo (o canal pode ter mudado a regra, ou a
    /// recusa veio de uma resposta fora da forma). Enviada vale sempre.
    /// </summary>
    public bool IsLive(DateTimeOffset now) => Status == ChannelPictureStatus.Sent || At > now - RejectedFor;

    /// <summary>"Tentar de novo" na foto recusada (B1): só depois de <see cref="RetryWait"/> da recusa, para o botão não virar envio em rajada.</summary>
    public bool CanRetry(DateTimeOffset now) => Status == ChannelPictureStatus.Rejected && At <= now - RetryWait;

    public static readonly TimeSpan RejectedFor = TimeSpan.FromDays(7);

    public static readonly TimeSpan RetryWait = TimeSpan.FromMinutes(15);
}
