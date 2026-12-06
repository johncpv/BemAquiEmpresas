using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Engineering.Contracts;
using BemAqui.Engineering.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.Production.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Engineering.Application;

/// <summary>
/// Estrutura padrão do produto acabado (ENG-03): lista, tela do produto, criar (vazia ou de uma BOM de OS), salvar, liberar, revisar e descartar,
/// com o mesmo ciclo e as mesmas regras de linha da BOM da OS (ENG-02). O item e a unidade são só ids, conferidos pelos contratos do Estoque
/// (ADR 0006). A liberação publica <see cref="StandardBomReleased"/> no outbox; a ficha de custo lê a liberada pelo <see cref="IStandardBoms"/>.
/// </summary>
public sealed class StandardBomService(
    IEngineeringDb db, IItems items, IItemUnits units, IUnitConversion conversion, IProductionOrders orders, ICurrentUser currentUser, IUserDirectory users,
    IEventPublisher events, TimeProvider clock, IStandardBoms standardBoms)
{
    public const string RevisionIndex = "ux_standard_boms_item_revision";
    public const string ReleasedIndex = "ux_standard_boms_released";
    public const string DraftIndex = "ux_standard_boms_draft";
    public const string LineItemIndex = "ux_standard_bom_lines_item";

    /// <summary>
    /// Engenharia → Estruturas padrão (CA 1): um produto por linha, com a liberada vigente e o rascunho; busca por código ou nome (pelo
    /// <c>IItems</c>, até <see cref="StandardBomRules.SearchLimit"/> produtos ativos). Paginada no banco: a mais recente (liberação ou criação) primeiro.
    /// </summary>
    public async Task<PagedList<StandardBomSummary>> ListAsync(string? q, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var query = db.StandardBoms.AsNoTracking().Where(b => b.Status != BomStatus.Superseded);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            term = term.Length > 100 ? term[..100] : term;
            var matches = (await EligibleAsync(term, StandardBomRules.SearchLimit, cancellationToken)).Select(i => i.Id).ToList();
            query = query.Where(b => matches.Contains(b.ItemId));
        }

        var grouped = query.GroupBy(b => b.ItemId).Select(g => new { ItemId = g.Key, Updated = g.Max(b => b.ReleasedAt ?? b.CreatedAt) });
        var total = await grouped.CountAsync(cancellationToken);
        var pageRows = await grouped.OrderByDescending(r => r.Updated).ThenBy(r => r.ItemId).Skip(page.Skip).Take(page.PageSize).ToListAsync(cancellationToken);
        var ids = pageRows.Select(r => r.ItemId).ToList();
        var current = ids.Count == 0
            ? []
            : await db.StandardBoms.AsNoTracking().Where(b => ids.Contains(b.ItemId) && b.Status != BomStatus.Superseded).ToListAsync(cancellationToken);
        var byItem = current.ToLookup(b => b.ItemId);
        var found = (await items.FindAsync(ids, cancellationToken)).ToDictionary(i => i.Id);
        var counts = await LineCountsAsync(current.Where(b => b.Status == BomStatus.Released).Select(b => b.Id).ToList(), cancellationToken);
        var rows = pageRows.Where(r => found.ContainsKey(r.ItemId)).Select(r =>
        {
            var item = found[r.ItemId];
            var released = byItem[r.ItemId].FirstOrDefault(b => b.Status == BomStatus.Released);
            var draft = byItem[r.ItemId].FirstOrDefault(b => b.IsDraft);
            return new StandardBomSummary(item.Id, item.Code, item.Name, item.IsActive, released?.Revision, released?.ReleasedAt, released is null ? 0 : counts.GetValueOrDefault(released.Id),
                draft?.Revision, r.Updated);
        }).ToList();
        return new PagedList<StandardBomSummary>(rows, page.Page, page.PageSize, total);
    }

    /// <summary>
    /// Produtos acabados e itens fabricados ativos para "Nova estrutura padrão" (CA 2; CFG-05b A-1), marcando os que já têm estrutura.
    /// </summary>
    public async Task<IReadOnlyList<StandardBomProductOption>> ProductOptionsAsync(string? q, CancellationToken cancellationToken = default)
    {
        var term = q is { Length: > 100 } ? q[..100] : q;
        var found = (await EligibleAsync(term, 40, cancellationToken)).Where(i => i.IsActive && !i.IsDeleted).Take(20).ToList();
        var ids = found.Select(i => i.Id).ToList();
        var with = (await db.StandardBoms.AsNoTracking().Where(b => ids.Contains(b.ItemId)).Select(b => b.ItemId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        return found.Select(i => new StandardBomProductOption(i.Id, i.Code, i.Name, i.UnitCode, with.Contains(i.Id))).ToList();
    }

    /// <summary>Tela da estrutura do produto (CA 2 a 4): a liberada vigente, o rascunho, as revisões e, sem estrutura, a BOM de OS sugerida.</summary>
    public async Task<Result<StandardBomItemView>> GetItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await ProductAsync(itemId, cancellationToken, allowExisting: true);
        if (item.IsFailure)
        {
            return item.Error!;
        }

        var product = item.Value;
        var boms = await db.StandardBoms.AsNoTracking().Where(b => b.ItemId == itemId).OrderByDescending(b => b.Revision).ToListAsync(cancellationToken);
        var current = boms.Where(b => b.Status != BomStatus.Superseded).ToList();
        var details = (await DetailsAsync(current, cancellationToken)).ToDictionary(d => d.Id);
        var counts = await LineCountsAsync(boms.Select(b => b.Id).ToList(), cancellationToken);
        var names = await NamesAsync(boms.Select(b => b.ReleasedBy), cancellationToken);
        var revisions = boms.Select(b => new StandardBomRevisionSummary(b.Id, b.Revision, b.Status, counts.GetValueOrDefault(b.Id), b.CreatedAt, b.ReleasedAt,
            b.ReleasedBy is { } by ? names.GetValueOrDefault(by) : null)).ToList();
        return new StandardBomItemView(product.Id, product.Code, product.Name, product.UnitCode, product.IsActive,
            current.FirstOrDefault(b => b.Status == BomStatus.Released) is { } released ? details[released.Id] : null,
            current.FirstOrDefault(b => b.IsDraft) is { } draft ? details[draft.Id] : null,
            revisions, boms.Count == 0 ? await SuggestionAsync(itemId, cancellationToken) : null);
    }

    public async Task<Result<StandardBomDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var bom = await db.StandardBoms.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        return bom is null ? NotFound() : (await DetailsAsync([bom], cancellationToken))[0];
    }

    /// <summary>Itens para a linha (CA 3): ativos, sem Serviço e sem o próprio produto, com as unidades usáveis (sem saldo: a estrutura não reserva).</summary>
    public async Task<Result<IReadOnlyList<BomItemOption>>> ItemOptionsAsync(Guid itemId, string? q, CancellationToken cancellationToken = default)
    {
        var product = await ProductAsync(itemId, cancellationToken, allowExisting: true);
        if (product.IsFailure)
        {
            return product.Error!;
        }

        var term = q is { Length: > 100 } ? q[..100] : q;
        var found = (await items.SearchAsync(null, term, 40, cancellationToken))
            .Where(i => i.IsActive && !i.IsDeleted && i.Type != ItemType.Service && i.Id != itemId).Take(20).ToList();
        var options = await units.ForItemsAsync(found.Select(i => i.Id).ToList(), cancellationToken);
        return found.Select(i => new BomItemOption(i.Id, i.Code, i.Name, i.Type, i.UnitId, i.UnitCode, options.GetValueOrDefault(i.Id) ?? [new ItemUnitOption(i.UnitId, i.UnitCode, true, 1m)], null))
            .ToList();
    }

    /// <summary>
    /// "Nova estrutura padrão" (CA 2): só produto acabado ativo, uma estrutura por item; nasce a revisão 0 em rascunho, vazia ou com as linhas de uma
    /// BOM liberada de OS. Duas criações juntas: o índice único parcial do rascunho deixa uma, a outra recebe 409.
    /// </summary>
    public async Task<Result<StandardBomDetail>> CreateAsync(StandardBomCreateInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var product = await ProductAsync(input.ItemId, cancellationToken);
        if (product.IsFailure)
        {
            return product.Error!;
        }

        if (!product.Value.IsActive)
        {
            return BomRules.Invalid("itemId", "Escolha um produto acabado ou item fabricado ativo.");
        }

        if (await db.StandardBoms.AsNoTracking().AnyAsync(b => b.ItemId == input.ItemId, cancellationToken))
        {
            return Exists(input.ItemId);
        }

        List<(Guid ItemId, decimal Quantity, Guid UnitId, decimal ScrapPct, string? Notes)> source = [];
        if (input.CopyFromBomId is { } bomId)
        {
            var origin = await db.Boms.AsNoTracking().FirstOrDefaultAsync(b => b.Id == bomId, cancellationToken);
            if (origin is null || origin.IsDraft)
            {
                return BomRules.Invalid("copyFromBomId", "Escolha uma BOM liberada de uma OS para partir.");
            }

            // A BOM de partida é de uma OS deste produto (a sugestão só oferece essas): BOM de outro produto não vira estrutura deste.
            var originOrder = await orders.FindManyAsync([origin.ProductionOrderId], cancellationToken);
            if (originOrder.Count == 0 || originOrder[0].ProductId != input.ItemId)
            {
                return BomRules.Invalid("copyFromBomId", StandardBomRules.OtherProductMessage);
            }

            source = (await db.BomLines.AsNoTracking().Where(l => l.BomId == bomId).OrderBy(l => l.Sequence).ToListAsync(cancellationToken))
                .Select(l => (l.ItemId, l.Quantity, l.UnitId, l.ScrapPct, l.Notes)).ToList();
        }

        var bom = new StandardBom { ItemId = input.ItemId, Revision = 0, CopiedFromBomId = input.CopyFromBomId, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId };
        db.StandardBoms.Add(bom);
        await CopyLinesAsync(bom, source, cancellationToken);
        return await SaveNewAsync(bom, cancellationToken);
    }

    /// <summary>
    /// "Salvar estrutura" (CA 3): só o rascunho, na versão aberta. Linha com id é deste rascunho (outra estrutura: 404); as que saíram da lista são
    /// removidas; a quantidade por unidade na unidade de estoque é recalculada. A versão (xmin) sobe a cada gravação.
    /// </summary>
    public async Task<Result<StandardBomDetail>> SaveAsync(Guid id, StandardBomUpdate input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var bom = loaded.Value;
        var existing = await db.StandardBomLines.Where(l => l.StandardBomId == id).ToDictionaryAsync(l => l.Id, cancellationToken);
        var (lines, errors) = BomRules.Validate(input.Lines);
        var seen = new HashSet<Guid>();
        foreach (var line in lines)
        {
            if (line.Id is { } lineId && (!existing.ContainsKey(lineId) || !seen.Add(lineId)))
            {
                return Error.NotFound("standard_bom_line_not_found", "Linha não encontrada nesta estrutura.");
            }
        }

        var computed = await ComputeAsync(bom.ItemId, lines, existing.Values.Select(l => l.ItemId).ToHashSet(), errors, cancellationToken);
        if (BomRules.ToError(errors) is { } invalid)
        {
            return invalid;
        }

        db.Entry(bom).Property(b => b.Version).OriginalValue = input.Version;
        foreach (var (line, unitId, perUnit) in computed)
        {
            var entity = line.Id is { } lineId ? existing[lineId] : new StandardBomLine { StandardBomId = bom.Id };
            entity.Sequence = line.Sequence;
            entity.ItemId = line.ItemId;
            entity.Quantity = line.Quantity;
            entity.UnitId = unitId;
            entity.ScrapPct = line.ScrapPct;
            entity.Notes = line.Notes;
            entity.QuantityPerUnit = perUnit;
            if (line.Id is null)
            {
                db.StandardBomLines.Add(entity);
            }
        }

        db.StandardBomLines.RemoveRange(existing.Values.Where(l => !seen.Contains(l.Id)));
        db.Entry(bom).State = EntityState.Modified;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, LineItemIndex))
        {
            return Conflict();
        }

        return (await DetailsAsync([bom], cancellationToken))[0];
    }

    /// <summary>
    /// "Liberar estrutura" e "Liberar revisão" (CA 4): na mesma transação a revisão fica <c>Released</c> (com quem e quando), a anterior fica
    /// <c>Superseded</c> e o <see cref="StandardBomReleased"/> vai para o outbox. Estrutura sem componente não é liberada. Duas liberações juntas:
    /// uma grava, a outra 409 (<c>xmin</c> e o índice).
    /// </summary>
    public async Task<Result<StandardBomDetail>> ReleaseAsync(Guid id, BomVersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var bom = loaded.Value;
        var lines = await db.StandardBomLines.Where(l => l.StandardBomId == id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        if (lines.Count == 0)
        {
            return BomRules.Invalid("lines", "Inclua pelo menos um componente antes de liberar a estrutura.");
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var computed = await ComputeAsync(bom.ItemId, lines.Select(l => new NormalizedBomLine(l.Id, l.Sequence, l.ItemId, l.Quantity, l.UnitId, l.ScrapPct, l.Notes)).ToList(),
            lines.Select(l => l.ItemId).ToHashSet(), errors, cancellationToken);

        // Na liberação, componente inativo não entra e nenhuma linha pode zerar na unidade de estoque (a ficha perderia o material).
        var found = (await items.FindAsync(lines.Select(l => l.ItemId).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id);
        for (var i = 0; i < lines.Count; i++)
        {
            if (found.GetValueOrDefault(lines[i].ItemId) is { IsActive: false } inactive)
            {
                errors.TryAdd($"lines[{i}].itemId", [StandardBomRules.InactiveMessage(inactive.Code, inactive.Name)]);
            }
        }

        foreach (var (line, _, perUnit) in computed)
        {
            if (StandardBomRules.RoundsToZero(line.Quantity, perUnit) && found.GetValueOrDefault(line.ItemId) is { } zero)
            {
                errors.TryAdd($"lines[{lines.FindIndex(l => l.Id == line.Id)}].quantity", [StandardBomRules.ZeroMessage(zero.Code, zero.Name, zero.UnitCode)]);
            }
        }

        if (BomRules.ToError(errors) is { } invalid)
        {
            return invalid;
        }

        if (await CycleAsync(bom.ItemId, lines.Select(l => l.ItemId).Distinct().ToList(), cancellationToken) is { } via && found.GetValueOrDefault(via) is { } back)
        {
            return BomRules.Invalid($"lines[{lines.FindIndex(l => l.ItemId == via)}].itemId", StandardBomRules.CycleMessage(back.Code, back.Name));
        }

        foreach (var (line, _, perUnit) in computed)
        {
            lines.Single(l => l.Id == line.Id).QuantityPerUnit = perUnit;
        }

        var previous = await db.StandardBoms.FirstOrDefaultAsync(b => b.ItemId == bom.ItemId && b.Status == BomStatus.Released && b.Id != bom.Id, cancellationToken);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            db.Entry(bom).Property(b => b.Version).OriginalValue = input.Version;
            if (previous is not null)
            {
                previous.Supersede();
                await db.SaveChangesAsync(cancellationToken);
            }

            bom.Release(clock.GetUtcNow(), currentUser.UserId);
            events.Publish(new StandardBomReleased(bom.Id, bom.ItemId, bom.Revision, previous?.Id));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex, ReleasedIndex))
        {
            return Error.Conflict("standard_bom_conflict", "Outra revisão da estrutura deste produto foi liberada agora. Recarregue.");
        }

        return (await DetailsAsync([bom], cancellationToken))[0];
    }

    /// <summary>"Revisar estrutura" (CA 4): nasce a revisão n + 1 em rascunho com as linhas da liberada, que continua valendo até a nova ser liberada.</summary>
    public async Task<Result<StandardBomDetail>> ReviseAsync(Guid id, BomVersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var released = await db.StandardBoms.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (released is null)
        {
            return NotFound();
        }

        if (released.Status != BomStatus.Released)
        {
            return Error.Conflict("standard_bom_not_released", "Só a estrutura liberada vigente é revisada.");
        }

        if (released.Version != input.Version)
        {
            return Stale();
        }

        var existing = await db.StandardBoms.AsNoTracking().Where(b => b.ItemId == released.ItemId).ToListAsync(cancellationToken);
        if (existing.FirstOrDefault(b => b.IsDraft) is { } draft)
        {
            return DraftExists(draft.Id);
        }

        var bom = new StandardBom
        {
            ItemId = released.ItemId, Revision = existing.Max(b => b.Revision) + 1, CreatedAt = clock.GetUtcNow(), CreatedBy = currentUser.UserId,
        };
        db.StandardBoms.Add(bom);
        var source = (await db.StandardBomLines.AsNoTracking().Where(l => l.StandardBomId == id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken))
            .Select(l => (l.ItemId, l.Quantity, l.UnitId, l.ScrapPct, l.Notes)).ToList();
        await CopyLinesAsync(bom, source, cancellationToken);
        return await SaveNewAsync(bom, cancellationToken);
    }

    /// <summary>"Descartar rascunho" (CA 4): só o rascunho é apagado; a liberada anterior, se houver, continua valendo. A auditoria guarda quem descartou.</summary>
    public async Task<Result> DiscardAsync(Guid id, BomVersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var bom = loaded.Value;
        db.Entry(bom).Property(b => b.Version).OriginalValue = input.Version;
        db.StandardBomLines.RemoveRange(await db.StandardBomLines.Where(l => l.StandardBomId == id).ToListAsync(cancellationToken));
        db.StandardBoms.Remove(bom);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Item do tenant que pode ter estrutura (404 inexistente ou excluído, IDOR; 422 se não é produto acabado nem fabricado). Com
    /// <paramref name="allowExisting"/>, o item que já tem estrutura continua abrindo mesmo depois de deixar de ser fabricado (CFG-05b A-4): a
    /// estrutura é mantida e só deixa de ser oferecida para item novo.
    /// </summary>
    private async Task<Result<ItemSummary>> ProductAsync(Guid itemId, CancellationToken ct, bool allowExisting = false)
    {
        var found = await items.FindAsync([itemId], ct);
        if (found.Count == 0 || found[0].IsDeleted)
        {
            return Error.NotFound("item_not_found", "Item não encontrado.");
        }

        if (StandardBomRules.CanHaveStructure(found[0]) || (allowExisting && await db.StandardBoms.AsNoTracking().AnyAsync(b => b.ItemId == itemId, ct)))
        {
            return found[0];
        }

        return BomRules.Invalid("itemId", StandardBomRules.NotMadeMessage);
    }

    /// <summary>
    /// Itens ativos que podem ter estrutura, pela busca do <c>IItems</c>: os produtos acabados (como antes) e os itens marcados Fabricado de outro
    /// tipo (CFG-05b A-1). Tenant sem item Fabricado recebe exatamente a busca de antes (A-5).
    /// </summary>
    private async Task<IReadOnlyList<ItemSummary>> EligibleAsync(string? term, int limit, CancellationToken ct)
    {
        var finished = await items.SearchAsync(ItemType.Finished, term, limit, ct);
        var made = (await items.SearchAsync(null, term, limit, ct)).Where(i => i.Type != ItemType.Finished && StandardBomRules.CanHaveStructure(i)).ToList();
        return made.Count == 0 ? finished : finished.Concat(made).DistinctBy(i => i.Id).Take(limit).ToList();
    }

    private async Task<Result<StandardBom>> LoadDraftAsync(Guid id, uint version, CancellationToken ct)
    {
        var bom = await db.StandardBoms.FirstOrDefaultAsync(b => b.Id == id, ct);
        if (bom is null)
        {
            return NotFound();
        }

        if (!bom.IsDraft)
        {
            return Error.Conflict("standard_bom_not_draft", "A estrutura liberada não muda. Para mudar, revise a estrutura.");
        }

        return bom.Version != version ? Stale() : bom;
    }

    /// <summary>
    /// Regras da linha com os contratos do Estoque (CA 3), como na BOM da OS: item existente, sem Serviço e sem o próprio produto (o item novo precisa
    /// estar ativo), a unidade (de estoque por padrão; outra só com conversão) e a quantidade por unidade na unidade de estoque, com a perda.
    /// </summary>
    private async Task<List<(NormalizedBomLine Line, Guid UnitId, decimal PerUnit)>> ComputeAsync(
        Guid productId, IReadOnlyList<NormalizedBomLine> lines, HashSet<Guid> already, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var itemIds = lines.Select(l => l.ItemId).Where(i => i != Guid.Empty).Distinct().ToList();
        var found = (await items.FindAsync(itemIds, ct)).ToDictionary(i => i.Id);
        var options = await units.ForItemsAsync(itemIds, ct);
        var codes = await units.CodesAsync(lines.Where(l => l.UnitId != null).Select(l => l.UnitId!.Value).Distinct().ToList(), ct);
        var result = new List<(NormalizedBomLine, Guid, decimal)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var field = $"lines[{i}]";
            if (line.ItemId == Guid.Empty || errors.ContainsKey(field + ".itemId"))
            {
                continue;
            }

            var item = found.GetValueOrDefault(line.ItemId);
            var problem = line.ItemId == productId ? StandardBomRules.SelfMessage : BomRules.ItemProblem(item, productId, already.Contains(line.ItemId));
            if (problem is not null)
            {
                errors.TryAdd(field + ".itemId", [problem]);
                continue;
            }

            var unit = line.UnitId ?? item!.UnitId;
            if (unit != item!.UnitId && !(options.GetValueOrDefault(item.Id) ?? []).Any(o => o.UnitId == unit))
            {
                errors.TryAdd(field + ".unitId", [BomService.MissingConversion(codes.GetValueOrDefault(unit, "?"), item.UnitCode)]);
                continue;
            }

            if (errors.Keys.Any(k => k.StartsWith(field + ".", StringComparison.Ordinal)))
            {
                continue;
            }

            var perUnit = await StandardBomRules.PerUnitAsync(conversion, item.Id, line.Quantity, line.ScrapPct, unit, item.UnitId, ct);
            if (perUnit.IsFailure)
            {
                errors.TryAdd(field + ".unitId", [BomService.MissingConversion(codes.GetValueOrDefault(unit, "?"), item.UnitCode)]);
            }
            else
            {
                result.Add((line, unit, perUnit.Value));
            }
        }

        return result;
    }

    /// <summary>Copia as linhas da origem (BOM de OS ou a liberada), pulando item excluído, Serviço e o próprio produto; sem conversão, quantidade 0 até salvar.</summary>
    private async Task CopyLinesAsync(StandardBom bom, IReadOnlyList<(Guid ItemId, decimal Quantity, Guid UnitId, decimal ScrapPct, string? Notes)> source, CancellationToken ct)
    {
        var found = (await items.FindAsync(source.Select(l => l.ItemId).Distinct().ToList(), ct)).ToDictionary(i => i.Id);
        var sequence = 0;
        foreach (var line in source)
        {
            if (found.GetValueOrDefault(line.ItemId) is not { IsDeleted: false } item || item.Type == ItemType.Service || item.Id == bom.ItemId)
            {
                continue;
            }

            var perUnit = await StandardBomRules.PerUnitAsync(conversion, item.Id, line.Quantity, line.ScrapPct, line.UnitId, item.UnitId, ct);
            db.StandardBomLines.Add(new StandardBomLine
            {
                StandardBomId = bom.Id, Sequence = ++sequence, ItemId = item.Id, Quantity = line.Quantity, UnitId = line.UnitId, ScrapPct = line.ScrapPct, Notes = line.Notes,
                QuantityPerUnit = perUnit.IsSuccess ? perUnit.Value : 0,
            });
        }
    }

    /// <summary>
    /// Ciclo indireto na liberação: percorre, pelo <see cref="IStandardBoms"/>, os componentes que têm estrutura liberada, até
    /// <see cref="StandardBomRules.MaxDepth"/> níveis. Devolve o componente direto que leva de volta ao produto; nulo sem ciclo.
    /// </summary>
    private async Task<Guid?> CycleAsync(Guid productId, IReadOnlyCollection<Guid> components, CancellationToken ct)
    {
        var frontier = components.ToDictionary(c => c, c => c);
        var seen = components.ToHashSet();
        for (var level = 0; level < StandardBomRules.MaxDepth && frontier.Count > 0; level++)
        {
            var released = await standardBoms.ReleasedForItemsAsync(frontier.Keys.ToList(), ct);
            var next = new Dictionary<Guid, Guid>();
            foreach (var (item, root) in frontier)
            {
                if (!released.TryGetValue(item, out var structure))
                {
                    continue;
                }

                foreach (var component in structure.Components)
                {
                    if (component.ItemId == productId)
                    {
                        return root;
                    }

                    if (seen.Add(component.ItemId))
                    {
                        next[component.ItemId] = root;
                    }
                }
            }

            frontier = next;
        }

        return null;
    }

    private async Task<Result<StandardBomDetail>> SaveNewAsync(StandardBom bom, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, DraftIndex) || DbErrors.IsUniqueViolation(ex, RevisionIndex))
        {
            db.Entry(bom).State = EntityState.Detached;
            foreach (var line in db.StandardBomLines.Local.Where(l => l.StandardBomId == bom.Id).ToList())
            {
                db.Entry(line).State = EntityState.Detached;
            }

            var draft = await db.StandardBoms.AsNoTracking().FirstOrDefaultAsync(b => b.ItemId == bom.ItemId && b.Status == BomStatus.Draft, ct);
            return draft is null ? Conflict() : bom.Revision == 0 ? Exists(bom.ItemId) : DraftExists(draft.Id);
        }

        return (await DetailsAsync([bom], ct))[0];
    }

    private async Task<StandardBomSuggestion?> SuggestionAsync(Guid itemId, CancellationToken ct)
    {
        var released = await db.Boms.AsNoTracking().Where(b => b.Status == BomStatus.Released).OrderByDescending(b => b.ReleasedAt).Take(200).ToListAsync(ct);
        if (released.Count == 0)
        {
            return null;
        }

        var mine = (await orders.FindManyAsync(released.Select(b => b.ProductionOrderId).Distinct().ToList(), ct)).Where(o => o.ProductId == itemId).ToDictionary(o => o.Id);
        var bom = released.FirstOrDefault(b => mine.ContainsKey(b.ProductionOrderId));
        if (bom is null)
        {
            return null;
        }

        var count = await db.BomLines.AsNoTracking().CountAsync(l => l.BomId == bom.Id, ct);
        return new StandardBomSuggestion(bom.Id, mine[bom.ProductionOrderId].Number, bom.Revision, count, bom.ReleasedAt!.Value);
    }

    private async Task<IReadOnlyList<StandardBomDetail>> DetailsAsync(List<StandardBom> boms, CancellationToken ct)
    {
        if (boms.Count == 0)
        {
            return [];
        }

        var ids = boms.Select(b => b.Id).ToList();
        var lines = (await db.StandardBomLines.AsNoTracking().Where(l => ids.Contains(l.StandardBomId)).ToListAsync(ct)).ToLookup(l => l.StandardBomId);
        var itemIds = lines.SelectMany(g => g).Select(l => l.ItemId).Distinct().ToList();
        var found = (await items.FindAsync(itemIds, ct)).ToDictionary(i => i.Id);
        var options = await units.ForItemsAsync(itemIds, ct);
        var codes = await units.CodesAsync(lines.SelectMany(g => g).Select(l => l.UnitId).Distinct().ToList(), ct);
        var names = await NamesAsync(boms.Select(b => b.ReleasedBy), ct);
        var sourceIds = boms.Where(b => b.CopiedFromBomId != null).Select(b => b.CopiedFromBomId!.Value).Distinct().ToList();
        var sources = sourceIds.Count == 0 ? [] : await db.Boms.AsNoTracking().Where(b => sourceIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);
        var sourceOrders = sources.Count == 0 ? [] : (await orders.FindManyAsync(sources.Values.Select(s => s.ProductionOrderId).Distinct().ToList(), ct)).ToDictionary(o => o.Id);
        return boms.Select(b =>
        {
            var views = lines[b.Id].OrderBy(l => l.Sequence).Select(l =>
            {
                var item = found.GetValueOrDefault(l.ItemId);
                return new StandardBomLineView(l.Id, l.Sequence, l.ItemId, item?.Code ?? "—", item?.Name ?? "Item não encontrado", item?.Type ?? ItemType.RawMaterial,
                    item is { IsActive: true, IsDeleted: false }, l.Quantity, l.UnitId, codes.GetValueOrDefault(l.UnitId, "?"), l.ScrapPct, l.Notes, l.QuantityPerUnit,
                    item?.UnitId ?? l.UnitId, item?.UnitCode ?? "?", options.GetValueOrDefault(l.ItemId) ?? []);
            }).ToList();
            var source = b.CopiedFromBomId is { } s ? sources.GetValueOrDefault(s) : null;
            return new StandardBomDetail(b.Id, b.ItemId, b.Revision, b.Status, b.ReleasedAt, b.ReleasedBy is { } by ? names.GetValueOrDefault(by) : null, b.CopiedFromBomId,
                source is null ? null : sourceOrders.GetValueOrDefault(source.ProductionOrderId)?.Number, views, b.Version, b.CreatedAt);
        }).ToList();
    }

    private async Task<Dictionary<Guid, int>> LineCountsAsync(List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? []
            : await db.StandardBomLines.AsNoTracking().Where(l => ids.Contains(l.StandardBomId)).GroupBy(l => l.StandardBomId).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var id in ids.Where(i => i != null).Select(i => i!.Value).Distinct())
        {
            if (await users.DisplayNameAsync(id, ct) is { } name)
            {
                names[id] = name;
            }
        }

        return names;
    }

    internal static Error NotFound() => Error.NotFound("standard_bom_not_found", "Estrutura padrão não encontrada.");

    private static Error Stale() => Error.Conflict("concurrency_conflict", "A estrutura mudou desde que você abriu. Recarregue.");

    private static Error Conflict() => Error.Conflict("standard_bom_conflict", "Outra pessoa mudou a estrutura deste produto agora. Recarregue.");

    private static Error Exists(Guid itemId) =>
        Error.Conflict("standard_bom_exists", "Este produto já tem estrutura padrão. Abra a estrutura.") with { Data = new Dictionary<string, object?> { ["itemId"] = itemId } };

    private static Error DraftExists(Guid draftId) =>
        Error.Conflict("standard_bom_draft_exists", "Esta estrutura já tem um rascunho. Abra o rascunho.") with { Data = new Dictionary<string, object?> { ["standardBomId"] = draftId } };
}

