using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// Tabelas de preço (CAT-03a): cadastro por tipo (canal, cliente, promoção), regra (fixa, derivada da base, pelo custo), produtos e exceções,
/// clientes vinculados, geração pelo custo e a simulação do resolvedor. Toda mudança de preço passa pelo <see cref="PriceService"/> (trava,
/// versão, histórico, <see cref="PriceChanged"/>); tabela, linha e vínculo têm auditoria. As rotas exigem <c>catalog.view</c> para ler e
/// <c>catalog.edit_price</c> para mudar; a tabela pelo custo exige também <c>pricing.view</c> (conferida aqui).
/// </summary>
public sealed class PriceListService(
    ICatalogDb db,
    CatalogDefaults defaults,
    PriceService prices,
    PriceListPrices listPrices,
    IPriceResolver resolver,
    IParties parties,
    IItemPricing pricing,
    IPricingPolicy policy,
    IConnectedAppAccess apps,
    IPermissionChecker permissions,
    ICurrentUser currentUser,
    BemAqui.BuildingBlocks.Tenancy.TenantContextHolder tenant,
    TimeProvider clock)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Todas as tabelas, a padrão primeiro, depois as ativas por nome. Cria a "Balcão" no primeiro uso (como a CAT-01).</summary>
    public async Task<IReadOnlyList<PriceListView>> ListAsync(CancellationToken cancellationToken = default)
    {
        await defaults.DefaultPriceListAsync(cancellationToken);
        var lists = await db.PriceLists.AsNoTracking().OrderByDescending(l => l.IsDefault).ThenByDescending(l => l.IsActive).ThenBy(l => l.Name).ToListAsync(cancellationToken);
        return await ViewsAsync(lists, cancellationToken);
    }

    public async Task<Result<PriceListView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        return list is null ? NotFound() : (await ViewsAsync([list], cancellationToken))[0];
    }

    /// <summary>Opções do formulário (CA 13): aplicativos, tabelas que podem ser base (ativas, não derivadas da base) e o arredondamento da política.</summary>
    public async Task<PriceListFormOptions> OptionsAsync(CancellationToken cancellationToken = default)
    {
        await defaults.DefaultPriceListAsync(cancellationToken);
        var bases = await db.PriceLists.AsNoTracking().Where(l => l.IsActive && l.RuleKind != PriceRuleKind.BaseList)
            .OrderByDescending(l => l.IsDefault).ThenBy(l => l.Name).Select(l => new PriceListBaseOption(l.Id, l.Name, l.IsDefault)).ToListAsync(cancellationToken);
        var appList = (await apps.AppsAsync(cancellationToken)).Select(a => new PriceListAppOption(a.AppId, a.Name)).ToList();
        return new PriceListFormOptions(appList, bases, (await policy.CurrentAsync(cancellationToken))?.Rounding ?? PriceRounding.Cent,
            tenant.Resolved?.IsReleased("marketplaces") == true);
    }

    /// <summary>"Nova tabela" (CA 2 a 4).</summary>
    public async Task<Result<PriceListView>> CreateAsync(PriceListInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await defaults.DefaultPriceListAsync(cancellationToken);
        if (input.Kind == PriceListKind.Default)
        {
            return Invalid("kind", "Escolha o tipo: canal, cliente ou promoção. A padrão já existe.");
        }

        if (await ActiveLimitErrorAsync(null, cancellationToken) is { } limitError)
        {
            return limitError;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var list = new PriceList { Kind = input.Kind, CreatedAt = clock.GetUtcNow() };
        var error = await ApplyInputAsync(list, input, null, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        db.PriceLists.Add(list);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return (await ViewsAsync([list], cancellationToken))[0];
    }

    /// <summary>
    /// Alterar tabela (CA 2 a 4). Na padrão, só o nome. O tipo não muda. Mudou a regra da derivada: os preços efetivos mudam juntos, com versão,
    /// histórico e <see cref="PriceChanged"/>.
    /// </summary>
    public async Task<Result<PriceListView>> UpdateAsync(Guid id, PriceListInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // B4: a base nova é travada antes da derivada (a mesma ordem da cascata, base → derivada), para não haver espera cruzada.
        if (input.RuleKind == PriceRuleKind.BaseList && input.BaseListId is { } newBase && newBase != id)
        {
            await prices.LockAsync(newBase, cancellationToken);
        }

        var list = await prices.LockAsync(id, cancellationToken);
        if (list is null)
        {
            return NotFound();
        }

        if (list.IsDefault)
        {
            var name = (input.Name ?? string.Empty).Trim();
            if (await NameErrorAsync(name, list.Id, cancellationToken) is { } nameError)
            {
                return nameError;
            }

            list.Name = name;
            await db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            if (input.Kind != list.Kind)
            {
                return Invalid("kind", "O tipo da tabela não muda depois de criada. Crie outra tabela.");
            }

            var before = await EffectiveAsync(list, cancellationToken);
            var rule = (list.RuleKind, list.BaseListId, list.AdjustPct, list.AdjustAmount, list.Rounding);
            var error = await ApplyInputAsync(list, input, list, cancellationToken);
            if (error is not null)
            {
                return error;
            }

            await db.SaveChangesAsync(cancellationToken);
            // A1: só reprecifica quando a regra da derivada mudou de fato (nome, vigência ou canal não mexem em preço); sem preço mudado, nada sai.
            var derivedBefore = rule.RuleKind == PriceRuleKind.BaseList;
            if ((derivedBefore || list.RuleKind == PriceRuleKind.BaseList) && rule != (list.RuleKind, list.BaseListId, list.AdjustPct, list.AdjustAmount, list.Rounding))
            {
                await prices.RepriceAsync(list, before, cancellationToken: cancellationToken);
            }
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return (await ViewsAsync([list], cancellationToken))[0];
    }

    /// <summary>"Desativar"/"Reativar" (CA 2 e 3): a padrão nunca é desativada; a base de uma derivada ativa também não (409).</summary>
    /// <remarks>
    /// Revisão M5: trava a tabela (<c>FOR UPDATE</c>); a derivada só volta com a base ativa (422), dentro dos limites (A1), e volta reprecificada
    /// (versão nova, histórico do que mudou desde o último preço registrado e <see cref="PriceListRepriced"/>). Desativar também sobe a versão e
    /// publica o evento: o caixa das lojas dela relê e passa a vender pela "Balcão" (M6).
    /// </remarks>
    public async Task<Result<PriceListView>> SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var current = await db.PriceLists.AsNoTracking().Where(l => l.Id == id).Select(l => new { l.RuleKind, l.BaseListId }).FirstOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return NotFound();
        }

        // B4: base antes da derivada, como na cascata.
        if (active && current.RuleKind == PriceRuleKind.BaseList && current.BaseListId is { } baseToLock)
        {
            await prices.LockAsync(baseToLock, cancellationToken);
        }

        var list = (await prices.LockAsync(id, cancellationToken))!;
        if (list.IsActive == active)
        {
            return (await ViewsAsync([list], cancellationToken))[0];
        }

        if (list.IsDefault && !active)
        {
            return Error.Validation("default_price_list", "A tabela padrão não é desativada: ela é a base de todas.");
        }

        if (!active && await db.PriceLists.Where(l => l.BaseListId == list.Id && l.RuleKind == PriceRuleKind.BaseList && l.IsActive).Select(l => l.Name).FirstOrDefaultAsync(cancellationToken) is { } user)
        {
            return Error.Conflict("price_list_in_use", $"A tabela \"{user}\" é derivada desta. Desative-a ou mude a base antes.");
        }

        if (active && !list.IsActive)
        {
            if (await NameErrorAsync(list.Name, list.Id, cancellationToken) is { } nameError)
            {
                return nameError;
            }

            if (await ChannelErrorAsync(list, cancellationToken) is { } channelError)
            {
                return channelError;
            }

            if (list.RuleKind == PriceRuleKind.BaseList && list.BaseListId is { } baseId)
            {
                if (!await db.PriceLists.AnyAsync(l => l.Id == baseId && l.IsActive, cancellationToken))
                {
                    return Invalid("baseListId", "A tabela base desta derivada está inativa. Reative a base antes ou mude a base da derivada.");
                }

                if (await DerivedLimitErrorAsync(baseId, list.Id, cancellationToken) is { } derivedError)
                {
                    return derivedError;
                }
            }

            if (await ActiveLimitErrorAsync(list.Id, cancellationToken) is { } limitError)
            {
                return limitError;
            }
        }

        list.IsActive = active;
        await db.SaveChangesAsync(cancellationToken);
        if (active)
        {
            await prices.RepriceAsync(list, await LastRecordedAsync(list.Id, cancellationToken), reactivated: true, cancellationToken);
        }
        else
        {
            await prices.PublishRepricedAsync(list, cancellationToken);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return (await ViewsAsync([list], cancellationToken))[0];
    }

    /// <summary>O último preço registrado no histórico de cada produto da tabela (a base da comparação na reativação).</summary>
    private async Task<Dictionary<Guid, decimal>> LastRecordedAsync(Guid listId, CancellationToken ct) =>
        await db.PriceChanges.AsNoTracking()
            .Where(c => c.PriceListId == listId && !db.PriceChanges.Any(o => o.PriceListId == listId && o.ProductId == c.ProductId
                && (o.ListVersion > c.ListVersion || (o.ListVersion == c.ListVersion && o.ChangedAt > c.ChangedAt))))
            .Select(c => new { c.ProductId, c.NewPrice })
            .ToDictionaryAsync(c => c.ProductId, c => c.NewPrice, ct);

    /// <summary>A1: até <see cref="PriceListRules.MaxActiveLists"/> tabelas ativas, sem contar a "Balcão".</summary>
    private async Task<Error?> ActiveLimitErrorAsync(Guid? self, CancellationToken ct) =>
        await db.PriceLists.CountAsync(l => l.IsActive && !l.IsDefault && l.Id != self, ct) >= PriceListRules.MaxActiveLists
            ? Error.Validation("price_list_limit", $"Limite de {PriceListRules.MaxActiveLists} tabelas ativas, sem contar a padrão. Desative uma tabela que não usa mais antes de criar outra.")
            : null;

    /// <summary>A1: até <see cref="PriceListRules.MaxDerivedPerBase"/> derivadas ativas por base.</summary>
    private async Task<Error?> DerivedLimitErrorAsync(Guid baseId, Guid? self, CancellationToken ct) =>
        await db.PriceLists.CountAsync(l => l.IsActive && l.BaseListId == baseId && l.RuleKind == PriceRuleKind.BaseList && l.Id != self, ct) >= PriceListRules.MaxDerivedPerBase
            ? Error.Validation("derived_limit", $"Esta base já tem {PriceListRules.MaxDerivedPerBase} tabelas derivadas ativas, o limite. Desative uma delas ou use outra base.")
            : null;

    /// <summary>Produtos da tabela (CA 5 e 13): os com preço próprio e, na derivada, os da base; busca por trecho do nome.</summary>
    public async Task<Result<PagedList<PriceListItemView>>> ItemsAsync(Guid id, string? q, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (list is null)
        {
            return NotFound();
        }

        var baseId = list.RuleKind == PriceRuleKind.BaseList ? list.BaseListId : null;
        var priced = db.PriceListItems.Where(i => i.MinQuantity == 1m && (i.PriceListId == list.Id || i.PriceListId == baseId)).Select(i => i.ProductId);
        var query = db.Products.AsNoTracking().Where(p => !p.HasVariants && priced.Contains(p.Id));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var text = SearchText.Normalize(q);
            query = query.Where(p => p.SearchText.Contains(text));
        }

        var total = await query.CountAsync(cancellationToken);
        var products = await query.OrderBy(p => p.SaleName).ThenBy(p => p.Id).Skip((page.Page - 1) * page.PageSize).Take(page.PageSize)
            .Select(p => new { p.Id, p.SaleName, p.IsActive }).ToListAsync(cancellationToken);
        var ids = products.Select(p => p.Id).ToList();
        var rows = await db.PriceListItems.AsNoTracking().Where(i => i.MinQuantity == 1m && ids.Contains(i.ProductId) && (i.PriceListId == list.Id || i.PriceListId == baseId))
            .ToListAsync(cancellationToken);
        var map = rows.ToDictionary(r => (r.PriceListId, r.ProductId), r => r.Price);
        var items = products.Select(p =>
        {
            var own = rows.FirstOrDefault(r => r.PriceListId == list.Id && r.ProductId == p.Id);
            decimal? basePrice = baseId is { } b && map.TryGetValue((b, p.Id), out var bp) ? bp : null;
            return new PriceListItemView(p.Id, p.SaleName, p.IsActive, PriceListPrices.Effective(list, p.Id, map), basePrice, own is not null,
                own is not null && (own.IsException || list.RuleKind == PriceRuleKind.BaseList));
        }).ToList();
        return new PagedList<PriceListItemView>(items, page.Page, page.PageSize, total);
    }

    /// <summary>"Preço fixo" (CA 5): grava o preço do produto na tabela (na derivada ou pelo custo, como exceção) pelo <see cref="PriceService"/>.</summary>
    public async Task<Result> SetItemAsync(Guid id, Guid productId, PriceListItemInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (list is null)
        {
            return NotFound();
        }

        if (!await db.Products.AnyAsync(p => p.Id == productId && !p.HasVariants, cancellationToken))
        {
            return Error.NotFound("product_not_found", "Produto não encontrado.");
        }

        if (!ProductRules.IsValidPrice(input.Price))
        {
            return Invalid("price", "Informe um preço maior que zero, com até 2 casas.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var applied = await prices.ApplyAsync([productId], input.Price, list.Id, onlyIfChanged: true, cancellationToken);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return Result.Success();
    }

    /// <summary>"Tirar da tabela" / "Voltar à regra" (CA 5).</summary>
    public async Task<Result> RemoveItemAsync(Guid id, Guid productId, CancellationToken cancellationToken = default)
    {
        if (!await db.PriceLists.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return NotFound();
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var removed = await prices.RemoveAsync(id, productId, cancellationToken);
        if (removed.IsFailure)
        {
            return removed.Error!;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return Result.Success();
    }

    /// <summary>Clientes vinculados (CA 6), por nome.</summary>
    public async Task<Result<IReadOnlyList<PriceListCustomerView>>> CustomersAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (await PartiesForbiddenAsync(cancellationToken) is { } forbidden)
        {
            return forbidden;
        }

        if (!await db.PriceLists.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return NotFound();
        }

        var partyIds = await db.CustomerPriceLists.AsNoTracking().Where(c => c.PriceListId == id).Select(c => c.PartyId).ToListAsync(cancellationToken);
        var found = await parties.FindManyAsync(partyIds, cancellationToken);
        return found.Select(p => new PriceListCustomerView(p.Id, NameOf(p))).OrderBy(c => c.Name, StringComparer.Create(PtBr, true)).ToList();
    }

    /// <summary>Clientes ativos para vincular (CA 6): busca no Parties, só id e nome. Exige também <c>parties.view</c> (revisão B2).</summary>
    public async Task<Result<IReadOnlyList<PriceListCustomerView>>> CustomerOptionsAsync(string? q, CancellationToken cancellationToken = default)
    {
        if (await PartiesForbiddenAsync(cancellationToken) is { } forbidden)
        {
            return forbidden;
        }

        return (await parties.SearchAsync(q, PartyRoleKind.Customer, 20, cancellationToken)).Select(p => new PriceListCustomerView(p.Id, NameOf(p))).ToList();
    }

    /// <summary>
    /// B2: a lista de clientes vinculados e a busca de clientes mostram nomes de terceiros, então exigem também <c>parties.view</c>. Vincular e
    /// desvincular (por id) seguem só com <c>catalog.edit_price</c>.
    /// </summary>
    private async Task<Error?> PartiesForbiddenAsync(CancellationToken ct) =>
        await permissions.HasPermissionAsync("parties", "view", ct)
            ? null
            : Error.Forbidden(Error.Codes.Forbidden, "Ver os clientes da tabela exige a permissão de ver Terceiros. Fale com o administrador.");

    /// <summary>"Vincular cliente" (CA 6): um cliente, uma tabela; em outra, 409 até "Mover para esta".</summary>
    public async Task<Result<IReadOnlyList<PriceListCustomerView>>> AddCustomerAsync(Guid id, PriceListCustomerInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        // B2: a resposta traz os nomes dos clientes da tabela (e o cliente vem da busca), então vincular também exige parties.view.
        if (await PartiesForbiddenAsync(cancellationToken) is { } forbidden)
        {
            return forbidden;
        }

        var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (list is null)
        {
            return NotFound();
        }

        if (list.Kind != PriceListKind.Customer)
        {
            return Invalid("partyId", "Só a tabela do tipo Cliente recebe clientes.");
        }

        var party = input.PartyId == Guid.Empty ? null : await parties.FindAsync(input.PartyId, cancellationToken);
        if (party is null || party.IsDeleted || !party.IsActive || !party.Roles.Contains(PartyRoleKind.Customer))
        {
            return Invalid("partyId", "Escolha um cliente ativo (terceiro com o papel Cliente).");
        }

        var link = await db.CustomerPriceLists.FirstOrDefaultAsync(c => c.PartyId == party.Id, cancellationToken);
        if (link is null)
        {
            db.CustomerPriceLists.Add(new CustomerPriceList { PartyId = party.Id, PriceListId = list.Id, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId });
        }
        else if (link.PriceListId != list.Id)
        {
            if (!input.Replace)
            {
                var current = await db.PriceLists.AsNoTracking().Where(l => l.Id == link.PriceListId).Select(l => l.Name).FirstOrDefaultAsync(cancellationToken);
                return Error.Conflict("customer_has_price_list", $"{NameOf(party)} já está na tabela \"{current}\". Use \"Mover para esta\" para trocar.");
            }

            link.PriceListId = list.Id;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex))
        {
            return Error.Conflict("customer_has_price_list", $"{NameOf(party)} acabou de ser vinculado a outra tabela. Atualize a tela.");
        }

        return await CustomersAsync(list.Id, cancellationToken);
    }

    /// <summary>"Desvincular" (CA 6).</summary>
    public async Task<Result> RemoveCustomerAsync(Guid id, Guid partyId, CancellationToken cancellationToken = default)
    {
        var link = await db.CustomerPriceLists.FirstOrDefaultAsync(c => c.PriceListId == id && c.PartyId == partyId, cancellationToken);
        if (link is null)
        {
            return Error.NotFound("customer_not_linked", "Cliente não está nesta tabela.");
        }

        db.CustomerPriceLists.Remove(link);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Prévia de "Gerar preços pelo custo" (CA 4): os produtos vendáveis, por página de até 500 (A2) e com busca por trecho do nome; exceção e produto
    /// sem custo ficam sem preço novo, com o motivo. Devolve a versão da tabela, que a confirmação precisa mandar de volta.
    /// </summary>
    public async Task<Result<CostPricePreview>> CostPreviewAsync(Guid id, string? q, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var context = await CostContextAsync(id, cancellationToken);
        if (context.IsFailure)
        {
            return context.Error!;
        }

        var list = context.Value!;
        var size = Math.Clamp(page.PageSize, 1, PriceListRules.MaxCostLines);
        var number = Math.Max(page.Page, 1);
        var query = CostProducts(q);
        var total = await query.CountAsync(cancellationToken);
        var ids = await query.OrderBy(p => p.SaleName).ThenBy(p => p.Id).Skip((number - 1) * size).Take(size).Select(p => p.Id).ToListAsync(cancellationToken);
        var rows = await CostRowsAsync(list, ids, cancellationToken);
        return new CostPricePreview(list.Id, list.MarginPct!.Value, list.Rounding, rows, rows.Count(r => r.NewPrice is { } n && n != r.CurrentPrice), list.Version, number, size, total);
    }

    /// <summary>
    /// Confirmar a geração (CA 4): até 500 linhas (A2, 422 acima); trava a tabela antes de calcular e confere a versão que a prévia mostrou (M4, 409
    /// se mudou); só grava se cada preço novo for o que a pessoa viu (senão 409); produto marcado como exceção nunca é sobrescrito. Uma versão, pelo
    /// <see cref="PriceService"/>, com um <see cref="PriceListRepriced"/> pela tabela.
    /// </summary>
    public async Task<Result<CostPriceApplyResult>> ApplyCostAsync(Guid id, CostPriceApplyInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = await CostContextAsync(id, cancellationToken);
        if (context.IsFailure)
        {
            return context.Error!;
        }

        if (input.Lines is null || input.Lines.Count == 0)
        {
            return Invalid("lines", "Nenhum preço para gerar.");
        }

        if (input.Lines.Count > PriceListRules.MaxCostLines)
        {
            return Invalid("lines", $"Gere no máximo {PriceListRules.MaxCostLines} preços por vez. Confirme página por página.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var list = await prices.LockAsync(id, cancellationToken);
        if (list is null || list.RuleKind != PriceRuleKind.ReferenceCost || list.MarginPct is null || !list.IsActive)
        {
            return Invalid("ruleKind", "Só a tabela ativa com a regra \"custo de referência com margem\" gera preços pelo custo.");
        }

        if (list.Version != input.Version)
        {
            return Error.Conflict("price_list_changed", "A tabela mudou depois da prévia. Confira a prévia e gere de novo.");
        }

        var expected = input.Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First().ExpectedPrice);
        var rows = (await CostRowsAsync(list, expected.Keys.ToList(), cancellationToken)).ToDictionary(r => r.ProductId);
        var stale = expected.Where(e => !rows.TryGetValue(e.Key, out var row) || row.NewPrice != e.Value).Select(e => e.Key).ToList();
        if (stale.Count > 0)
        {
            return Error.Conflict("suggested_price_changed", $"O preço pelo custo mudou em {stale.Count} produto(s). Confira a prévia e gere de novo.");
        }

        var changed = rows.Values.Where(r => !r.IsException && r.NewPrice is { } n && n != r.CurrentPrice).ToDictionary(r => r.ProductId, r => r.NewPrice!.Value);
        if (changed.Count == 0)
        {
            return new CostPriceApplyResult(0, list.Version);
        }

        var applied = await prices.ApplyManyAsync(changed, list.Id, onlyIfChanged: true, asException: false, bulk: true, cancellationToken);
        if (applied.IsFailure)
        {
            return applied.Error!;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        var version = await db.PriceLists.AsNoTracking().Where(l => l.Id == list.Id).Select(l => l.Version).FirstAsync(cancellationToken);
        return new CostPriceApplyResult(applied.Value.Count, version);
    }

    /// <summary>"Qual preço o cliente paga?" (CA 14): o resolvedor para o produto no canal e cliente dados.</summary>
    public async Task<Result<PriceResolutionView>> ResolveAsync(Guid productId, SalesChannel channel, Guid? customerId, Guid? appId, CancellationToken cancellationToken = default)
    {
        if (!await db.Products.AnyAsync(p => p.Id == productId && !p.HasVariants, cancellationToken))
        {
            return Error.NotFound("product_not_found", "Produto não encontrado.");
        }

        var found = await resolver.ResolveAsync([productId], new PriceContext(channel, customerId, null, appId), cancellationToken);
        return found.TryGetValue(productId, out var r)
            ? new PriceResolutionView(productId, r.Price, r.PriceListId, r.PriceListName, r.PriceListVersion, r.Origin)
            : new PriceResolutionView(productId, null, null, null, null, null);
    }

    // ---------- apoio ----------

    private static Error NotFound() => Error.NotFound("price_list_not_found", "Tabela de preço não encontrada.");

    private static Error Invalid(string field, string message) => Error.Validation("validation", message, new Dictionary<string, string[]> { [field] = [message] });

    private static string NameOf(PartySummary party) => string.IsNullOrWhiteSpace(party.TradeName) ? party.LegalName : party.TradeName!;

    /// <summary>Valida e aplica a entrada na tabela (nova ou existente, sem a padrão).</summary>
    private async Task<Error?> ApplyInputAsync(PriceList list, PriceListInput input, PriceList? current, CancellationToken ct)
    {
        var name = (input.Name ?? string.Empty).Trim();
        if (await NameErrorAsync(name, current?.Id, ct) is { } nameError)
        {
            return nameError;
        }

        PriceChannel channel;
        var allChannels = false;
        Guid? appId = null;
        switch (input.Kind)
        {
            case PriceListKind.Channel:
            case PriceListKind.Promotion:
                allChannels = input.Kind == PriceListKind.Promotion && input.AllChannels;
                if (!allChannels && input.Channel is null)
                {
                    return Invalid("channel", "Escolha o canal da tabela.");
                }

                channel = input.Channel ?? PriceChannel.DirectSale;
                // MKT-00h CA 1 e 3: a tabela (ou promoção) do canal Marketplace só com o módulo de canais liberado; o Catálogo não referencia o módulo, só lê a liberação.
                if (!allChannels && channel == PriceChannel.Marketplace && tenant.Resolved?.IsReleased("marketplaces") != true)
                {
                    return Invalid("channel", "Tabela de marketplace chega com a integração de marketplaces.");
                }

                if (!allChannels && channel == PriceChannel.ConnectedApp && input.AppId is { } app)
                {
                    if (!(await apps.AppsAsync(ct)).Any(a => a.AppId == app))
                    {
                        return Invalid("appId", "Escolha um aplicativo conectado.");
                    }

                    appId = app;
                }
                else if (!allChannels && channel == PriceChannel.ConnectedApp && input.Kind == PriceListKind.Channel)
                {
                    return Invalid("appId", "Escolha o aplicativo conectado da tabela.");
                }

                break;
            case PriceListKind.Customer:
                channel = PriceChannel.DirectSale;
                break;
            default:
                return Invalid("kind", "Escolha o tipo: canal, cliente ou promoção.");
        }

        if (input.ValidFrom is { } from && input.ValidTo is { } to && to < from)
        {
            return Invalid("validTo", "O fim da vigência não pode ser antes do início.");
        }

        if (input.Kind == PriceListKind.Promotion && (input.ValidFrom is null || input.ValidTo is null))
        {
            return Invalid("validTo", "Informe o início e o fim da promoção.");
        }

        if (await RuleErrorAsync(input, current, ct) is { } ruleError)
        {
            return ruleError;
        }

        list.Name = name;
        list.Channel = channel;
        list.AllChannels = allChannels;
        list.AppId = appId;
        list.StoreId = null;
        list.ValidFrom = input.ValidFrom;
        list.ValidTo = input.ValidTo;
        list.RuleKind = input.RuleKind;
        list.BaseListId = input.RuleKind == PriceRuleKind.BaseList ? input.BaseListId : null;
        list.AdjustPct = input.RuleKind == PriceRuleKind.BaseList ? input.AdjustPct : null;
        list.AdjustAmount = input.RuleKind == PriceRuleKind.BaseList && input.AdjustPct is null ? input.AdjustAmount : null;
        list.MarginPct = input.RuleKind == PriceRuleKind.ReferenceCost ? input.MarginPct : null;
        list.Rounding = input.RuleKind == PriceRuleKind.Fixed ? PriceRounding.Cent : input.Rounding ?? (await policy.CurrentAsync(ct))?.Rounding ?? PriceRounding.Cent;
        return list.IsActive ? await ChannelErrorAsync(list, ct) : null;
    }

    private async Task<Error?> RuleErrorAsync(PriceListInput input, PriceList? current, CancellationToken ct)
    {
        switch (input.RuleKind)
        {
            case PriceRuleKind.Fixed:
                return null;
            case PriceRuleKind.BaseList:
                if (input.BaseListId is not { } baseId || baseId == current?.Id)
                {
                    return Invalid("baseListId", "Escolha a tabela base (outra tabela).");
                }

                // B4: a base fica travada até o fim da transação (não muda de regra nem é desativada no meio da validação).
                var baseList = await prices.LockAsync(baseId, ct);
                if (baseList is null || !baseList.IsActive || baseList.RuleKind == PriceRuleKind.BaseList)
                {
                    return Invalid("baseListId", "A base precisa ser uma tabela ativa que não seja derivada de outra.");
                }

                if ((current is null || current.IsActive) && await DerivedLimitErrorAsync(baseId, current?.Id, ct) is { } derivedError)
                {
                    return derivedError;
                }

                if (current is not null && await db.PriceLists.AnyAsync(l => l.BaseListId == current.Id && l.RuleKind == PriceRuleKind.BaseList, ct))
                {
                    return Invalid("ruleKind", "Esta tabela é base de outra derivada: ela não pode ser derivada também.");
                }

                if (input.AdjustPct is { } pct)
                {
                    return PriceListRules.IsValidAdjustPct(pct) ? null : Invalid("adjustPct", "Informe um percentual de −99,99% a 1.000%, com até 4 casas.");
                }

                return input.AdjustAmount is { } amount && PriceListRules.IsValidAdjustAmount(amount)
                    ? null
                    : Invalid("adjustPct", "Informe o acréscimo ou desconto: em % ou em R$ (diferente de zero, até 2 casas).");
            case PriceRuleKind.ReferenceCost:
                if (!await permissions.HasPermissionAsync("pricing", "view", ct))
                {
                    return Error.Forbidden(Error.Codes.Forbidden, "Tabela pelo custo exige a permissão de ver a Precificação. Fale com o administrador.");
                }

                if (await policy.CurrentAsync(ct) is null)
                {
                    return Error.Conflict("pricing_not_configured", "Configure a política de preço antes de criar tabela pelo custo.");
                }

                return input.MarginPct is { } margin && PriceListRules.IsValidMarginPct(margin) ? null : Invalid("marginPct", "Informe a margem de 0% a 99,99%, com até 4 casas.");
            default:
                return Invalid("ruleKind", "Escolha a regra da tabela.");
        }
    }

    private async Task<Error?> NameErrorAsync(string name, Guid? self, CancellationToken ct)
    {
        if (name.Length == 0 || name.Length > PriceListRules.NameMax)
        {
            return Invalid("name", $"Informe o nome da tabela (até {PriceListRules.NameMax} caracteres).");
        }

        // Poucas tabelas por tenant: compara em memória, sem diferenciar maiúsculas.
        var names = await db.PriceLists.AsNoTracking().Where(l => l.IsActive && l.Id != self).Select(l => l.Name).ToListAsync(ct);
        return names.Any(n => string.Equals(n.Trim(), name, StringComparison.OrdinalIgnoreCase))
            ? Invalid("name", "Já existe uma tabela ativa com este nome.")
            : null;
    }

    /// <summary>
    /// Uma tabela de canal ativa por canal + aplicativo (CA 2). O canal Marketplace fica de fora (MKT-00h, revisão B1): cada conta de canal aponta a sua tabela, então
    /// várias tabelas Marketplace ativas convivem.
    /// </summary>
    private async Task<Error?> ChannelErrorAsync(PriceList list, CancellationToken ct)
    {
        if (list.Kind != PriceListKind.Channel || list.Channel == PriceChannel.Marketplace)
        {
            return null;
        }

        var other = await db.PriceLists.AsNoTracking()
            .Where(l => l.IsActive && l.Id != list.Id && l.Kind == PriceListKind.Channel && l.Channel == list.Channel && l.AppId == list.AppId && l.StoreId == list.StoreId)
            .Select(l => l.Name).FirstOrDefaultAsync(ct);
        return other is null ? null : Invalid("channel", $"Já existe a tabela ativa \"{other}\" para este canal. Desative-a ou altere aquela.");
    }

    /// <summary>Preço efetivo atual de cada produto da tabela (antes de mudar a regra).</summary>
    private async Task<Dictionary<Guid, decimal>> EffectiveAsync(PriceList list, CancellationToken ct)
    {
        var baseId = list.RuleKind == PriceRuleKind.BaseList ? list.BaseListId : null;
        var products = await db.PriceListItems.AsNoTracking().Where(i => i.MinQuantity == 1m && (i.PriceListId == list.Id || i.PriceListId == baseId))
            .Select(i => i.ProductId).Distinct().ToListAsync(ct);
        var effective = await listPrices.ForAsync([list], products, ct);
        return effective.ToDictionary(e => e.Key.ProductId, e => e.Value);
    }

    /// <summary>Permissão → política → tabela, nessa ordem (sem <c>pricing.view</c>, nem se sabe se a tabela existe).</summary>
    private async Task<Result<PriceList>> CostContextAsync(Guid id, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync("pricing", "view", ct))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Gerar preços pelo custo exige a permissão de ver a Precificação. Fale com o administrador.");
        }

        if (await policy.CurrentAsync(ct) is null)
        {
            return Error.Conflict("pricing_not_configured", "Configure a política de preço antes.");
        }

        var list = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (list is null)
        {
            return NotFound();
        }

        if (list.RuleKind != PriceRuleKind.ReferenceCost || list.MarginPct is null || !list.IsActive)
        {
            return Invalid("ruleKind", "Só a tabela ativa com a regra \"custo de referência com margem\" gera preços pelo custo.");
        }

        return list;
    }

    /// <summary>Os produtos que entram na geração pelo custo (ativos, sem ser pai de grade), com a busca por trecho do nome.</summary>
    private IQueryable<Product> CostProducts(string? q)
    {
        var query = db.Products.AsNoTracking().Where(p => p.IsActive && !p.HasVariants);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var text = SearchText.Normalize(q);
            query = query.Where(p => p.SearchText.Contains(text));
        }

        return query;
    }

    /// <summary>
    /// Linhas da geração (até 500 produtos, A2): preço atual, novo pela ficha (via <see cref="IItemPricing"/>) e o motivo de quem fica de fora. O
    /// <see cref="IItemPricing"/> só calcula um item por chamada (<c>ResultForItemAsync</c>; o <c>LiveUnitCostsAsync</c> em lote é o custo de
    /// material, sem as despesas da política): a conta segue item a item, limitada pela página.
    /// </summary>
    private async Task<List<CostPriceRow>> CostRowsAsync(PriceList list, IReadOnlyCollection<Guid> only, CancellationToken ct)
    {
        var query = CostProducts(null).Where(p => only.Contains(p.Id));

        var products = await query.OrderBy(p => p.SaleName).ThenBy(p => p.Id).Select(p => new { p.Id, p.SaleName, p.ItemId }).ToListAsync(ct);
        var ids = products.Select(p => p.Id).ToList();
        var own = await db.PriceListItems.AsNoTracking().Where(i => i.PriceListId == list.Id && i.MinQuantity == 1m && ids.Contains(i.ProductId))
            .ToDictionaryAsync(i => i.ProductId, ct);
        var rows = new List<CostPriceRow>();
        foreach (var product in products)
        {
            var current = own.TryGetValue(product.Id, out var row) ? row.Price : (decimal?)null;
            if (row is { IsException: true })
            {
                rows.Add(new CostPriceRow(product.Id, product.SaleName, current, null, null, true, "Exceção: o preço fixo fica."));
                continue;
            }

            var result = await pricing.ResultForItemAsync(product.ItemId, ct);
            if (result?.ReferenceCost is not { } cost || cost <= 0m)
            {
                rows.Add(new CostPriceRow(product.Id, product.SaleName, current, null, null, false, "Sem custo de referência: complete a ficha de custo."));
                continue;
            }

            var price = PriceListRules.FromCost(cost, list.MarginPct!.Value, result.VariablePct, list.Rounding);
            rows.Add(price is null
                ? new CostPriceRow(product.Id, product.SaleName, current, null, cost, false, "A margem com as despesas chega a 100%: não existe preço.")
                : new CostPriceRow(product.Id, product.SaleName, current, price, cost, false, null));
        }

        return rows;
    }

    private async Task<IReadOnlyList<PriceListView>> ViewsAsync(IReadOnlyList<PriceList> lists, CancellationToken ct)
    {
        var ids = lists.Select(l => l.Id).ToList();
        var products = await db.PriceListItems.AsNoTracking().Where(i => ids.Contains(i.PriceListId) && i.MinQuantity == 1m)
            .GroupBy(i => i.PriceListId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var customers = await db.CustomerPriceLists.AsNoTracking().Where(c => ids.Contains(c.PriceListId))
            .GroupBy(c => c.PriceListId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var baseIds = lists.Where(l => l.BaseListId is not null).Select(l => l.BaseListId!.Value).Distinct().ToList();
        var baseNames = await db.PriceLists.AsNoTracking().Where(l => baseIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Name, ct);
        var appNames = lists.Any(l => l.AppId is not null) ? (await apps.AppsAsync(ct)).ToDictionary(a => a.AppId, a => a.Name) : [];
        var today = BusinessTime.Today(clock);
        // M3: a margem da tabela pelo custo é dado da Precificação; sem pricing.view, vem nula.
        var seesMargin = lists.Any(l => l.MarginPct is not null) && await permissions.HasPermissionAsync("pricing", "view", ct);
        return lists.Select(l => new PriceListView(
            l.Id, l.Name, l.Channel, l.StoreId, l.IsDefault, l.Version, products.GetValueOrDefault(l.Id), l.Kind, l.IsActive, l.AllChannels, l.AppId,
            l.AppId is { } app ? appNames.GetValueOrDefault(app) : null, l.ValidFrom, l.ValidTo, l.RuleKind, l.BaseListId,
            l.BaseListId is { } b ? baseNames.GetValueOrDefault(b) : null, l.AdjustPct, l.AdjustAmount, seesMargin ? l.MarginPct : null, l.Rounding, customers.GetValueOrDefault(l.Id),
            PriceListRules.IsInForce(l, today))).ToList();
    }
}
