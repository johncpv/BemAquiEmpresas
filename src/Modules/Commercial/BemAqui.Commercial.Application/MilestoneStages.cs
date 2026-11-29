using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Etapa de referência de um marco "ao concluir a etapa" (EXE-05a CA 2): letra, nome, papel e, no projeto, a data da conclusão.</summary>
public sealed record MilestoneStageOption(string Code, string Name, StageRole Role, DateOnly? CompletedOn = null);

/// <summary>
/// Etapas de referência do marco por etapa (EXE-05a CA 2): no orçamento, as do modelo sugerido para os itens (a mesma regra da aprovação,
/// item → segmento → padrão do tenant); no contrato e no aditivo, as do projeto. Só as de Execução servem de gatilho.
/// </summary>
public sealed class MilestoneStages(ICommercialDb db, IStageTemplates templates, TenantContextHolder tenant)
{
    /// <summary>Etapas do modelo que a aprovação copiaria hoje para o orçamento (vazio sem o recurso ou sem modelo).</summary>
    public async Task<IReadOnlyList<MilestoneStageOption>> ForQuoteAsync(Guid quoteId, CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved?.HasFeature(BusinessProfileCatalog.ServiceExecutionFeature) != true)
        {
            return [];
        }

        return Options((await TemplateForQuoteAsync(quoteId, cancellationToken)).Template);
    }

    /// <summary>
    /// Modelo do orçamento (EXE-05b CA 1): o escolhido (<c>quotes.stage_template_id</c>) enquanto existir; senão, o sugerido pelos itens. <c>Chosen</c> diz
    /// qual dos dois.
    /// </summary>
    public async Task<(StageTemplateInfo? Template, bool Chosen)> TemplateForQuoteAsync(Guid quoteId, CancellationToken cancellationToken = default)
    {
        var chosenId = await db.Quotes.AsNoTracking().Where(q => q.Id == quoteId).Select(q => q.StageTemplateId).FirstOrDefaultAsync(cancellationToken);
        if (chosenId is { } id && await templates.GetAsync(id, cancellationToken) is { } chosen)
        {
            return (chosen, true);
        }

        return (await SuggestedForQuoteAsync(quoteId, cancellationToken), false);
    }

    /// <summary>
    /// Modelo sugerido pelos itens agora (item → segmento → padrão do tenant), sem as linhas de plano de assinatura (REC-01a: o plano não vai para o
    /// projeto, a mesma regra da aprovação).
    /// </summary>
    public async Task<StageTemplateInfo?> SuggestedForQuoteAsync(Guid quoteId, CancellationToken cancellationToken = default)
    {
        var items = (await db.QuoteItems.AsNoTracking()
            .Where(i => i.QuoteId == quoteId && i.ItemId != null && !db.QuoteSubscriptions.Any(s => s.QuoteItemId == i.Id)).OrderBy(i => i.Sequence).Select(i => i.ItemId!.Value)
            .ToListAsync(cancellationToken)).Distinct().ToList();
        return await templates.SuggestAsync(items, ProjectStageService.SegmentOf(tenant), cancellationToken);
    }

    /// <summary>Etapas de referência de um modelo (vazio sem modelo).</summary>
    public static IReadOnlyList<MilestoneStageOption> Options(StageTemplateInfo? template) =>
        template?.Steps.Select(s => new MilestoneStageOption(s.Code, s.Name, s.Role)).ToList() ?? [];

    /// <summary>Etapas do projeto do contrato, na ordem (vazio sem projeto ou sem etapas).</summary>
    public async Task<IReadOnlyList<MilestoneStageOption>> ForContractAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        var projectId = await db.Projects.AsNoTracking().Where(p => p.ContractId == contractId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(cancellationToken);
        return projectId is { } id ? await ForProjectAsync(id, cancellationToken) : [];
    }

    public async Task<IReadOnlyList<MilestoneStageOption>> ForProjectAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        await db.ProjectServiceStages.AsNoTracking().Where(s => s.ProjectId == projectId).OrderBy(s => s.Sequence)
            .Select(s => new MilestoneStageOption(s.Code, s.Name, s.Role, s.Status == ProjectStageStatus.Done ? s.CompletedOn : null)).ToListAsync(cancellationToken);

    /// <summary>Letras das etapas de Execução (as únicas que servem de gatilho; Entrega e Aceite têm gatilhos próprios).</summary>
    public static IReadOnlyCollection<string> Execution(IEnumerable<MilestoneStageOption> stages) =>
        stages.Where(s => s.Role == StageRole.Execution).Select(s => s.Code).ToHashSet(StringComparer.Ordinal);

    /// <summary>Nome da etapa pela letra, para os rótulos ("Ao concluir a etapa X — Nome").</summary>
    public static string? NameOf(IEnumerable<MilestoneStageOption> stages, string? code) =>
        code is null ? null : stages.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.Ordinal))?.Name;

    /// <summary>Letra só no gatilho <c>StageCompleted</c> (a coluna tem CHECK); em maiúscula e sem espaço.</summary>
    public static string? Normalize(MilestoneTrigger trigger, TriggerEvent? triggerEvent, string? stageCode) =>
        trigger == MilestoneTrigger.Event && triggerEvent == TriggerEvent.StageCompleted && !string.IsNullOrWhiteSpace(stageCode) ? stageCode.Trim().ToUpperInvariant() : null;
}

/// <summary>
/// Marcos do contrato que apontam para as etapas (EXE-05a CA 11): os do contrato e os dos aditivos aprovados ou aguardando aprovação com gatilho
/// <c>StageCompleted</c> nas letras pedidas. Serve à edição das etapas antes de começar (409 <c>stage_has_milestones</c>) e à exigência de
/// <c>projects.approve</c> ao concluir a etapa com marco (EXE-03b).
/// </summary>
public sealed class ContractStageMilestoneGuard(ICommercialDb db) : IStageMilestoneGuard
{
    public async Task<IReadOnlyList<string>> MilestonesForAsync(Guid projectId, IReadOnlyCollection<string> stageCodes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stageCodes);
        if (stageCodes.Count == 0)
        {
            return [];
        }

        var contractId = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => (Guid?)p.ContractId).FirstOrDefaultAsync(cancellationToken);
        if (contractId is null)
        {
            return [];
        }

        var codes = stageCodes.ToList();
        var own = await db.ContractMilestones.AsNoTracking()
            .Where(m => m.ContractId == contractId && m.TriggerEvent == TriggerEvent.StageCompleted && m.TriggerStageCode != null && codes.Contains(m.TriggerStageCode))
            .OrderBy(m => m.Sequence).Select(m => new { m.Description, m.TriggerStageCode }).ToListAsync(cancellationToken);
        var amended = await (from m in db.ContractAmendmentMilestones.AsNoTracking()
                             join a in db.ContractAmendments.AsNoTracking() on m.AmendmentId equals a.Id
                             where a.ContractId == contractId && (a.Status == AmendmentStatus.Approved || a.Status == AmendmentStatus.PendingApproval)
                                   && m.TriggerEvent == TriggerEvent.StageCompleted && m.TriggerStageCode != null && codes.Contains(m.TriggerStageCode)
                             orderby a.Number, m.Sequence
                             select new { a.Number, m.Description, m.TriggerStageCode }).ToListAsync(cancellationToken);
        return own.Select(m => $"{m.Description} (etapa {m.TriggerStageCode})")
            .Concat(amended.Select(m => $"Aditivo {m.Number} — {m.Description} (etapa {m.TriggerStageCode})")).ToList();
    }
}
