using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Engineering.Contracts;
using BemAqui.HR.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.Production.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pricing.Application;

/// <summary>
/// Ficha de custo padrão do item (PRC-02): ler (a proposta pelo tipo quando não há ficha, sem gravar), prévia enquanto a pessoa edita e gravar
/// (versão, auditoria e o resultado em <c>item_prices</c>). Só com a política configurada (409 antes, regressão da Fábrica, CA 2). O item e as
/// referências das linhas são conferidos no dono, pelos contratos (IDOR, CA 11).
/// </summary>
public sealed class CostSheetService(
    IPricingDb db, IItems items, IPositions positions, IWorkCenters workCenters, IParties parties, CostSheetEvaluator evaluator, ICurrentUser currentUser,
    TimeProvider clock, MinimumReductionAlerts minimumAlerts, PriceRecalcTrigger recalc)
{
    public const string ConflictMessage = "A ficha de custo mudou desde que você abriu. Recarregue e tente de novo.";

    public async Task<Result<CostSheetView>> GetAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var context = await ContextAsync(itemId, cancellationToken);
        if (context.IsFailure)
        {
            return context.Error!;
        }

        var (policy, item) = context.Value;
        var sheet = await db.CostSheets.AsNoTracking().FirstOrDefaultAsync(s => s.ItemId == itemId, cancellationToken);
        if (sheet is null)
        {
            // ENG-03: sem ficha salva, a estrutura padrão liberada é só oferecida ("Usar a estrutura padrão (rev. N)"), desmarcada: o orçamento
            // (IItemPricing) só usa a estrutura pela ficha salva com a opção, e a prévia não mostra um custo que o orçamento não levaria.
            // CAT-09: o kit nasce só com os componentes (lidos do Catálogo); nada do próprio item.
            var proposal = await evaluator.KitOfAsync(item.Id, cancellationToken) is null ? CostSheetRules.Proposal(item.Id, KindOf(item.Type)) : [];
            return await ViewAsync(item, policy, null, proposal, new CostSheetInput([]), new Dictionary<int, DateTimeOffset>(),
                await StandardAsync(item, cancellationToken), cancellationToken);
        }

        var stored = await db.CostSheetLines.AsNoTracking().Where(l => l.CostSheetId == sheet.Id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var fixedAt = stored.Select((l, i) => (l, i)).Where(x => x.l.UnitCostFixedAt is not null).ToDictionary(x => x.i, x => x.l.UnitCostFixedAt!.Value);
        var input = new CostSheetInput(
            [], sheet.CostBasis, sheet.Pct, sheet.TaxPct, sheet.CommissionPct, sheet.ExpensesPct, sheet.MinMarginPct, sheet.MinPrice, UseStandardBom: sheet.UseStandardBom);
        return await ViewAsync(item, policy, sheet, stored.Select(CostSheetEvaluator.ToData).ToList(), input, fixedAt, await StandardAsync(item, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// CAT-09 (revisão): tira da entrada o material que repete um componente do kit sem custo digitado (o eco da linha "Do kit", que vem do Catálogo):
    /// ele entra pela composição, nunca pela ficha gravada. Material do componente com custo digitado é linha da ficha e fica.
    /// </summary>
    private static IReadOnlyList<CostSheetLineInput> WithoutKitEcho(IReadOnlyList<CostSheetLineInput> lines, KitComposition? kit) =>
        kit is null
            ? lines
            : lines.Where(l => !(l.CostType == CostType.Material && l.UnitCost is null && l.ItemId is { } id && kit.Components.Any(c => c.ItemId == id))).ToList();

    /// <summary>Prévia (CA 9): o mesmo cálculo do salvar, sem gravar; linha incompleta fica "Sem custo" em vez de dar erro.</summary>
    public async Task<Result<CostSheetView>> PreviewAsync(Guid itemId, CostSheetInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = await ContextAsync(itemId, cancellationToken);
        if (context.IsFailure)
        {
            return context.Error!;
        }

        var (policy, item) = context.Value;
        if (input.Lines.Count > CostSheetRules.MaxLines)
        {
            return PricingPolicyService.Field("lines", $"A ficha aceita até {CostSheetRules.MaxLines} linhas.");
        }

        var sheet = await db.CostSheets.AsNoTracking().FirstOrDefaultAsync(s => s.ItemId == itemId, cancellationToken);
        var lines = WithoutKitEcho(input.Lines, await evaluator.KitOfAsync(item.Id, cancellationToken)).Select(Data).ToList();
        var view = await ViewAsync(item, policy, sheet, lines, input, new Dictionary<int, DateTimeOffset>(), await StandardAsync(item, cancellationToken), cancellationToken);
        if (Overrides(input, Inherited(item.Id).Snapshot, policy) is { } invalid)
        {
            return invalid;
        }

        return view;
    }

    public async Task<Result<CostSheetView>> SaveAsync(Guid itemId, CostSheetInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var context = await ContextAsync(itemId, cancellationToken);
        if (context.IsFailure)
        {
            return context.Error!;
        }

        var (policy, item) = context.Value;
        var lines = new List<CostLineData>();
        if (input.Lines.Count > CostSheetRules.MaxLines)
        {
            return PricingPolicyService.Field("lines", $"A ficha aceita até {CostSheetRules.MaxLines} linhas.");
        }

        // CAT-09 (revisão): a linha "Do kit" nunca é gravada, nem se a tela a reenviar como material comum.
        var kit = await evaluator.KitOfAsync(item.Id, cancellationToken);
        var typed = WithoutKitEcho(input.Lines, kit);
        var referenced = (await items.FindAsync(typed.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value).Distinct().ToList(), cancellationToken))
            .ToDictionary(i => i.Id);
        for (var i = 0; i < typed.Count; i++)
        {
            var built = await LineAsync(i, item.Id, typed[i], referenced, cancellationToken);
            if (built.IsFailure)
            {
                return built.Error!;
            }

            lines.Add(built.Value);
        }

        // ENG-03 CA 7: o material da estrutura padrão entra depois das linhas digitadas (o índice lines[i] da tela não muda) e nunca é gravado.
        var standard = await StandardAsync(item, cancellationToken);
        if (input.UseStandardBom && standard is null)
        {
            return PricingPolicyService.Field("useStandardBom", "Este item não tem estrutura padrão liberada na Engenharia.");
        }

        var all = input.UseStandardBom ? lines.Concat(CostSheetEvaluator.StandardLines(standard!)).ToList() : lines;
        // CAT-09: no kit, os componentes entram depois de tudo, só leitura; o próprio item não tem custo (kit não tem estoque).
        if (kit is not null)
        {
            if (lines.FindIndex(l => l.CostType == CostType.Material && l.ItemId == item.Id) is >= 0 and var own)
            {
                return PricingPolicyService.Field($"lines[{own}].itemId", "Kit não tem custo próprio: o material vem dos componentes do kit.");
            }

            all = all.Concat(CostSheetEvaluator.KitLines(kit)).ToList();
        }

        await evaluator.LoadAsync(item.Id, all, policy.ToSnapshot(), input.CostBasis, cancellationToken);
        var inherited = Inherited(item.Id);
        if (Overrides(input, inherited.Snapshot, policy) is { } invalid)
        {
            return invalid;
        }

        var evals = evaluator.EvaluateRoot(all);
        for (var i = 0; i < evals.Count; i++)
        {
            if (evals[i].Problem != CostLineProblem.None)
            {
                var name = referenced.GetValueOrDefault(all[i].ItemId ?? Guid.Empty)?.Name ?? "o componente";
                if (i >= lines.Count)
                {
                    return PricingPolicyService.Field("useStandardBom", evals[i].Problem == CostLineProblem.Cycle
                        ? "Um componente da estrutura padrão leva de volta a este item pela ficha dele. Revise a estrutura na Engenharia."
                        : $"A ficha passa de {CostSheetRules.MaxDepth} níveis de componentes.");
                }

                return PricingPolicyService.Field($"lines[{i}].itemId", evals[i].Problem == CostLineProblem.Cycle
                    ? $"Este item já entra na ficha de {name}: a ficha não pode usar o próprio item por outro caminho."
                    : $"A ficha passa de {CostSheetRules.MaxDepth} níveis de componentes.");
            }
        }

        var now = clock.GetUtcNow();
        var sheet = await db.CostSheets.FirstOrDefaultAsync(s => s.ItemId == itemId, cancellationToken);
        var previous = new List<CostSheetLine>();
        if (sheet is null)
        {
            sheet = new CostSheet { ItemId = itemId, CreatedAt = now };
            db.CostSheets.Add(sheet);
        }
        else
        {
            if (input.Version is { } version)
            {
                db.Entry(sheet).Property(s => s.Version).OriginalValue = version;
            }

            previous = await db.CostSheetLines.Where(l => l.CostSheetId == sheet.Id).ToListAsync(cancellationToken);
            db.CostSheetLines.RemoveRange(previous);
        }

        var marginBefore = (sheet.MinMarginPct ?? inherited.Snapshot.MinMarginPct);
        var fixedBefore = sheet.MinPrice;
        sheet.CostBasis = input.CostBasis;
        sheet.Pct = input.Pct;
        sheet.TaxPct = input.TaxPct;
        sheet.CommissionPct = input.CommissionPct;
        sheet.ExpensesPct = input.ExpensesPct;
        sheet.MinMarginPct = input.MinMarginPct;
        sheet.MinPrice = input.MinPrice;
        sheet.UseStandardBom = input.UseStandardBom;
        sheet.Revision++;
        sheet.UpdatedAt = now;
        sheet.UpdatedBy = currentUser.UserId;
        db.CostSheetLines.AddRange(lines.Select((l, i) => new CostSheetLine
        {
            CostSheetId = sheet.Id,
            Sequence = i + 1,
            CostType = l.CostType,
            Description = l.Description,
            ItemId = l.ItemId,
            WorkCenterId = l.WorkCenterId,
            PositionId = l.PositionId,
            PartyId = l.PartyId,
            Quantity = l.Quantity,
            UnitCost = l.UnitCost,
            UnitCostFixedAt = FixedAt(l, previous, now),
        }));

        var result = CostSheetRules.Result(CostSheetEvaluator.ReferenceCost(evals), sheet.Over(inherited.Snapshot), input.MinPrice);
        var price = await db.ItemPrices.FirstOrDefaultAsync(p => p.ItemId == itemId, cancellationToken);
        if (price is null)
        {
            price = new ItemPrice { ItemId = itemId };
            db.ItemPrices.Add(price);
        }

        price.ReferenceCost = result.ReferenceCost;
        price.SuggestedPrice = result.SuggestedPrice;
        price.MinimumPrice = result.MinimumPrice;
        price.MarginPct = result.MarginPct;
        price.SheetRevision = sheet.Revision;
        price.CalculatedAt = now;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Duas primeiras gravações da mesma ficha ao mesmo tempo: o índice único do item deixa só uma.
            return Error.Conflict("concurrency_conflict", ConflictMessage);
        }

        // Revisão de segurança da PRC-04 (M5): baixar a margem mínima efetiva ou o mínimo fixo da ficha avisa o Proprietário e fica no histórico.
        var where = "Ficha de " + item.Name;
        var link = "/app/estoque/itens/" + itemId;
        await minimumAlerts.CheckAsync(nameof(CostSheet), sheet.Id, where, "margem mínima", marginBefore, sheet.MinMarginPct ?? inherited.Snapshot.MinMarginPct, percent: true, link, cancellationToken);
        await minimumAlerts.CheckAsync(nameof(CostSheet), sheet.Id, where, "mínimo fixo", fixedBefore, sheet.MinPrice, percent: false, link, cancellationToken);
        // PRC-05 CA 3: a ficha salva recalcula, pelo job, as fichas que usam este item e o "Preços a revisar" dele.
        await recalc.RequestAsync([itemId], cancellationToken);
        return await GetAsync(itemId, cancellationToken);
    }

    /// <summary>Política configurada (409 antes) e item do Estoque do tenant não excluído (404, IDOR).</summary>
    private async Task<Result<(PricingPolicy Policy, ItemSummary Item)>> ContextAsync(Guid itemId, CancellationToken ct)
    {
        var policy = await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(ct);
        if (policy is null)
        {
            return PricingCategoryRuleService.NotConfigured();
        }

        var item = First(await items.FindAsync([itemId], ct));
        return item is null || item.IsDeleted ? Error.NotFound("item_not_found", "Item não encontrado.") : (policy, item);
    }

    private async Task<CostSheetView> ViewAsync(
        ItemSummary item, PricingPolicy policy, CostSheet? sheet, IReadOnlyList<CostLineData> typed, CostSheetInput own, Dictionary<int, DateTimeOffset> fixedAt,
        ReleasedStandardBom? standard, CancellationToken ct)
    {
        // ENG-03 CA 7: com "Usar a estrutura padrão", os componentes da liberada vigente entram depois das linhas digitadas, só leitura.
        IReadOnlyList<CostLineData> lines = own.UseStandardBom && standard is not null ? typed.Concat(CostSheetEvaluator.StandardLines(standard)).ToList() : typed;
        // CAT-09: os componentes do kit entram por último, só leitura ("Do kit").
        lines = lines.Concat(CostSheetEvaluator.KitLines(await evaluator.KitOfAsync(item.Id, ct))).ToList();
        await evaluator.LoadAsync(item.Id, lines, policy.ToSnapshot(), own.CostBasis, ct);
        var inherited = Inherited(item.Id);
        var evals = evaluator.EvaluateRoot(lines);
        var effective = CostSheetRules.Over(inherited.Snapshot, own.CostBasis, own.Pct, own.TaxPct, own.CommissionPct, own.ExpensesPct, own.MinMarginPct);
        var result = CostSheetRules.Result(CostSheetEvaluator.ReferenceCost(evals), effective, own.MinPrice);

        var itemIds = lines.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value).Distinct().ToList();
        var itemNames = (await items.FindAsync(itemIds, ct)).ToDictionary(i => i.Id);
        var positionIds = lines.Where(l => l.PositionId is not null).Select(l => l.PositionId!.Value).Distinct().ToList();
        var positionNames = positionIds.Count == 0 ? new Dictionary<Guid, string>() : (await positions.FindAsync(positionIds, ct)).ToDictionary(p => p.Id, p => p.Name);
        var centerIds = lines.Where(l => l.WorkCenterId is not null).Select(l => l.WorkCenterId!.Value).Distinct().ToList();
        var centerNames = centerIds.Count == 0 ? new Dictionary<Guid, string>() : (await workCenters.FindAsync(centerIds, ct)).ToDictionary(w => w.Id, w => w.Name);
        var partyIds = lines.Where(l => l.PartyId is not null).Select(l => l.PartyId!.Value).Distinct().ToList();
        var partyNames = partyIds.Count == 0 ? new Dictionary<Guid, string>() : (await parties.FindManyAsync(partyIds, ct)).ToDictionary(p => p.Id, p => p.TradeName ?? p.LegalName);

        var views = lines.Select((l, i) =>
        {
            var found = l.ItemId is { } id ? itemNames.GetValueOrDefault(id) : null;
            var fixedCost = CostSheetRules.IsValueLine(l.CostType) ? null : l.UnitCost;
            return new CostSheetLineView(
                l.CostType, l.Description, l.ItemId, found?.Code, found?.Name, found?.UnitCode, l.ItemId == item.Id, l.WorkCenterId,
                l.WorkCenterId is { } wc ? centerNames.GetValueOrDefault(wc) : null, l.PositionId, l.PositionId is { } p ? positionNames.GetValueOrDefault(p) : null,
                l.PartyId, l.PartyId is { } party ? partyNames.GetValueOrDefault(party) : null, l.Quantity, fixedCost, fixedCost is not null && fixedAt.TryGetValue(i, out var at) ? at : null,
                evals[i].UnitCost, evals[i].Total, evals[i].Source, evals[i].SourceRevision, l.StandardRevision, l.FromKit);
        }).ToList();

        var inheritedView = new CostSheetInherited(inherited.Snapshot.CostBasis, inherited.Snapshot.DefaultPct, inherited.Snapshot.TaxPct, inherited.Snapshot.CommissionPct,
            inherited.Snapshot.ExpensesPct, inherited.Snapshot.MinMarginPct, inherited.RuleName);
        return new CostSheetView(
            item.Id, item.Code, item.Name, item.UnitCode, item.Type, sheet is not null, sheet?.Id, sheet?.Revision, sheet?.UpdatedAt, sheet?.Version,
            own.CostBasis, own.Pct, own.TaxPct, own.CommissionPct, own.ExpensesPct, own.MinMarginPct, own.MinPrice, inheritedView, effective, views,
            evals.Count(e => e.Total is null), result, own.UseStandardBom,
            standard is null ? null : new CostSheetStandardBom(standard.StandardBomId, standard.Revision, standard.ReleasedAt, standard.Components.Count));
    }

    private (PricingPolicySnapshot Snapshot, string? RuleName) Inherited(Guid itemId) => (evaluator.InheritedOf(itemId), evaluator.RuleNameOf(itemId));

    /// <summary>
    /// Estrutura padrão liberada vigente do item (ENG-03): do produto acabado e, desde a CFG-05b (A-3), também do item fabricado de outro tipo (conjunto);
    /// nula sem estrutura liberada. Quem tem estrutura liberada passou pela regra da Engenharia, então o tipo não é conferido de novo aqui.
    /// </summary>
    private async Task<ReleasedStandardBom?> StandardAsync(ItemSummary item, CancellationToken ct) =>
        item.Type != ItemType.Service && (await evaluator.StandardOfAsync([item.Id], ct)).TryGetValue(item.Id, out var standard) ? standard : null;

    /// <summary>Exceções do item (CA 8): as regras da política valem sobre os valores efetivos; mínimo fixo de R$ 0,00 em diante, 2 casas.</summary>
    private static Error? Overrides(CostSheetInput input, PricingPolicySnapshot inherited, PricingPolicy policy)
    {
        if (input.CostBasis is { } basis && !Enum.IsDefined(basis))
        {
            return PricingPolicyService.Field("costBasis", "Escolha uma das opções.");
        }

        if (input.MinPrice is { } min && (min < 0m || min > CostSheetRules.MaxMinPrice || decimal.Round(min, 2) != min))
        {
            return PricingPolicyService.Field("minPrice", "Informe um preço mínimo de R$ 0,00 em diante, com até 2 casas.");
        }

        var effective = CostSheetRules.Over(inherited, input.CostBasis, input.Pct, input.TaxPct, input.CommissionPct, input.ExpensesPct, input.MinMarginPct);
        return PricingRules.Validate(effective, policy.CostAlertPct) is { } bad ? PricingPolicyService.Field(bad.Field == "defaultPct" ? "pct" : bad.Field, bad.Message) : null;
    }

    /// <summary>Linha conferida (CA 4 e 11), como no orçamento: item ativo do estoque (o próprio item vale mesmo inativo), cargo e centro ativos, instalador com o papel.</summary>
    private async Task<Result<CostLineData>> LineAsync(int i, Guid rootId, CostSheetLineInput line, IReadOnlyDictionary<Guid, ItemSummary> referenced, CancellationToken ct)
    {
        var field = $"lines[{i}]";
        if (!Enum.IsDefined(line.CostType))
        {
            return PricingPolicyService.Field(field + ".costType", "Escolha a natureza do custo.");
        }

        var description = string.IsNullOrWhiteSpace(line.Description) ? null : line.Description.Trim();
        if (description is { Length: > 200 })
        {
            return PricingPolicyService.Field(field + ".description", "Escreva a descrição com até 200 caracteres.");
        }

        if (line.UnitCost is { } unit && (unit < 0m || unit > CostSheetRules.MaxUnitCost || decimal.Round(unit, 6) != unit))
        {
            return PricingPolicyService.Field(field + ".unitCost", "Informe um custo de R$ 0,00 em diante, com até 6 casas.");
        }

        if (!CostSheetRules.IsValueLine(line.CostType) && (line.Quantity <= 0m || line.Quantity > CostSheetRules.MaxQuantity || decimal.Round(line.Quantity, 4) != line.Quantity))
        {
            return PricingPolicyService.Field(field + ".quantity", line.CostType == CostType.Labor ? "Informe as horas, com até 4 casas." : "Informe a quantidade, com até 4 casas.");
        }

        switch (line.CostType)
        {
            case CostType.Material:
                if (line.ItemId is not { } material || referenced.GetValueOrDefault(material) is not { IsDeleted: false } found || (!found.IsActive && material != rootId))
                {
                    return PricingPolicyService.Field(field + ".itemId", "Escolha um item ativo do estoque.");
                }

                return new CostLineData(CostType.Material, description, material, null, null, null, line.Quantity, line.UnitCost);
            case CostType.Labor:
                var positionId = line.PositionId;
                if (positionId is null && line.WorkCenterId is { } center)
                {
                    var candidates = (await positions.ActiveAsync(ct)).Where(p => p.DefaultWorkCenterId == center).ToList();
                    positionId = candidates.Count == 1 ? candidates[0].Id : null;
                }

                if (positionId is not { } position || First(await positions.FindAsync([position], ct)) is not { IsActive: true })
                {
                    return PricingPolicyService.Field(field + ".positionId", "Escolha um cargo ativo.");
                }

                if (line.WorkCenterId is { } wc && First(await workCenters.FindAsync([wc], ct)) is not { IsActive: true })
                {
                    return PricingPolicyService.Field(field + ".workCenterId", "Escolha um centro de trabalho ativo.");
                }

                return new CostLineData(CostType.Labor, description, null, line.WorkCenterId, position, null, line.Quantity, line.UnitCost);
            default:
                if (line.CostType == CostType.Other && description is null)
                {
                    return PricingPolicyService.Field(field + ".description", "Descreva o custo.");
                }

                if (line.UnitCost is null)
                {
                    return PricingPolicyService.Field(field + ".unitCost", "Informe o valor.");
                }

                var party = line.CostType == CostType.Installation ? line.PartyId : null;
                if (party is { } installer && !await parties.HasRoleAsync(installer, PartyRoleKind.Installer, ct))
                {
                    return PricingPolicyService.Field(field + ".partyId", "Escolha um terceiro com o papel Instalador.");
                }

                return new CostLineData(line.CostType, description, null, null, null, party, 1m, line.UnitCost);
        }
    }

    /// <summary>Linha da prévia, sem conferir as referências (a linha incompleta só fica sem custo).</summary>
    private static CostLineData Data(CostSheetLineInput l) => CostSheetRules.IsValueLine(l.CostType)
        ? new CostLineData(l.CostType, l.Description, null, null, null, l.CostType == CostType.Installation ? l.PartyId : null, 1m, l.UnitCost)
        : new CostLineData(l.CostType, l.Description, l.CostType == CostType.Material ? l.ItemId : null, l.CostType == CostType.Labor ? l.WorkCenterId : null,
            l.CostType == CostType.Labor ? l.PositionId : null, null, l.Quantity, l.UnitCost);

    /// <summary>Data do custo fixado (CA 5): mantém a de antes quando a mesma linha já tinha o mesmo custo fixado; senão, agora.</summary>
    private static DateTimeOffset? FixedAt(CostLineData line, IReadOnlyList<CostSheetLine> previous, DateTimeOffset now)
    {
        if (CostSheetRules.IsValueLine(line.CostType) || line.UnitCost is not { } unit)
        {
            return null;
        }

        return previous.FirstOrDefault(p => p.CostType == line.CostType && p.ItemId == line.ItemId && p.PositionId == line.PositionId && p.UnitCost == unit)?.UnitCostFixedAt ?? now;
    }

    private static CostSheetKind KindOf(ItemType type) => type switch
    {
        ItemType.Service => CostSheetKind.Service,
        ItemType.Finished => CostSheetKind.Finished,
        _ => CostSheetKind.OwnItem,
    };

    private static T? First<T>(IReadOnlyList<T> list)
        where T : class => list.Count > 0 ? list[0] : null;
}
