using System.Text.Json.Serialization;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;

namespace BemAqui.Commercial.Application;

/// <summary>Etapa do modelo no bloco "Como será executado" (EXE-05b CA 1): horas por unidade e o cargo sugerido, sem custo.</summary>
public sealed record QuoteExecutionStep(string Code, string Name, StageRole Role, decimal StandardHoursPerUnit, Guid? PositionId, string? PositionName);

/// <summary>Modelo de etapas do orçamento (EXE-05b CA 1 e 2): as etapas e os marcos sugeridos já no formato do editor de marcos.</summary>
public sealed record QuoteExecutionTemplate(
    Guid Id, string Name, int Revision, bool IsActive, IReadOnlyList<QuoteExecutionStep> Steps, IReadOnlyList<QuoteMilestoneInput> SuggestedMilestones);

/// <summary>Motivo do "Preencher mão de obra pelas etapas" desabilitado (EXE-05b CA 6): a etapa sem cargo ou o cargo sem custo-hora, com o link.</summary>
public sealed record QuoteLaborBlocker(string Message, string? StageCode, Guid? TemplateId, Guid? PositionId);

/// <summary>
/// Bloco "Como será executado" (EXE-05b CA 1): o tipo calculado pelos itens (nunca gravado) e o motivo; no serviço, o modelo em uso (o escolhido, ou o
/// sugerido enquanto nada foi escolhido), o sugerido pelos itens agora, os modelos ativos para "Trocar modelo" e, para quem vê custo, os motivos que
/// travam "Preencher mão de obra pelas etapas" (nulo sem <c>quotes.view_cost</c>). <c>RevisionChanged</c>: o modelo escolhido mudou depois da escolha.
/// </summary>
public sealed record QuoteExecutionView(
    bool Released, ExecutionKind Kind, string KindReason, bool HasProject, QuoteExecutionTemplate? Template, bool Chosen, bool RevisionChanged,
    StageTemplateOption? Suggested, IReadOnlyList<StageTemplateOption> Templates, IReadOnlyList<QuoteLaborBlocker>? LaborBlockers, uint Version);

/// <summary>Marco "ao concluir a etapa" que aponta para letra que o modelo novo não tem (EXE-05b CA 3).</summary>
public sealed record QuoteAffectedMilestone(Guid Id, int Sequence, string Description, decimal Percent, string StageCode, string? StageName);

/// <summary>
/// Prévia da troca do modelo (EXE-05b CA 3): o modelo novo, os marcos afetados (cada um pede uma escolha) e os planos de assinatura que começam numa
/// etapa que some (esses travam a troca: mude o início do plano antes).
/// </summary>
public sealed record QuoteTemplateChangePreview(QuoteExecutionTemplate Template, IReadOnlyList<QuoteAffectedMilestone> Affected, IReadOnlyList<string> BlockedPlans);

/// <summary>Escolha explícita para um marco afetado (EXE-05b CA 3): outra etapa do modelo novo, entrega, aceite do cliente, data ou remover.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MilestoneRemapAction>))]
public enum MilestoneRemapAction
{
    Stage,
    Delivered,
    TechnicalAcceptance,
    Date,
    Remove,
}

public sealed record QuoteMilestoneRemap(Guid MilestoneId, MilestoneRemapAction Action, string? StageCode, DateOnly? DueDate);

/// <summary>Troca do modelo (EXE-05b CA 3): um <see cref="QuoteMilestoneRemap"/> por marco afetado; sem escolha para algum, 422.</summary>
public sealed record QuoteTemplateChangeInput(Guid TemplateId, IReadOnlyList<QuoteMilestoneRemap>? Choices, uint Version);

/// <summary>"Preencher mão de obra pelas etapas" (EXE-05b CA 5): <c>Replace</c> confirma a troca das linhas de mão de obra que o item já tem.</summary>
public sealed record QuoteLaborFromStagesInput(bool Replace, uint Version);