/// <summary>Regras da estrutura padrão sem banco (ENG-03).</summary>
public static class StandardBomRules
{
    public const string SelfMessage = "O produto não entra na própria estrutura.";

    /// <summary>Item que não pode ter estrutura (CFG-05b A-1): não é produto acabado nem está marcado Fabricado.</summary>
    public const string NotMadeMessage = "Só item fabricado tem estrutura padrão.";

    /// <summary>Aviso ao item com estrutura liberada que deixa de ser Fabricado (CFG-05b A-4).</summary>
    public const string LeavingMakeNotice = "Este item tem estrutura padrão. Ela foi mantida e continua valendo para quem já a usa.";

    /// <summary>
    /// Pode ter estrutura padrão (CFG-05b A-1 e A-2): produto acabado pelo tipo, qualquer que seja o modo de suprimento (as estruturas antigas
    /// ficaram <c>Buy</c> pela migration da CFG-05a), ou item marcado Fabricado de qualquer tipo menos Serviço.
    /// </summary>
    public static bool CanHaveStructure(ItemSummary item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Type == ItemType.Finished || (item.SupplyMode == SupplyMode.Make && item.Type != ItemType.Service);
    }

    public const string OtherProductMessage = "Escolha uma BOM liberada de uma OS deste produto para partir.";

