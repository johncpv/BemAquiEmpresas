using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Um atributo ou valor do canal para escolher.</summary>
public sealed record VariationOptionDto(string Id, string Name);

/// <summary>Um atributo da grade (Cor, Tamanho) e o atributo de variação do canal ligado (CA 2): sugestão por nome ou da memória da conta, ou o escolhido.</summary>
public sealed record VariationAttributeLinkDto(string Name, string? AttributeId, string? AttributeName, bool AcceptsText, IReadOnlyList<VariationOptionDto> Values);

/// <summary>Um valor da grade de uma variação e o valor do canal ligado (ou o problema).</summary>
public sealed record VariationValueDto(string Name, string Value, string? AttributeId, string? ValueId, string? ChannelValue, string? Problem);

/// <summary>
/// Uma variação na seção "Variações" (CA 1, 10, 11 e 13): valores, ligação ao canal, estoque publicado, preço da tabela da conta, mínimo, fotos, situação e o
/// motivo de não publicar. <c>Suggestion</c>: numa ficha publicada, "Nova variação no produto: Azul GG" ou "Tirar a variação do anúncio" (o envio é a 06f).
/// </summary>
public sealed record DraftVariationDto(
    Guid ProductId, string Code, string Label, bool Active, bool Selected, decimal? Price, decimal? Minimum, decimal? PublishedStock, int? Pictures, string Status,
    string StatusLabel, string? Reason, string? Note, string? Suggestion, string? SuggestionAction, IReadOnlyList<VariationValueDto> Values);

/// <summary>
/// A seção "Variações" da ficha de pai de grade (MKT-06e): o formato da conta (<c>InListing</c> ou <c>ListingPerVariation</c>), a regra de mesmo preço, o teto
/// de variações, os atributos de variação do canal, a ligação da grade, as variações, o andamento da família e o próximo passo.
/// </summary>
public sealed record ListingDraftVariationsDto(
    Guid DraftId, uint Version, bool Editable, string? Shape, bool SamePriceRequired, int? MaxVariations, bool CheckLinks, IReadOnlyList<VariationOptionDto> ChannelAttributes,
    IReadOnlyList<VariationAttributeLinkDto> Attributes, IReadOnlyList<DraftVariationDto> Variations, string? Progress, string? NextStep);

/// <summary>"Escolher as variações" (CA 1): os produtos de variação marcados (as outras ficam desmarcadas) e a versão lida.</summary>
public sealed record SelectDraftVariationsInput(IReadOnlyList<Guid>? ProductIds, uint Version);

/// <summary>Ligar um atributo da grade a um atributo de variação do canal.</summary>
public sealed record VariationAttributeInput(string Name, string AttributeId);

/// <summary>Ligar um valor da grade a um valor da lista do canal (<c>ValueId</c>) ou a um texto (se o canal aceita).</summary>
public sealed record VariationValueInput(string Name, string Value, string? ValueId, string? Text);

/// <summary>"Ligar ao canal" (CA 2): atributos (guardados na memória da conta por categoria) e valores, com a versão lida.</summary>
public sealed record LinkDraftVariationsInput(IReadOnlyList<VariationAttributeInput>? Attributes, IReadOnlyList<VariationValueInput>? Values, uint Version);

