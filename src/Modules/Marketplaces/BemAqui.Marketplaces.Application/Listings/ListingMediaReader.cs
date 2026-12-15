using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Tudo o que a seção "Fotos e descrição" de uma ficha precisa (MKT-06c), montado de uma vez: as regras do conector, a escolha das fotos (com os motivos), a
/// situação de cada foto escolhida no canal desta conta, a descrição do anúncio (a própria ou a do produto, lida na hora), os avisos de contato e as pendências.
/// </summary>
public sealed record DraftMediaState(
    ListingMediaRules Rules, MediaSelection Selection, IReadOnlyDictionary<string, ChannelPicture> ChannelPictures, string? Description, string? ProductDescription,
    IReadOnlyList<ContentWarning> Warnings, IReadOnlyList<DraftIssue> Issues);

/// <summary>
/// Leitura de fotos e descrição da ficha (MKT-06c) só pelos contratos: a galeria pelo Catálogo (<see cref="IProductPhotos"/>, sem URL nem conteúdo), a descrição
/// de venda pelo produto, o teto de fotos pela categoria em cache (06b) e as regras pelo conector. Nunca chama o canal e nunca grava.
/// </summary>
public sealed class ListingMediaReader(IMarketplacesDb db, ConnectorResolver connectors, IProductPhotos photos, ListingDraftProducts sellable, ListingSpecReader specs, TimeProvider clock)
{
    public ListingMediaRules RulesOf(ChannelAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return connectors.MediaRulesOf(account.Channel);
    }

    public async Task<DraftMediaState> LoadAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default) =>
        (await LoadAsync(account, [draft], null, cancellationToken))[draft.Id];

    /// <summary>
    /// Monta o estado das fichas da conta. <paramref name="categories"/>: a categoria de cada ficha já lida pela ficha técnica (o recálculo passa a que tem);
    /// nulo, lida do cache aqui.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, DraftMediaState>> LoadAsync(
        ChannelAccount account, IReadOnlyCollection<ListingDraft> drafts, IReadOnlyDictionary<Guid, SpecCategory?>? categories, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(drafts);
        var rules = connectors.MediaRulesOf(account.Channel);
        var result = new Dictionary<Guid, DraftMediaState>();
        if (drafts.Count == 0)
        {
            return result;
        }

        if (categories is null)
        {
            var ids = drafts.Where(d => d.CategoryId is not null).Select(d => d.CategoryId!).Distinct(StringComparer.Ordinal).ToArray();
            var found = ids.Length == 0 ? new Dictionary<string, SpecCategory>() : await specs.CategoriesAsync(account, ids, cancellationToken);
            categories = drafts.ToDictionary(d => d.Id, d => d.CategoryId is { } c ? found.GetValueOrDefault(c) : null);
        }

        var productIds = drafts.Select(d => d.ProductId).Distinct().ToArray();
        var products = (await sellable.FindManyAsync(productIds, cancellationToken)).ToDictionary(p => p.ProductId);
        var galleries = new Dictionary<Guid, IReadOnlyList<MediaPhoto>>();
        if (rules.UsesPictures)
        {
            foreach (var productId in productIds)
            {
                galleries[productId] = (await photos.GalleryForChannelAsync(productId, cancellationToken))
                    .Where(p => ListingMediaLimits.IsSha256(p.Sha256))
                    .Select(p => new MediaPhoto(p.AttachmentId, p.ContentType, p.Width, p.Height, p.Sha256, p.Pending, p.ChannelFormat)).ToList();
            }
        }

        var chosenIds = drafts.Where(d => d.PicturesChosen).Select(d => d.Id).ToArray();
        var chosen = chosenIds.Length == 0 ? new Dictionary<Guid, List<MediaChoice>>()
            : (await db.ListingDraftPictures.AsNoTracking().Where(p => chosenIds.Contains(p.DraftId)).ToListAsync(cancellationToken))
                .GroupBy(p => p.DraftId).ToDictionary(g => g.Key, g => g.Select(p => p.ToChoice()).ToList());

        var selections = drafts.ToDictionary(d => d.Id, d => ListingPictureChoice.Select(galleries.GetValueOrDefault(d.ProductId) ?? [],
            d.PicturesChosen ? chosen.GetValueOrDefault(d.Id) ?? [] : null, rules, rules.MaxPicturesFor(categories.GetValueOrDefault(d.Id)?.MaxPictures)));
        var hashes = selections.Values.SelectMany(s => s.Selected).Select(p => p.Sha256).Distinct(StringComparer.Ordinal).ToArray();
        var accountId = account.Id;
        var inChannel = hashes.Length == 0 ? new Dictionary<string, ChannelPicture>(StringComparer.Ordinal)
            : await db.ChannelPictures.AsNoTracking().Where(c => c.AccountId == accountId && hashes.Contains(c.Sha256))
                .ToDictionaryAsync(c => c.Sha256, StringComparer.Ordinal, cancellationToken);
        var now = clock.GetUtcNow();
        // B1: a recusa vencida não conta mais (a foto volta a subir).
        inChannel = inChannel.Where(c => c.Value.IsLive(now)).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);

        foreach (var draft in drafts)
        {
            var selection = selections[draft.Id];
            var productText = ListingDraftText.Multiline(products.GetValueOrDefault(draft.ProductId)?.SaleDescription, ListingDraftLimits.DescriptionMax);
            var description = draft.DescriptionOwn ? draft.Description : productText;
            description = ListingDraftText.Multiline(description, rules.DescriptionLimit);
            var pictures = selection.Selected.Where(p => inChannel.ContainsKey(p.Sha256)).ToDictionary(p => p.Sha256, p => inChannel[p.Sha256], StringComparer.Ordinal);
            var rejected = selection.Selected.Select(p => pictures.GetValueOrDefault(p.Sha256)).Where(c => c?.Status == ChannelPictureStatus.Rejected)
                .Select(c => c!.Reason ?? "o canal não disse o motivo.").ToList();
            var facts = new MediaFacts(rules, selection.Selected.Count, selection.MaxPictures, draft.ListingType, rejected, draft.PicturesChosen && draft.PicturesReview,
                description);
            result[draft.Id] = new DraftMediaState(rules, selection, pictures, description, productText,
                ListingContentWarnings.Detect(draft.Title ?? draft.GroupName, description, rules.TitleForbiddenTerms), ListingMediaIssues.Compute(facts));
        }

        return result;
    }
}