    /// <summary>Níveis de estrutura percorridos na liberação para achar o ciclo (os mesmos 5 da ficha de custo).</summary>
    public const int MaxDepth = 5;

    /// <summary>Produtos casados pela busca da lista (o <c>IItems.SearchAsync</c> devolve até 100, só ativos).</summary>
    public const int SearchLimit = 100;

    /// <summary>Casas da quantidade por unidade na unidade de estoque (<c>numeric(18,6)</c>).</summary>
    public const int Decimals = 6;

    /// <summary>O <c>IUnitConversion</c> arredonda a 4 casas: converte 100 vezes a quantidade e divide, para ficar com 6.</summary>
    private const decimal Scale = 100m;

    /// <summary>
    /// Quantidade por unidade do produto na unidade de estoque, com a perda (CA 3), em 6 casas (<c>AwayFromZero</c>): qtd × (1 + perda %) e, noutra
    /// unidade, convertida pelo Estoque. Sem conversão, o erro <c>unit_conversion_missing</c>.
    /// </summary>
    public static async Task<Result<decimal>> PerUnitAsync(IUnitConversion conversion, Guid itemId, decimal quantity, decimal scrapPct, Guid unitId, Guid stockUnitId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(conversion);
        var raw = BomRules.RawRequirement(quantity, 1m, scrapPct);
        if (unitId == stockUnitId)
        {
            return Math.Round(raw, Decimals, MidpointRounding.AwayFromZero);
        }

        var converted = await conversion.ConvertAsync(itemId, raw * Scale, unitId, stockUnitId, ct);
        return converted.IsFailure ? converted : Math.Round(converted.Value / Scale, Decimals, MidpointRounding.AwayFromZero);
    }

    /// <summary>A linha tem quantidade, mas zera na unidade de estoque (6 casas): não é liberada.</summary>
    public static bool RoundsToZero(decimal quantity, decimal perUnit) => quantity > 0m && perUnit == 0m;

    public static string InactiveMessage(string code, string name) => $"O componente {code} – {name} está inativo. Troque ou remova antes de liberar a estrutura.";

    public static string ZeroMessage(string code, string name, string stockUnit) =>
        $"A quantidade de {code} – {name} fica 0 em {stockUnit} (unidade de estoque). Aumente a quantidade ou use a unidade de estoque.";

    public static string CycleMessage(string code, string name) =>
        $"O componente {code} – {name} leva de volta a este produto pela estrutura padrão dele. Tire este produto da estrutura do componente ou o componente desta.";
}