/// <summary>
/// A seção "Variações" da ficha (MKT-06e): ler (sem gravar), escolher as variações e ligar ao canal. A conta e a ficha vêm do id da URL, no banco do tenant: de
/// outra conta ou empresa, 404 igual ao de inexistente; só variações do pai da ficha entram (CA 12, IDOR). Escolher e ligar só em Rascunho ou Pronta, com a
/// versão lida, e recalculam as pendências. Nada aqui chama o canal.
/// </summary>
public sealed class ListingVariationService(
    IMarketplacesDb db, ListingSpecReader specs, ListingMediaReader media, ListingVariationReader variations, ListingSpecService specService, IProductPhotos photos,
    ICurrentUser currentUser, TimeProvider clock)
{
    public const int MaxInput = ListingVariationRules.MaxVariants;
    public const string NotEditableCode = "draft_not_editable";
    public const string CategoryMissingCode = "category_missing";

    /// <summary>Teto de valores da lista do canal mostrados por atributo (não é número de canal).</summary>
    public const int MaxValuesShown = 300;

    public async Task<Result<ListingDraftVariationsDto>> GetAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: false, cancellationToken);
        return found.IsFailure ? found.Error! : await DtoAsync(found.Value.Account, found.Value.Draft, cancellationToken);
    }

    public async Task<Result<ListingDraftVariationsDto>> SelectAsync(Guid accountId, Guid draftId, SelectDraftVariationsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FindEditableAsync(accountId, draftId, input.Version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft, state) = found.Value;
        var ids = (input.ProductIds ?? []).Distinct().ToList();
        if (ids.Count > MaxInput)
        {
            return Error.Validation(Error.Codes.Validation, "Variações demais na escolha.");
        }

        // CA 12: só variações do pai da ficha; outra (de outro produto, empresa ou conta) é 404 igual ao de inexistente.
        var known = state.Variants.Select(v => v.Variant.Product.ProductId).ToHashSet();
        if (ids.Any(id => !known.Contains(id)))
        {
            return VariationNotFound();
        }

        var now = clock.GetUtcNow();
        var rows = await RowsAsync(draft.Id, cancellationToken);
        var changed = false;
        foreach (var view in state.Variants)
        {
            var productId = view.Variant.Product.ProductId;
            var selected = ids.Contains(productId);
            if (rows.TryGetValue(productId, out var row))
            {
                changed |= row.Select(selected, now);
            }
            else
            {
                db.ListingDraftVariations.Add(ListingDraftVariation.Create(draft.Id, productId, selected, now));
                changed = true;
            }
        }

        return await SaveAsync(account, draft, input.Version, changed, now, cancellationToken);
    }

    public async Task<Result<ListingDraftVariationsDto>> LinkAsync(Guid accountId, Guid draftId, LinkDraftVariationsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FindEditableAsync(accountId, draftId, input.Version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft, state) = found.Value;
        var attributes = input.Attributes ?? [];
        var values = input.Values ?? [];
        if (attributes.Count > ListingVariationRules.MaxGradeNames || values.Count > MaxInput)
        {
            return Error.Validation(Error.Codes.Validation, "Ligações demais de uma vez.");
        }

        if (!state.CheckLinks || draft.CategoryId is not { } categoryId)
        {
            return Error.Conflict(CategoryMissingCode, "Escolha a categoria do canal antes de ligar as variações.");
        }

        var category = (await specs.CategoriesAsync(account, [categoryId], cancellationToken)).GetValueOrDefault(categoryId);
        var varying = (category?.Attributes ?? []).Where(ListingVariationRules.CanVary).ToDictionary(a => a.Id, StringComparer.Ordinal);
        var names = state.Grade.AttributeNames.ToHashSet(StringComparer.Ordinal);
        var fields = new Dictionary<string, string[]>();
        var now = clock.GetUtcNow();
        var changed = false;

        // Atributos: a escolha vai à memória da conta para a categoria (a próxima ficha já vem ligada).
        var links = state.Links.ToDictionary(l => l.Key, l => l.Value, StringComparer.Ordinal);
        var memory = await db.VariationMemories.Where(m => m.AccountId == account.Id && m.CategoryId == categoryId).ToListAsync(cancellationToken);
        foreach (var attribute in attributes)
        {
            if (attribute is null || !names.Contains(attribute.Name ?? string.Empty))
            {
                return VariationNotFound();
            }

            if (!varying.TryGetValue(attribute.AttributeId ?? string.Empty, out var channel))
            {
                fields["attributes." + attribute.Name] = ["Escolha um atributo do canal que aceite variação."];
                continue;
            }

            links[attribute.Name!] = channel;
            var key = ListingVariationRules.Key(attribute.Name!);
            var row = memory.FirstOrDefault(m => m.GradeName == key);
            if (row is null)
            {
                db.VariationMemories.Add(VariationMemory.Create(account.Id, categoryId, key, channel.Id, currentUser.UserId, now));
                changed = true;
            }
            else
            {
                changed |= row.Remember(channel.Id, currentUser.UserId, now);
            }
        }

        if (links.Values.Where(v => v is not null).GroupBy(v => v!.Id).Any(g => g.Count() > 1))
        {
            fields["attributes"] = ["Cada atributo do canal liga a um só atributo da grade."];
        }

        // Valores: a escolha vale para todas as variações com aquele valor.
        var rows = await RowsAsync(draft.Id, cancellationToken);
        foreach (var value in values)
        {
            if (value is null || string.IsNullOrWhiteSpace(value.Name) || string.IsNullOrWhiteSpace(value.Value))
            {
                return VariationNotFound();
            }

            var owners = state.Variants.Where(v => v.Variant.Values.Any(x => x.Name == value.Name && x.Value == value.Value)).ToList();
            if (owners.Count == 0)
            {
                return VariationNotFound();
            }

            if (links.GetValueOrDefault(value.Name) is not { } channel)
            {
                fields["values." + value.Name] = ["Ligue o atributo ao canal antes de escolher o valor."];
                continue;
            }

            var choice = new VariationValueChoice(value.Name, value.Value, ListingDraftText.Line(value.ValueId, ListingDraftLimits.ListingTypeMax),
                ListingDraftText.Line(value.Text, ListingVariationRules.ValueMax));
            var keep = choice.ValueId is not null || choice.Text is not null;
            var (_, _, problem) = ListingVariationRules.MatchValue(value.Value, channel, keep ? choice : null, channel.MaxLength ?? ListingVariationRules.ValueMax);
            if (keep && problem is not null)
            {
                fields["values." + value.Name + "." + value.Value] = [problem];
                continue;
            }

            foreach (var owner in owners)
            {
                var productId = owner.Variant.Product.ProductId;
                if (!rows.TryGetValue(productId, out var row))
                {
                    row = ListingDraftVariation.Create(draft.Id, productId, owner.Selected, now);
                    db.ListingDraftVariations.Add(row);
                    rows[productId] = row;
                    changed = true;
                }

                changed |= row.SetChoice(value.Name, value.Value, keep ? choice : null, now);
            }
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira a ligação das variações ao canal.", fields);
        }

        return await SaveAsync(account, draft, input.Version, changed, now, cancellationToken);
    }

    private async Task<Result<ListingDraftVariationsDto>> SaveAsync(
        ChannelAccount account, ListingDraft draft, uint version, bool changed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (changed)
        {
            draft.Touch(now);
            db.Entry(draft).Property(d => d.Version).OriginalValue = version;
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ListingDraftVariation.DraftProductIndex)
                || DbErrors.IsUniqueViolation(ex, VariationMemory.AccountCategoryNameIndex))
            {
                // Revisão B8: dois pedidos ao mesmo tempo gravaram a mesma variação ou a mesma ligação: o segundo recarrega, nunca 500.
                db.ChangeTracker.Clear();
                return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A ficha mudou desde que você abriu. Recarregue.");
            }

            await specService.AfterSaveAsync(account, draft, cancellationToken);
        }

        return await DtoAsync(account, draft, cancellationToken);
    }

    private async Task<ListingDraftVariationsDto> DtoAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken)
    {
        var state = await StateAsync(account, draft, cancellationToken);
        var mediaState = await media.LoadAsync(account, draft, cancellationToken);
        var chosen = (mediaState.Rules.UsesPictures ? mediaState.Selection.Selected : []).GroupBy(p => p.AttachmentId).ToDictionary(g => g.Key, g => g.First().Sha256);
        var published = !draft.IsEditable && draft.Status is ListingDraftStatus.Published or ListingDraftStatus.UnderReview;
        var list = new List<DraftVariationDto>();
        foreach (var view in state?.Variants ?? [])
        {
            var row = view.Row;
            int? pictures = null;
            if (chosen.Count > 0 && list.Count < 100)
            {
                var order = (await photos.PhotosForChannelAsync(draft.ProductId, view.Variant.Product.ProductId, cancellationToken)).Select(p => p.AttachmentId).ToList();
                pictures = ListingVariationRules.Pictures(order, chosen, state!.MaxPictures).Count;
            }

            var (status, label) = row?.AttemptKey is null ? (view.Selected ? "Selected" : "NotSelected", view.Selected ? "A publicar" : "Fora do anúncio")
                : (row.Status.ToString(), StatusLabel(row.Status));
            string? suggestion = null;
            string? action = null;
            if (published && (row is null || row.AttemptKey is null) && view.Facts.Active)
            {
                suggestion = "Nova variação no produto: " + view.Label;
                action = "Acrescentar ao anúncio";
            }
            else if (published && row is { IsPublished: true } && !view.Facts.Active)
            {
                suggestion = "Variação desativada no produto: o estoque publicado dela vai a zero.";
                action = "Tirar a variação do anúncio";
            }

            list.Add(new DraftVariationDto(view.Variant.Product.ProductId, view.Variant.Code, view.Label, view.Facts.Active, view.Selected, view.Price,
                view.Facts.Minimum is { } min ? PublishedPriceMath.MinimumShown(min) : null, view.Facts.PublishedStock, pictures, status, label, view.Reason,
                row?.Note, suggestion, action,
                view.Values.Select(v => new VariationValueDto(v.Name, v.Value, v.AttributeId, v.ValueId, v.ChannelValue, v.Problem)).ToList()));
        }

        var category = draft.CategoryId is { } c ? (await specs.CategoriesAsync(account, [c], cancellationToken)).GetValueOrDefault(c) : null;
        var channelAttributes = (category?.Attributes ?? []).Where(ListingVariationRules.CanVary).Select(a => new VariationOptionDto(a.Id, a.Name)).ToList();
        var attributes = (state?.Links ?? new Dictionary<string, SpecFeature?>()).Select(l => new VariationAttributeLinkDto(l.Key, l.Value?.Id, l.Value?.Name,
            l.Value is not null && ListingVariationRules.AcceptsText(l.Value),
            (l.Value?.Values ?? []).Take(MaxValuesShown).Select(v => new VariationOptionDto(v.Id, v.Name)).ToList())).ToList();
        var attempted = list.Where(v => v.Status is nameof(DraftVariationStatus.Pending) or nameof(DraftVariationStatus.Checking) or nameof(DraftVariationStatus.Published)
            or nameof(DraftVariationStatus.Failed)).ToList();
        var progress = !draft.IsEditable && state?.Shape == VariationShape.ListingPerVariation && attempted.Count > 0
            ? ListingVariationRules.Progress(attempted.Count(v => v.Status == nameof(DraftVariationStatus.Published)), attempted.Count) : null;
        var next = published ? "Ver as variações no canal" : draft.IsEditable ? "Escolher as variações" : null;
        return new ListingDraftVariationsDto(draft.Id, draft.Version, draft.IsEditable, state?.Shape?.ToString(), state?.Rules.SamePriceInListing == true
            && state.Shape == VariationShape.InListing, state is null ? null : ListingVariationRules.Ceiling(state.Shape, state.Rules, state.CategoryMax),
            state?.CheckLinks == true, channelAttributes, attributes, list, progress, next);
    }

    private static string StatusLabel(DraftVariationStatus status) => status switch
    {
        DraftVariationStatus.Pending => "Na fila",
        DraftVariationStatus.Checking => "Conferindo no canal",
        DraftVariationStatus.Published => "Publicada",
        _ => "Não publicada",
    };

    private async Task<DraftVariationState?> StateAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken)
    {
        var spec = await specs.LoadAsync(account, draft, cancellationToken);
        return (await variations.LoadAsync(account, [draft], new Dictionary<Guid, SpecCategory?> { [draft.Id] = spec.Category }, cancellationToken)).GetValueOrDefault(draft.Id);
    }

    private async Task<Dictionary<Guid, ListingDraftVariation>> RowsAsync(Guid draftId, CancellationToken cancellationToken) =>
        await db.ListingDraftVariations.Where(v => v.DraftId == draftId).ToDictionaryAsync(v => v.ProductId, cancellationToken);

    private async Task<Result<(ChannelAccount Account, ListingDraft Draft, DraftVariationState State)>> FindEditableAsync(
        Guid accountId, Guid draftId, uint version, CancellationToken cancellationToken)
    {
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A ficha mudou desde que você abriu. Recarregue.");
        }

        if (!draft.IsEditable)
        {
            return Error.Conflict(NotEditableCode, "Só a ficha em Rascunho ou Pronta muda as variações. Depois de publicado, acrescentar ou tirar vai pela edição do anúncio.");
        }

        var state = await StateAsync(account, draft, cancellationToken);
        return state is null ? Error.NotFound(Error.Codes.NotFound, "Este produto não tem variações.") : (account, draft, state);
    }

    private async Task<Result<(ChannelAccount Account, ListingDraft Draft)>> FindAsync(Guid accountId, Guid draftId, bool tracked, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta não encontrada.");
        }

        var query = tracked ? db.ListingDrafts : db.ListingDrafts.AsNoTracking();
        var draft = await query.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted && d.HasGrade, cancellationToken);
        return draft is null ? Error.NotFound(Error.Codes.NotFound, "Ficha do anúncio não encontrada nesta conta.") : (account, draft);
    }

    private static Error VariationNotFound() => Error.NotFound(Error.Codes.NotFound, "Variação não encontrada neste produto.");
}
