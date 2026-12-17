using BemAqui.BuildingBlocks.Identity;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Um nó da árvore de categorias do canal para a tela (CA 4c): caminho completo e se é escolhível (folha ativa com publicação permitida).</summary>
public sealed record ChannelCategoryNodeDto(string Id, string Name, string Path, bool IsLeaf, bool Choosable, bool CatalogOnly, string State, DateTimeOffset UpdatedAt);

/// <summary>Árvore ou busca de categorias: os nós e se ainda há leitura pedida à plataforma ("Carregando as categorias do canal").</summary>
public sealed record ChannelCategoryListDto(IReadOnlyList<ChannelCategoryNodeDto> Nodes, bool Loading);

/// <summary>Uma opção de categoria sugerida (CA 4): de onde veio (<c>memory</c> ou <c>channel</c>), o rótulo ("Usada da última vez para Ferragens") e o nó.</summary>
public sealed record CategoryOptionDto(string Source, string Label, string Id, string Name, string? Path, bool Choosable);

/// <summary>A categoria escolhida (CA 16): caminho, situação ("Migrada para {nova}", "Não aceita mais anúncios"), só de catálogo e "atualizado em".</summary>
public sealed record ChosenCategoryDto(string Id, string Name, string Path, string State, string StateLabel, bool CatalogOnly, bool Loaded, DateTimeOffset? UpdatedAt);

/// <summary>Valor permitido de um atributo.</summary>
public sealed record SpecValueDto(string Id, string Name);

/// <summary>
/// Um campo da ficha técnica (CA 7 e 16): tipo, obrigatório, travado (o canal infere), unidades, tamanho, valores da lista, o valor, a origem ("Do produto",
/// "Lembrado", "Digitado") e o problema. Texto do canal é sempre texto (CA 13).
/// </summary>
public sealed record SpecFieldDto(
    string Id, string Name, string Type, bool Required, bool Locked, IReadOnlyList<string> Units, int? MaxLength, IReadOnlyList<SpecValueDto> Values, string? ValueId,
    string? Value, string? Unit, string? Origin, string? OriginLabel, string? Problem, bool FromProduct);

/// <summary>Um tipo de anúncio da conta (CA 11): id, nome do canal e a nota de exposição.</summary>
public sealed record ListingTypeOptionDto(string Id, string Name, string? Note);

/// <summary>Um aviso do canal que não bloqueia ("Atenção", CA 12).</summary>
public sealed record SpecWarningDto(string? AttributeId, string Message);

/// <summary>
/// A seção "Categoria e ficha técnica" e "Tipo de anúncio e condições" da ficha (MKT-06b CA 4 a 16). <c>UsesCategories</c> falso: o canal não tem categoria.
/// Os <c>*Pending</c> dizem que a leitura do canal está na fila. <c>CatalogOnlyUrl</c>: onde publicar no canal quando a categoria é só de catálogo.
/// <c>SuggestionsEmpty</c>: o canal já respondeu às sugestões para o título de agora e não sugeriu nada (MKT-06h1 CA 4: "escolha na árvore").
/// </summary>
public sealed record ListingDraftSpecsDto(
    Guid DraftId, uint Version, bool Editable, bool UsesCategories, string ChannelName, ChosenCategoryDto? Category, IReadOnlyList<CategoryOptionDto> Suggestions,
    bool SuggestionsPending, IReadOnlyList<SpecFieldDto> Fields, int RequiredCount, int RequiredFilled, IReadOnlyList<ListingTypeOptionDto>? ListingTypes,
    bool ListingTypesPending, string? ListingType, IReadOnlyList<string> Conditions, string Condition, int? WarrantyMonths, int? ManufacturingDays,
    int? ManufacturingDaysMax, int? RefurbishedMinWarrantyDays, IReadOnlyList<SpecWarningDto> Warnings, DateTimeOffset? CheckedAt, bool CheckPending,
    bool CanCheckWithChannel, IReadOnlyList<ListingDraftIssueDto> Issues, string? CatalogOnlyUrl, string NextStep, bool SuggestionsEmpty = false);

