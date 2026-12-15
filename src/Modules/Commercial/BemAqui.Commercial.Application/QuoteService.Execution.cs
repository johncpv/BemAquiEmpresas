using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Orçamento que sugere a execução (EXE-05b): bloco "Como será executado" (tipo calculado e modelo de etapas), troca do modelo com escolha explícita por
/// marco afetado (com auditoria) e "Preencher mão de obra pelas etapas". Os marcos sugeridos vão para o editor e só gravam pelo "Salvar condições".
/// </summary>
public sealed partial class QuoteService
{
    private bool ServiceReleased => tenant.Resolved?.HasFeature(BusinessProfileCatalog.ServiceExecutionFeature) == true;

    /// <summary>Bloco "Como será executado" (CA 1, 2 e 6).</summary>
    public async Task<Result<QuoteExecutionView>> ExecutionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        return quote is null ? NotFound() : await ExecutionViewAsync(quote, cancellationToken);
    }

    /// <summary>Prévia da troca do modelo (CA 3): os marcos afetados e os planos que travam a troca. Nada é gravado.</summary>
    public async Task<Result<QuoteTemplateChangePreview>> TemplateChangePreviewAsync(Guid id, Guid templateId, CancellationToken cancellationToken = default)
    {
        if (!await db.Quotes.AnyAsync(x => x.Id == id, cancellationToken))
        {
            return NotFound();
        }

        if (!ServiceReleased)
        {
            return NotReleased();
        }

        if (await stageTemplates.GetAsync(templateId, cancellationToken) is not { IsActive: true, Steps.Count: > 0 } template)
        {
            return Invalid("templateId", "Escolha um modelo de etapas ativo e com etapas.");
        }

        var (affected, plans) = await AffectedAsync(id, template, cancellationToken);
        // O nome da etapa que some vem do modelo em uso hoje.
        var current = MilestoneStages.Options((await milestoneStages.TemplateForQuoteAsync(id, cancellationToken)).Template);
        return new QuoteTemplateChangePreview(await TemplateViewAsync(template, cancellationToken),
            affected.Select(m => new QuoteAffectedMilestone(m.Id, m.Sequence, m.Description, m.Percent, m.TriggerStageCode!, MilestoneStages.NameOf(current, m.TriggerStageCode))).ToList(), plans);
    }

    /// <summary>
    /// Trocar o modelo (CA 1 e 3): exige uma escolha explícita por marco afetado (outra etapa do modelo novo, entrega, aceite do cliente, data ou remover);
    /// sem escolha, 422 <c>milestone_remap_required</c> com a lista. Plano de assinatura que começa numa etapa que some trava a troca. A escolha vai para a
    /// auditoria do orçamento (origem com o modelo e cada escolha).
    /// </summary>
    public async Task<Result<QuoteExecutionView>> ChangeTemplateAsync(Guid id, QuoteTemplateChangeInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        if (!ServiceReleased)
        {
            return NotReleased();
        }

        if ((await KindAsync(id, cancellationToken)).Kind != ExecutionKind.Service)
        {
            return NotService();
        }

        if (await stageTemplates.GetAsync(input.TemplateId, cancellationToken) is not { IsActive: true, Steps.Count: > 0 } template)
        {
            return Invalid("templateId", "Escolha um modelo de etapas ativo e com etapas.");
        }

        var (affected, plans) = await AffectedAsync(id, template, cancellationToken, track: true);
        if (plans.Count > 0)
        {
            var text = "Antes de trocar o modelo, mude o início destes planos de assinatura, que começam numa etapa que o modelo novo não tem: " + string.Join("; ", plans) + ".";
            return Error.Validation("subscription_stage_missing", text, new Dictionary<string, string[]> { ["templateId"] = [text] });
        }

        var choices = input.Choices ?? [];
        var missing = affected.Where(a => choices.All(c => c.MilestoneId != a.Id)).ToList();
        if (missing.Count > 0)
        {
            var list = missing.Select(m => $"{m.Description} (etapa {m.TriggerStageCode})").ToArray();
            var text = $"Escolha o que fazer com {(missing.Count == 1 ? "o marco" : $"os {missing.Count} marcos")} da etapa que o modelo novo não tem: {string.Join("; ", list)}.";
            return Error.Validation("milestone_remap_required", text, new Dictionary<string, string[]> { ["choices"] = list }) with
            {
                Data = new Dictionary<string, object?> { ["tab"] = "condicoes", ["affected"] = list },
            };
        }

        var execution = MilestoneStages.Execution(MilestoneStages.Options(template));
        var today = BusinessTime.Today(clock);
        var notes = new List<string>();
        var choiceList = choices.ToList();
        foreach (var milestone in affected)
        {
            var index = choiceList.FindIndex(c => c.MilestoneId == milestone.Id);
            if (Remap(milestone, choiceList[index], execution, today, $"choices[{index}]") is { } invalid)
            {
                return invalid;
            }

            notes.Add($"{milestone.Description}: {RemapText(choiceList[index], template)}");
            if (choiceList[index].Action == MilestoneRemapAction.Remove)
            {
                db.QuoteMilestones.Remove(milestone);
            }
        }

        // Os marcos rastreados (os afetados já estão no contexto): renumera e refaz os valores pelos percentuais que ficaram.
        var kept = (await db.QuoteMilestones.Where(m => m.QuoteId == id).ToListAsync(cancellationToken))
            .Where(t => db.Entry(t).State != EntityState.Deleted).OrderBy(t => t.Sequence).ToList();
        var amounts = PercentSplit.Amounts(quote.TotalPrice, kept.Select(m => m.Percent).ToList());
        for (var i = 0; i < kept.Count; i++)
        {
            kept[i].Sequence = i + 1;
            kept[i].Amount = amounts[i];
        }

        quote.StageTemplateId = template.Id;
        quote.StageTemplateRevision = template.Revision;
        var label = $"Modelo de etapas: {template.Name} (revisão {template.Revision})" + (notes.Count > 0 ? ". " + string.Join("; ", notes) : string.Empty);
        auditOrigin.Label = label.Length > 300 ? label[..300] : label;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "O orçamento mudou desde que você abriu. Recarregue.");
        }
        finally
        {
            auditOrigin.Label = null;
        }

        var saved = await db.Quotes.AsNoTracking().FirstAsync(x => x.Id == id, cancellationToken);
        return await ExecutionViewAsync(saved, cancellationToken);
    }

    /// <summary>
    /// "Preencher mão de obra pelas etapas" (CA 5 e 6): uma linha <c>Labor</c> por etapa do modelo do orçamento, com o cargo da etapa, as horas por unidade e
    /// o custo-hora de hoje do cargo. As outras linhas do item ficam; as de mão de obra só são trocadas com <c>Replace</c> (409 <c>labor_exists</c>).
    /// </summary>
    public async Task<Result<QuoteCostDetail>> LaborFromStagesAsync(Guid id, Guid itemId, QuoteLaborFromStagesInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!await CanViewCostAsync(cancellationToken))
        {
            return NoCostAccess();
        }

        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        if (!ServiceReleased)
        {
            return NotReleased();
        }

        var item = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
        if (item is null)
        {
            return Error.NotFound("quote_item_not_found", "Item não encontrado neste orçamento.");
        }

        if (item.Kind != QuoteItemKind.Service || await db.QuoteSubscriptions.AnyAsync(s => s.QuoteItemId == item.Id, cancellationToken))
        {
            return Invalid("itemId", "A mão de obra pelas etapas é do item de serviço que vira projeto (plano de assinatura não tem etapas).");
        }

        if ((await KindAsync(id, cancellationToken)).Kind != ExecutionKind.Service)
        {
            return NotService();
        }

        if ((await milestoneStages.TemplateForQuoteAsync(id, cancellationToken)).Template is not { } template)
        {
            return Error.Validation("no_stage_template", "Nenhum modelo de etapas. Crie um modelo ou escolha um em \"Como será executado\".");
        }

        var (lines, blockers) = QuoteExecutionRules.Labor(template.Id, template.Steps, await LaborPositionsAsync(template, cancellationToken));
        if (blockers.Count > 0)
        {
            var messages = blockers.Select(b => b.Message).ToArray();
            return Error.Validation("labor_blocked", string.Join(" ", messages), new Dictionary<string, string[]> { ["template"] = messages });
        }

        if (lines.Count == 0)
        {
            return Error.Validation("labor_blocked", "As etapas do modelo não têm horas por unidade. Defina no modelo.");
        }

        var previous = await db.QuoteItemCosts.Where(c => c.QuoteItemId == item.Id).ToListAsync(cancellationToken);
        var labor = previous.Where(c => c.CostType == CostType.Labor).ToList();
        if (labor.Count > 0 && !input.Replace)
        {
            return Error.Conflict("labor_exists", "Substituir a mão de obra deste item?");
        }

        var built = lines.Select(l => Build(item.Id, new QuoteCostLineInput(CostType.Labor, QuoteExecutionRules.LaborDescription(l), null, null, l.PositionId, null, l.HoursPerUnit, null),
            QuoteExecutionRules.LaborDescription(l), l.HoursPerUnit, Math.Round(l.HourlyCost, 6, MidpointRounding.AwayFromZero))).ToList();
        db.QuoteItemCosts.RemoveRange(labor);
        db.QuoteItemCosts.AddRange(built);
        item.UnitCost = previous.Where(c => c.CostType != CostType.Labor).Sum(c => c.Total) + built.Sum(l => l.Total);
        if (!item.PriceOverridden && await SuggestAsync(quote, item, item.Pct, cancellationToken) is { } suggestError)
        {
            return suggestError;
        }

        // A mão de obra amarra o item às etapas: o modelo fica gravado (a troca depois passa pela escolha explícita).
        quote.StageTemplateId = template.Id;
        quote.StageTemplateRevision = template.Revision;
        await RecalculateAsync(quote, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await CostDetailAsync(quote, cancellationToken);
    }

    // ----- Apoio -----

    private async Task<QuoteExecutionView> ExecutionViewAsync(Quote quote, CancellationToken ct)
    {
        var (kind, reason, hasProject) = await KindAsync(quote.Id, ct);
        if (!ServiceReleased || kind != ExecutionKind.Service)
        {
            return new QuoteExecutionView(ServiceReleased, kind, reason, hasProject, null, false, false, null, [], null, quote.Version);
        }

        var (template, chosen) = await milestoneStages.TemplateForQuoteAsync(quote.Id, ct);
        var suggested = await milestoneStages.SuggestedForQuoteAsync(quote.Id, ct);
        IReadOnlyList<QuoteLaborBlocker>? blockers = null;
        if (template is not null && await CanViewCostAsync(ct))
        {
            var (lines, found) = QuoteExecutionRules.Labor(template.Id, template.Steps, await LaborPositionsAsync(template, ct));
            blockers = lines.Count == 0 && found.Count == 0 ? [new QuoteLaborBlocker("As etapas do modelo não têm horas por unidade. Defina no modelo.", null, template.Id, null)] : found;
        }

        var revisionChanged = chosen && quote.StageTemplateRevision is { } revision && template!.Revision != revision
            || quote.StageTemplateId is not null && !chosen;
        return new QuoteExecutionView(true, kind, reason, hasProject, template is null ? null : await TemplateViewAsync(template, ct), chosen, revisionChanged,
            suggested is null ? null : new StageTemplateOption(suggested.Id, suggested.Name, suggested.Segment, suggested.IsDefault),
            await stageTemplates.ActiveAsync(ct), blockers, quote.Version);
    }

    /// <summary>Tipo pela regra única sobre os itens que viram projeto (sem os planos de assinatura), o motivo e se haverá projeto.</summary>
    private async Task<(ExecutionKind Kind, string Reason, bool HasProject)> KindAsync(Guid quoteId, CancellationToken ct)
    {
        var lines = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId && !db.QuoteSubscriptions.Any(s => s.QuoteItemId == i.Id)).OrderBy(i => i.Sequence)
            .Select(i => new { i.Kind, i.Description }).ToListAsync(ct);
        var kinds = lines.Select(l => (l.Kind, l.Description)).ToList();
        return (ExecutionKindRule.For(ServiceReleased, lines.Select(l => l.Kind).ToList()), QuoteExecutionRules.KindReason(ServiceReleased, kinds), lines.Count > 0);
    }

    private async Task<QuoteExecutionTemplate> TemplateViewAsync(StageTemplateInfo template, CancellationToken ct)
    {
        var ids = template.Steps.Where(s => s.PositionId is not null).Select(s => s.PositionId!.Value).Distinct().ToList();
        var names = ids.Count == 0 ? new Dictionary<Guid, string>() : (await positions.FindAsync(ids, ct)).ToDictionary(p => p.Id, p => p.Name);
        return new QuoteExecutionTemplate(template.Id, template.Name, template.Revision, template.IsActive,
            template.Steps.Select(s => new QuoteExecutionStep(s.Code, s.Name, s.Role, s.StandardHoursPerUnit, s.PositionId, s.PositionId is { } p ? names.GetValueOrDefault(p) : null)).ToList(),
            QuoteExecutionRules.Milestones(template));
    }

    private async Task<Dictionary<Guid, LaborPosition>> LaborPositionsAsync(StageTemplateInfo template, CancellationToken ct)
    {
        var ids = template.Steps.Where(s => s.PositionId is not null).Select(s => s.PositionId!.Value).Distinct().ToList();
        var result = new Dictionary<Guid, LaborPosition>();
        if (ids.Count == 0)
        {
            return result;
        }

        foreach (var p in await positions.FindAsync(ids, ct))
        {
            result[p.Id] = new LaborPosition(p.Name, p.IsActive, await hourlyCost.ForPositionAsync(p.Id, ct));
        }

        return result;
    }

    /// <summary>
    /// Marcos do orçamento que apontam para letra que o modelo não tem (rastreados com <paramref name="track"/>, para a troca) e os planos de assinatura
    /// que começam numa etapa que some.
    /// </summary>
    private async Task<(List<QuoteMilestone> Milestones, List<string> Plans)> AffectedAsync(Guid quoteId, StageTemplateInfo template, CancellationToken ct, bool track = false)
    {
        var execution = MilestoneStages.Execution(MilestoneStages.Options(template));
        var query = db.QuoteMilestones.Where(m => m.QuoteId == quoteId);
        var milestones = await (track ? query : query.AsNoTracking()).OrderBy(m => m.Sequence).ToListAsync(ct);
        var affected = QuoteExecutionRules.Affected(milestones.Select(m => new QuoteExecutionRules.BoundMilestone(m.Id, m.Sequence, m.Description, m.TriggerEvent, m.TriggerStageCode)), execution)
            .Select(a => milestones.Single(m => m.Id == a.Id)).ToList();
        var plans = await (from s in db.QuoteSubscriptions.AsNoTracking()
                           join i in db.QuoteItems.AsNoTracking() on s.QuoteItemId equals i.Id
                           where s.QuoteId == quoteId && s.TriggerEvent == TriggerEvent.StageCompleted && s.TriggerStageCode != null
                           orderby i.Sequence
                           select new { i.Description, s.TriggerStageCode }).ToListAsync(ct);
        return (affected, plans.Where(p => !execution.Contains(p.TriggerStageCode!)).Select(p => $"{p.Description} (etapa {p.TriggerStageCode})").ToList());
    }

    /// <summary>Aplica a escolha ao marco afetado (rastreado); erro no campo da escolha quando ela não vale.</summary>
    private static Error? Remap(QuoteMilestone milestone, QuoteMilestoneRemap choice, IReadOnlyCollection<string> execution, DateOnly today, string field)
    {
        switch (choice.Action)
        {
            case MilestoneRemapAction.Stage:
                var code = choice.StageCode?.Trim().ToUpperInvariant();
                if (code is null || !execution.Contains(code))
                {
                    return Invalid(field + ".stageCode", "Escolha uma etapa de Execução do modelo novo.");
                }

                milestone.TriggerStageCode = code;
                return null;
            case MilestoneRemapAction.Delivered or MilestoneRemapAction.TechnicalAcceptance:
                milestone.TriggerEvent = choice.Action == MilestoneRemapAction.Delivered ? TriggerEvent.Delivered : TriggerEvent.TechnicalAcceptance;
                milestone.TriggerStageCode = null;
                return null;
            case MilestoneRemapAction.Date:
                if (choice.DueDate is not { } due || due < today)
                {
                    return Invalid(field + ".dueDate", "Informe a data, de hoje em diante.");
                }

                milestone.Trigger = MilestoneTrigger.Date;
                milestone.TriggerEvent = null;
                milestone.TriggerStageCode = null;
                milestone.DaysAfterEvent = null;
                milestone.DueDate = due;
                return null;
            case MilestoneRemapAction.Remove:
                return null;
            default:
                return Invalid(field + ".action", "Escolha o que fazer com o marco.");
        }
    }

    private static string RemapText(QuoteMilestoneRemap choice, StageTemplateInfo template) => choice.Action switch
    {
        MilestoneRemapAction.Stage => $"etapa {choice.StageCode?.Trim().ToUpperInvariant()} — {template.Steps.FirstOrDefault(s => s.Code == choice.StageCode?.Trim().ToUpperInvariant())?.Name}",
        MilestoneRemapAction.Delivered => "entrega",
        MilestoneRemapAction.TechnicalAcceptance => "aceite do cliente",
        MilestoneRemapAction.Date => $"data {choice.DueDate:dd/MM/yyyy}",
        _ => "removido",
    };

    private static Error NotReleased() => Error.Forbidden(Error.Codes.ModuleNotReleased, "Funcionalidade não liberada nessa versão do sistema.");

    private static Error NotService() =>
        Error.Conflict("not_a_service_quote", "O modelo de etapas é do orçamento de serviço (todos os itens de serviço). Na fabricação, as etapas vêm do roteiro da OS.");
}
