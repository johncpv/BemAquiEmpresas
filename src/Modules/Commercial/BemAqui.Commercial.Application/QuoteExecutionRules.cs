using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

/// <summary>Linha de mão de obra montada pelas etapas (EXE-05b CA 5): horas por unidade do modelo e o custo-hora de hoje do cargo.</summary>
public sealed record LaborStepLine(string Code, string Name, Guid PositionId, decimal HoursPerUnit, decimal HourlyCost);

/// <summary>Cargo para a mão de obra pelas etapas: nome, se está ativo e o custo-hora de hoje (nulo ou zero = sem custo-hora).</summary>
public sealed record LaborPosition(string Name, bool IsActive, decimal? HourlyCost);

/// <summary>Regras puras do orçamento que sugere a execução (EXE-05b): motivo do tipo, marcos sugeridos, marcos afetados e mão de obra pelas etapas.</summary>
public static class QuoteExecutionRules
{
    /// <summary>Marco do orçamento com o gatilho e a letra, para achar os afetados por uma troca de modelo.</summary>
    public sealed record BoundMilestone(Guid Id, int Sequence, string Description, TriggerEvent? TriggerEvent, string? StageCode);

    public const int DescriptionMax = 120;

    /// <summary>Motivo do tipo calculado (CA 1), para "O tipo mudou para {tipo} porque {motivo}." (o tipo segue a <see cref="ExecutionKindRule"/>).</summary>
    public static string KindReason(bool released, IReadOnlyList<(QuoteItemKind Kind, string Description)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (!released)
        {
            return "a empresa não tem o perfil Serviços";
        }

        if (items.Count == 0)
        {
            return "o orçamento ainda não tem itens";
        }

        var other = items.FirstOrDefault(i => i.Kind != QuoteItemKind.Service);
        return other.Description is null ? "todos os itens são serviço" : $"o item \"{other.Description}\" não é serviço";
    }

    /// <summary>
    /// Marcos sugeridos do modelo (CA 2) no formato do editor: cada um vira um marco por evento, com a descrição pronta ("Ao concluir Kickoff"). A soma é a
    /// do modelo (a EXE-02 exige 100%).
    /// </summary>
    public static IReadOnlyList<QuoteMilestoneInput> Milestones(StageTemplateInfo template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.SuggestedMilestones.Select(m =>
        {
            var (description, trigger) = m.Trigger switch
            {
                SuggestedMilestoneTrigger.StageCompleted => ("Ao concluir " + (template.Steps.FirstOrDefault(s => s.Code == m.StageCode)?.Name ?? "a etapa " + m.StageCode), TriggerEvent.StageCompleted),
                SuggestedMilestoneTrigger.Delivered => ("Na entrega", TriggerEvent.Delivered),
                SuggestedMilestoneTrigger.TechnicalAcceptance => ("No aceite do cliente", TriggerEvent.TechnicalAcceptance),
                _ => ("Na assinatura", TriggerEvent.Signature),
            };
            return new QuoteMilestoneInput(Clip(description), m.Percent, MilestoneTrigger.Event, trigger, null, m.DaysAfterEvent,
                trigger == TriggerEvent.StageCompleted ? m.StageCode : null);
        }).ToList();
    }

    /// <summary>Marcos "ao concluir a etapa" cuja letra não é etapa de Execução do modelo (CA 3 e 4), na ordem.</summary>
    public static IReadOnlyList<BoundMilestone> Affected(IEnumerable<BoundMilestone> milestones, IReadOnlyCollection<string> execution)
    {
        ArgumentNullException.ThrowIfNull(milestones);
        ArgumentNullException.ThrowIfNull(execution);
        return milestones.Where(m => m.TriggerEvent == TriggerEvent.StageCompleted && m.StageCode is not null && !execution.Contains(m.StageCode)).OrderBy(m => m.Sequence).ToList();
    }

    /// <summary>
    /// Mão de obra pelas etapas (CA 5 e 6): uma linha por etapa com horas (horas por unidade; a quantidade do item multiplica, como toda a composição) e o
    /// custo-hora de hoje do cargo. Etapa sem horas fica de fora. Etapa com horas sem cargo, cargo inativo ou sem custo-hora trava tudo, com o motivo.
    /// </summary>
    public static (IReadOnlyList<LaborStepLine> Lines, IReadOnlyList<QuoteLaborBlocker> Blockers) Labor(
        Guid templateId, IReadOnlyList<StageTemplateStepInfo> steps, IReadOnlyDictionary<Guid, LaborPosition> positions)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(positions);
        var lines = new List<LaborStepLine>();
        var blockers = new List<QuoteLaborBlocker>();
        foreach (var step in steps.Where(s => s.StandardHoursPerUnit > 0))
        {
            if (step.PositionId is not { } positionId)
            {
                blockers.Add(new($"A etapa {step.Code} não tem cargo. Defina no modelo.", step.Code, templateId, null));
                continue;
            }

            if (positions.GetValueOrDefault(positionId) is not { IsActive: true } position)
            {
                blockers.Add(new($"O cargo da etapa {step.Code} está inativo. Defina outro no modelo.", step.Code, templateId, null));
                continue;
            }

            if (position.HourlyCost is not > 0)
            {
                if (blockers.All(b => b.PositionId != positionId))
                {
                    blockers.Add(new($"O cargo {position.Name} não tem custo-hora.", step.Code, null, positionId));
                }

                continue;
            }

            lines.Add(new LaborStepLine(step.Code, step.Name, positionId, step.StandardHoursPerUnit, position.HourlyCost.Value));
        }

        return (lines, blockers);
    }

    /// <summary>Descrição da linha de mão de obra (até 200 caracteres).</summary>
    public static string LaborDescription(LaborStepLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var text = $"Etapa {line.Code} — {line.Name}";
        return text.Length > 200 ? text[..200] : text;
    }

    private static string Clip(string text) => text.Length > DescriptionMax ? text[..DescriptionMax] : text;
}