/// <summary>Parâmetros da ficha técnica (seção <c>Marketplaces:Specs</c>).</summary>
public sealed class ListingSpecOptions
{
    public const string Section = "Marketplaces:Specs";

    /// <summary>Espera, em minutos, depois de uma leitura por conta (sugestões, tipos de anúncio) que falhou, antes de o GET da ficha pedir de novo (MKT-06h1 M1).</summary>
    public int FailedReadCooldownMinutes { get; set; } = 15;
}

/// <summary>Trocar a categoria (CA 6): a nova, a versão lida e a confirmação de apagar os valores que não existem na nova.</summary>
public sealed record SetDraftCategoryInput(string CategoryId, uint Version, bool ConfirmDrop);

/// <summary>Um valor da ficha técnica enviado pela tela: <c>Clear</c> volta ao que vem do produto (ou vazio).</summary>
public sealed record DraftAttributeInput(string AttributeId, string? ValueId, string? Value, string? Unit, bool Clear);

/// <summary>Salvar a ficha técnica (CA 8): só os campos mudados e a versão lida.</summary>
public sealed record SaveDraftAttributesInput(IReadOnlyList<DraftAttributeInput> Values, uint Version);

/// <summary>
/// Categoria e ficha técnica da ficha do anúncio (MKT-06b). A conta vem do id da URL, no banco do tenant: de outra empresa ou inexistente é 404, e a ficha só vale
/// na conta da rota (IDOR, CA 14). A categoria é lida do cache da plataforma (só leitura); o que é por conta (sugestões, tipos de anúncio, conferência) vai pela
/// fila, com prioridade baixa, e fica só nesta ficha. Ler não grava nada na empresa (no máximo pede leitura à fila ou à plataforma).
/// </summary>
public sealed class ListingSpecService(
    IMarketplacesDb db, ConnectorResolver connectors, ListingSpecReader specs, IChannelCategoryCatalog categories, ISyncQueue queue, ListingDraftIssueCalculator issues, ListingPictureUploads pictures,
    ICurrentUser currentUser, BemAqui.BuildingBlocks.Tenancy.ITenantContext tenant, IOptions<ListingSpecOptions> options, TimeProvider clock)
{
    public const string CategoryDropsValuesCode = "category_drops_values";
    public const string CategoryNotChoosableCode = "category_not_choosable";
    public const string CategoryLoadingCode = "category_loading";
    public const string CategoryRequestsLimitCode = "category_requests_limit";
    public const string CheckBlockedCode = "check_blocked";
    public const string NextStepPictures = "Escolher as fotos";
    public const string NextStepAttributes = "Completar a ficha técnica";
    public const string NextStepCategory = "Escolher a categoria";

    public async Task<Result<ChannelCategoryListDto>> ChildrenAsync(Guid accountId, string? parentId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (parentId is not null && !ChannelValues.IsExternalId(parentId))
        {
            return new ChannelCategoryListDto([], false);
        }

        var rules = connectors.SpecRulesOf(account.Channel);
        if (!rules.UsesCategories)
        {
            return new ChannelCategoryListDto([], false);
        }

        parentId = parentId is null ? null : rules.CategoryKey(parentId);
        var nodes = await categories.ChildrenAsync(account.Channel, parentId, cancellationToken);
        var now = clock.GetUtcNow();
        var loading = false;
        // B3: só a conta Conectada, com o canal liberado, pede leitura. M2: a idade é a da última vez que o ramo foi visto (ListedAt), não a da última mudança.
        if ((nodes.Count == 0 || nodes.Any(n => now - n.ListedAt > ListingSpecLimits.CacheMaxAge))
            && account.Status == ChannelAccountStatus.Connected && connectors.IsChannelReleased(account.Channel))
        {
            // M1: só a raiz ou um nó que o cache já conhece; id inventado não vira pedido.
            loading = await categories.RequestAsync(account.Channel, parentId, tenant.Tenant?.Id, fromChannel: false, now, cancellationToken) == ChannelCategoryRequestOutcome.Queued
                && nodes.Count == 0;
        }

        return new ChannelCategoryListDto(nodes.Select(Node).ToList(), loading);
    }

    public async Task<Result<ChannelCategoryListDto>> SearchAsync(Guid accountId, string? text, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.SpecRulesOf(account.Channel).UsesCategories || string.IsNullOrWhiteSpace(text))
        {
            return new ChannelCategoryListDto([], false);
        }

        var nodes = await categories.SearchAsync(account.Channel, text, 30, cancellationToken);
        return new ChannelCategoryListDto(nodes.Select(Node).ToList(), false);
    }

    public async Task<Result<ListingDraftSpecsDto>> GetAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: false, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        var state = await specs.LoadAsync(account, draft, cancellationToken);
        await RequestChannelReadsAsync(account, draft, state, cancellationToken);
        return await DtoAsync(account, draft, state, cancellationToken);
    }

    /// <summary>
    /// Escolher ou trocar a categoria (CA 4 a 6): só folha ativa com publicação permitida e já lida pela plataforma; trocar numa ficha com valores pede a
    /// confirmação e mantém os que existem nas duas; lembra a categoria do ERP do produto nesta conta (auditada) e traz os "Lembrado" da última ficha da conta
    /// nessa categoria do canal (CA 10).
    /// </summary>
    public async Task<Result<ListingDraftSpecsDto>> SetCategoryAsync(Guid accountId, Guid draftId, SetDraftCategoryInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != input.Version)
        {
            return Changed();
        }

        var rules = connectors.SpecRulesOf(account.Channel);
        if (!rules.UsesCategories)
        {
            return Error.Conflict(SpecSupport.NotSupportedCode, SpecSupport.NotSupportedMessage);
        }

        if (!ChannelValues.IsExternalId(input.CategoryId))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha uma categoria da lista.",
                new Dictionary<string, string[]> { ["categoryId"] = ["Escolha uma categoria da lista."] });
        }

        var categoryId = rules.CategoryKey(input.CategoryId);
        // M1: só categoria que o cache já conhece (vista na árvore, na busca ou nas sugestões do canal); id inventado não vira pedido ao canal.
        if (!(await categories.FindAsync(account.Channel, [categoryId], cancellationToken)).ContainsKey(categoryId))
        {
            return Error.Validation(CategoryNotChoosableCode, "Escolha uma categoria da lista.");
        }

        var category = (await specs.CategoriesAsync(account, [categoryId], cancellationToken)).GetValueOrDefault(categoryId);
        if (category is null || !category.DetailLoaded)
        {
            var outcome = account.Status == ChannelAccountStatus.Connected && connectors.IsChannelReleased(account.Channel)
                ? await categories.RequestAsync(account.Channel, categoryId, tenant.Tenant?.Id, fromChannel: false, clock.GetUtcNow(), cancellationToken)
                : ChannelCategoryRequestOutcome.Queued;
            return outcome is ChannelCategoryRequestOutcome.TenantLimit or ChannelCategoryRequestOutcome.Full
                ? Error.Conflict(CategoryRequestsLimitCode, "Muitas categorias pedidas ao canal ao mesmo tempo. Tente de novo em alguns minutos.")
                : Error.Conflict(CategoryLoadingCode, "Os dados desta categoria ainda estão chegando do canal. Tente de novo em alguns minutos.");
        }

        if (!category.Choosable)
        {
            return Error.Validation(CategoryNotChoosableCode, "Escolha uma categoria final que aceite anúncios.");
        }

        var now = clock.GetUtcNow();
        var stored = await db.ListingDraftAttributes.Where(a => a.DraftId == draft.Id).ToListAsync(cancellationToken);
        var changing = draft.CategoryId is not null && draft.CategoryId != categoryId;
        var keep = category.Attributes.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var dropped = stored.Where(a => !keep.Contains(a.AttributeId)).ToList();
        if (changing && dropped.Count > 0 && !input.ConfirmDrop)
        {
            return Error.Conflict(CategoryDropsValuesCode, "Trocar a categoria apaga os valores que não existem na nova. Trocar?") with
            {
                Data = new Dictionary<string, object?> { ["dropped"] = dropped.Count },
            };
        }

        var set = draft.SetCategory(categoryId, now);
        if (set.IsFailure)
        {
            return set.Error!;
        }

        db.ListingDraftAttributes.RemoveRange(dropped);
        if (stored.Count == dropped.Count)
        {
            await RememberValuesAsync(account, draft, category, rules, now, cancellationToken);
        }

        var product = await specs.LoadAsync(account, draft, cancellationToken);
        if (product.Product?.CategoryId is { } erpCategory)
        {
            var memory = await db.CategoryMemories.FirstOrDefaultAsync(m => m.AccountId == account.Id && m.ErpCategoryId == erpCategory, cancellationToken);
            if (memory is null)
            {
                db.CategoryMemories.Add(CategoryMemory.Create(account.Id, erpCategory, categoryId, currentUser.UserId, now));
            }
            else
            {
                memory.Remember(categoryId, currentUser.UserId, now);
            }
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        return await AfterChangeAsync(account, draft, cancellationToken);
    }

    /// <summary>
    /// Salvar a ficha técnica (CA 8): o valor mudado vira "Digitado" e não volta sozinho; <c>Clear</c> volta ao que vem do produto. Só atributo da categoria, que não
    /// seja travado, somente leitura nem escondido; o valor é conferido pelo tipo e o texto limpo e cortado.
    /// </summary>
    public async Task<Result<ListingDraftSpecsDto>> SaveAttributesAsync(Guid accountId, Guid draftId, SaveDraftAttributesInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != input.Version)
        {
            return Changed();
        }

        if (!draft.CanEditContent)
        {
            return Error.Conflict(ListingDraft.InvalidTransitionCode, "A ficha só pode ser alterada em Rascunho, Pronta para publicar ou publicada.");
        }

        var rules = connectors.SpecRulesOf(account.Channel);
        var category = draft.CategoryId is { } id ? (await specs.CategoriesAsync(account, [id], cancellationToken)).GetValueOrDefault(id) : null;
        if (category is not { DetailLoaded: true })
        {
            return Error.Conflict(CategoryLoadingCode, "Escolha a categoria antes de preencher a ficha técnica.");
        }

        var values = input.Values ?? [];
        if (values.Count > ListingSpecLimits.MaxAttributes)
        {
            return Error.Validation(Error.Codes.Validation, "Valores demais na ficha técnica.");
        }

        var attributes = category.Attributes.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var stored = await db.ListingDraftAttributes.Where(a => a.DraftId == draft.Id).ToListAsync(cancellationToken);
        var fields = new Dictionary<string, string[]>();
        var now = clock.GetUtcNow();
        var changed = false;
        foreach (var value in values)
        {
            if (value is null || !attributes.TryGetValue(value.AttributeId ?? string.Empty, out var attribute) || attribute.Has(ChannelAttributeTags.ReadOnly)
                || attribute.Has(ChannelAttributeTags.Hidden) || attribute.Has(ChannelAttributeTags.Inferred))
            {
                fields[value?.AttributeId ?? "attributes"] = ["Este atributo não é preenchido nesta categoria."];
                continue;
            }

            var row = stored.FirstOrDefault(a => a.AttributeId == attribute.Id);
            var valueId = value.ValueId is null ? null : ChannelValues.IsExternalId(value.ValueId) ? value.ValueId : "?";
            // O valor vai ao canal: sem HTML nem link, como o texto que vem dele (CA 13).
            var text = ChannelText.Clean(value.Value, ListingSpecLimits.ValueMax);
            if (value.Clear || (valueId is null && text is null))
            {
                if (row is not null)
                {
                    db.ListingDraftAttributes.Remove(row);
                    changed = true;
                }

                continue;
            }

            if (ListingSpecSheet.Check(attribute, valueId, text, value.Unit, rules) is { } problem)
            {
                fields[attribute.Id] = [problem];
                continue;
            }

            if (row is null)
            {
                db.ListingDraftAttributes.Add(ListingDraftSpecValue.Create(draft.Id, attribute.Id, valueId, text, value.Unit, AttributeValueOrigin.Typed, now));
                changed = true;
            }
            else
            {
                changed |= row.Set(valueId, text, value.Unit, now);
            }
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os campos da ficha técnica.", fields);
        }

        if (changed)
        {
            draft.Touch(now);
            db.Entry(draft).Property(d => d.Version).OriginalValue = input.Version;
            await db.SaveChangesAsync(cancellationToken);
        }

        return await AfterChangeAsync(account, draft, cancellationToken);
    }

    /// <summary>
    /// "Conferir com o canal" (CA 12): a conferência local já está nas pendências; com <c>ListingValidate</c>, pede ao canal a conferência da ficha inteira pela fila
    /// (prioridade baixa). Sem categoria e ficha técnica, nada vai ao canal.
    /// </summary>
    public async Task<Result<ListingDraftSpecsDto>> CheckAsync(Guid accountId, Guid draftId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != version)
        {
            return Changed();
        }

        await issues.RecalculateAsync([draft], cancellationToken);
        var state = await specs.LoadAsync(account, draft, cancellationToken);
        if (!CanCheck(account, draft, state))
        {
            // Com pendência local, o canal só repetiria o que a ficha já diz: não gasta a cota.
            return Error.Conflict(CheckBlockedCode, "Resolva o que falta na ficha antes de conferir com o canal.");
        }

        await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSpecSyncKinds.Validate, draft.Id.ToString(), SyncRequestOrigin.Manual), cancellationToken);
        return await DtoAsync(account, draft, state, cancellationToken);
    }

    /// <summary>
    /// Depois de salvar: recalcula as pendências e, se a ficha foi a "Pronta", pede a conferência com o canal (CA 12). Também usado pelo salvar da ficha (06a), que
    /// muda tipo de anúncio e condição.
    /// </summary>
    public async Task AfterSaveAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        var before = draft.Status;
        await issues.RecalculateAsync([draft], cancellationToken);
        if (before != ListingDraftStatus.Ready && draft.Status == ListingDraftStatus.Ready)
        {
            var state = await specs.LoadAsync(account, draft, cancellationToken);
            if (CanCheck(account, draft, state) && state.CheckedAt is null)
            {
                await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSpecSyncKinds.Validate, draft.Id.ToString(), SyncRequestOrigin.System), cancellationToken);
            }

            // MKT-06c CA 4: a ficha ficou "Pronta": as fotos escolhidas que ainda não estão no canal desta conta vão pela fila.
            await pictures.QueueAsync(account, draft, cancellationToken);
        }
        else if (draft.Status != ListingDraftStatus.Ready && draft.IsEditable)
        {
            // MKT-06h1 CA 5: o que falta é só a conferência dos obrigatórios condicionais com o canal: ela é pedida pela fila (prioridade baixa, uma por ficha).
            var state = await specs.LoadAsync(account, draft, cancellationToken);
            if (state.Issues.Any(i => i.Code == ListingSpecIssues.ConditionalCheckCode) && CanCheck(account, draft, state))
            {
                await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSpecSyncKinds.Validate, draft.Id.ToString(), SyncRequestOrigin.System), cancellationToken);
            }
        }
    }

    private async Task<Result<ListingDraftSpecsDto>> AfterChangeAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken)
    {
        await AfterSaveAsync(account, draft, cancellationToken);
        var state = await specs.LoadAsync(account, draft, cancellationToken);
        await RequestChannelReadsAsync(account, draft, state, cancellationToken);
        return await DtoAsync(account, draft, state, cancellationToken);
    }

    private bool CanCheck(ChannelAccount account, ListingDraft draft, DraftSpecState state) =>
        draft.IsEditable && state.Sheet is not null && account.Status == ChannelAccountStatus.Connected && connectors.SupportsListingValidate(account.Channel)
        && connectors.IsChannelReleased(account.Channel)
        && state.Issues.All(i => i.Code is "channel_check" or ListingSpecIssues.ConditionalCheckCode);

    /// <summary>"Lembrado" (CA 10): os valores da última ficha desta conta na mesma categoria do canal, só dos atributos que não vêm do produto nem o identificam.</summary>
    private async Task RememberValuesAsync(ChannelAccount account, ListingDraft draft, SpecCategory category, ListingSpecRules rules, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var categoryId = category.Id;
        var source = await db.ListingDrafts.AsNoTracking()
            .Where(d => d.AccountId == account.Id && d.Id != draft.Id && d.CategoryId == categoryId && !d.IsDeleted).OrderByDescending(d => d.UpdatedAt).Select(d => d.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (source == Guid.Empty)
        {
            return;
        }

        var rememberable = category.Attributes.Where(a => ListingSpecSheet.IsRememberable(a, rules)).ToDictionary(a => a.Id, StringComparer.Ordinal);
        var values = await db.ListingDraftAttributes.AsNoTracking().Where(a => a.DraftId == source).ToListAsync(cancellationToken);
        foreach (var value in values.Where(v => rememberable.ContainsKey(v.AttributeId)))
        {
            if (ListingSpecSheet.Check(rememberable[value.AttributeId], value.ValueId, value.Value, value.Unit, rules) is null)
            {
                db.ListingDraftAttributes.Add(ListingDraftSpecValue.Create(draft.Id, value.AttributeId, value.ValueId, value.Value, value.Unit, AttributeValueOrigin.Remembered, now));
            }
        }
    }

    /// <summary>
    /// O que é por conta vem pela fila (CA 4b e 11): as sugestões pelo título (só quando ainda não há categoria e o título mudou) e os tipos de anúncio da
    /// categoria. Conta fora de "Conectada" ou canal desligado: nada.
    /// </summary>
    private async Task RequestChannelReadsAsync(ChannelAccount account, ListingDraft draft, DraftSpecState state, CancellationToken cancellationToken)
    {
        if (!state.Rules.UsesCategories || !draft.IsEditable || account.Status != ChannelAccountStatus.Connected || !connectors.IsChannelReleased(account.Channel))
        {
            return;
        }

        var key = draft.Id.ToString();
        if (draft.CategoryId is null && !state.SuggestionsCurrent && connectors.SupportsCategoryPredict(account.Channel) && (draft.Title ?? draft.GroupName) is { Length: > 0 }
            && !await FailedRecentlyAsync(account.Id, ListingSpecSyncKinds.Predict, draft, cancellationToken))
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSpecSyncKinds.Predict, key, SyncRequestOrigin.System), cancellationToken);
        }

        if (draft.CategoryId is not null && state.Category is { DetailLoaded: true } && state.ListingTypes is null
            && !await FailedRecentlyAsync(account.Id, ListingSpecSyncKinds.ListingTypes, draft, cancellationToken))
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSpecSyncKinds.ListingTypes, key, SyncRequestOrigin.System), cancellationToken);
        }
    }

    /// <summary>
    /// A leitura do mesmo tipo para esta ficha falhou (recusa ou fim das tentativas) há menos de <see cref="ListingSpecOptions.FailedReadCooldownMinutes"/> e a ficha
    /// não mudou desde então: o GET não pede de novo (cota do aplicativo é de todas as empresas). Mudou o título ou a categoria depois da falha: pede.
    /// </summary>
    private async Task<bool> FailedRecentlyAsync(Guid accountId, string kind, ListingDraft draft, CancellationToken cancellationToken)
    {
        var since = clock.GetUtcNow().AddMinutes(-Math.Max(0, options.Value.FailedReadCooldownMinutes));
        var changedAt = draft.UpdatedAt;
        var key = draft.Id.ToString();
        return await db.SyncRequests.AsNoTracking().AnyAsync(r => r.AccountId == accountId && r.Kind == kind && r.Key == key
            && (r.Status == SyncRequestStatus.Failed || r.Status == SyncRequestStatus.DeadLettered) && r.UpdatedAt >= since && r.UpdatedAt >= changedAt, cancellationToken);
    }

    private async Task<ListingDraftSpecsDto> DtoAsync(ChannelAccount account, ListingDraft draft, DraftSpecState state, CancellationToken cancellationToken)
    {
        var rules = state.Rules;
        var channelName = connectors.NameOf(account.Channel);
        var options = new List<CategoryOptionDto>();
        if (rules.UsesCategories)
        {
            if (state.Product?.CategoryId is { } erpCategory
                && await db.CategoryMemories.AsNoTracking().FirstOrDefaultAsync(m => m.AccountId == account.Id && m.ErpCategoryId == erpCategory, cancellationToken) is { } memory)
            {
                var remembered = (await specs.CategoriesAsync(account, [memory.ChannelCategoryId], cancellationToken)).GetValueOrDefault(memory.ChannelCategoryId);
                if (remembered is not null)
                {
                    options.Add(new CategoryOptionDto("memory", "Usada da última vez para " + (state.Product.CategoryName ?? "esta categoria do produto"), remembered.Id,
                        remembered.Name, remembered.Path, remembered.Choosable));
                }
            }

            var cached = await specs.CategoriesAsync(account, state.Suggestions.Select(s => s.Id).ToArray(), cancellationToken);
            foreach (var suggestion in state.Suggestions.Where(s => options.All(o => o.Id != s.Id)).Take(3))
            {
                var known = cached.GetValueOrDefault(suggestion.Id);
                options.Add(new CategoryOptionDto("channel", "Sugerida pelo " + channelName, suggestion.Id, known?.Name ?? suggestion.Name, known?.Path ?? suggestion.Path,
                    known?.Choosable == true));
            }
        }

        var category = draft.CategoryId is null ? null
            : state.Category is { } c
                ? new ChosenCategoryDto(c.Id, c.Name, c.Path, c.State.ToString(), StateLabel(c), c.CatalogOnly, c.DetailLoaded, c.UpdatedAt)
                : new ChosenCategoryDto(draft.CategoryId, draft.CategoryId, draft.CategoryId, nameof(ChannelCategoryState.Active), "Carregando os dados da categoria", false, false, null);
        var fields = state.Sheet?.Fields.Select(f => new SpecFieldDto(f.Attribute.Id, f.Attribute.Name, f.Attribute.Type.ToString(), f.Required, f.Locked, f.Attribute.Units,
            f.Attribute.MaxLength, f.Attribute.Values.Select(v => new SpecValueDto(v.Id, v.Name)).ToList(), f.ValueId, f.Value, f.Unit, f.Origin?.ToString(),
            OriginLabel(f.Origin), f.Problem, f.Source is not null)).ToList() ?? [];
        var pendingKinds = await db.SyncRequests.AsNoTracking()
            .Where(r => r.AccountId == account.Id && r.Key == draft.Id.ToString() && (r.Status == SyncRequestStatus.Pending || r.Status == SyncRequestStatus.Running))
            .Select(r => r.Kind).ToListAsync(cancellationToken);
        var checking = pendingKinds.Contains(ListingSpecSyncKinds.Validate);
        var preview = draft.IsEditable ? await issues.PreviewAsync(account, draft, cancellationToken) : [];
        // MKT-06h1 CA 5: com a conferência na fila, "Não deu para conferir" ainda não vale (a tela mostra "Conferindo no canal…").
        var draftIssues = preview.Where(i => ListingDraftRules.SectionOf(i.Field) is "category" or "terms" || i.Field == "title")
            .Where(i => !checking || i.Code != ListingSpecIssues.ConditionalCheckCode)
            .OrderBy(i => i.Field, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal)
            .Select(i => new ListingDraftIssueDto(i.Field, ListingDraftRules.SectionOf(i.Field), i.Code, i.Message, i.Action, i.ActionLabel)).ToList();
        var conditions = state.Category is { Conditions.Count: > 0 } cat ? cat.Conditions.Select(x => x.ToString()).ToList()
            : Enum.GetNames<ListingCondition>().ToList();
        var sheet = state.Sheet;
        var nextStep = draft.CategoryId is null || state.Category is not { DetailLoaded: true } ? NextStepCategory
            : sheet is not null && sheet.RequiredFilled == sheet.RequiredCount ? NextStepPictures : NextStepAttributes;
        var warnings = state.Causes.Where(x => !x.Blocking).Select(x => new SpecWarningDto(x.AttributeId, x.Message)).ToList();
        return new ListingDraftSpecsDto(draft.Id, draft.Version, draft.CanEditContent, rules.UsesCategories, channelName, category, options,
            pendingKinds.Contains(ListingSpecSyncKinds.Predict), fields, sheet?.RequiredCount ?? 0, sheet?.RequiredFilled ?? 0,
            state.ListingTypes?.Select(t => new ListingTypeOptionDto(t.Id, t.Name, t.Note)).ToList(), pendingKinds.Contains(ListingSpecSyncKinds.ListingTypes),
            draft.ListingType, conditions, draft.Condition.ToString(), draft.WarrantyMonths, draft.ManufacturingDays,
            rules.ManufacturingDaysMax > 0 ? rules.ManufacturingDaysMax : null, rules.RefurbishedMinWarrantyDays, warnings, state.CheckedAt,
            checking, CanCheck(account, draft, state),
            draftIssues, state.Category is { CatalogOnly: true } ? connectors.CreateListingUrlOf(account.Channel) : null, nextStep,
            state.SuggestionsCurrent && state.Suggestions.Count == 0);
    }

    private static string StateLabel(SpecCategory category) => category.State switch
    {
        ChannelCategoryState.Migrated => category.MigratedTo is { } to ? "Migrada para " + to : "Migrada",
        ChannelCategoryState.Disabled => "Não aceita mais anúncios",
        _ => category.CatalogOnly ? "Só anúncio de catálogo" : "Ativa",
    };

    private static string? OriginLabel(AttributeValueOrigin? origin) => origin switch
    {
        AttributeValueOrigin.Product => "Do produto",
        AttributeValueOrigin.Remembered => "Lembrado",
        AttributeValueOrigin.Suggested => "Sugerido pelo canal",
        AttributeValueOrigin.Typed => "Digitado",
        AttributeValueOrigin.Channel => "Do canal",
        _ => null,
    };

    private static ChannelCategoryNodeDto Node(ChannelCategoryNode n) =>
        new(n.Id, n.Name, n.Path, n.IsLeaf, n.IsLeaf && (n.ListingAllowed || n.CatalogOnly) && n.State == nameof(ChannelCategoryState.Active), n.CatalogOnly, n.State,
            n.UpdatedAt);

    private async Task<Result<(ChannelAccount Account, ListingDraft Draft)>> FindAsync(Guid accountId, Guid draftId, bool tracked, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var query = tracked ? db.ListingDrafts : db.ListingDrafts.AsNoTracking();
        var draft = await query.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        return draft is null ? Error.NotFound(Error.Codes.NotFound, "Ficha do anúncio não encontrada nesta conta.") : (account, draft);
    }

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta não encontrada.");

    private static Error Changed() => Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A ficha mudou desde que você abriu. Recarregue.");
}
