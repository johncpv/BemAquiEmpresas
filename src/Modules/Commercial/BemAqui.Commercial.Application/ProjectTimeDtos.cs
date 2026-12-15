using System.Text.Json.Serialization;
using BemAqui.Commercial.Domain;

namespace BemAqui.Commercial.Application;

/// <summary>
/// "Lançar horas" (EXE-04a CA 1 a 4): etapa, dia, duração em minutos e o que foi feito (opcional, até 500). <c>EmployeeId</c> só com
/// <c>projects.edit</c> para lançar por outro funcionário; sem ele, o funcionário ligado ao usuário. <c>Reason</c>: obrigatório em etapa concluída.
/// </summary>
public sealed record ProjectTimeEntryInput(Guid StageId, DateOnly WorkDate, int Minutes, string? Description = null, Guid? EmployeeId = null, string? Reason = null);

/// <summary>Corrigir (CA 5): dia, duração e descrição novos, a versão vista do lançamento e o motivo (obrigatório para quem corrige pela edição do projeto).</summary>
public sealed record ProjectTimeEntryUpdateInput(DateOnly WorkDate, int Minutes, uint Version, string? Description = null, string? Reason = null);

/// <summary>Excluir (CA 5): a versão vista do lançamento e o motivo (obrigatório para quem exclui pela edição do projeto).</summary>
public sealed record ProjectTimeEntryDeleteInput(uint Version, string? Reason = null);

/// <summary>
/// Aba Horas (CA 9): o total por etapa (previsto × lançado) para quem vê o projeto; por pessoa e todos os lançamentos só com <c>projects.edit</c> ou
/// <c>projects.view_cost</c>; os próprios lançamentos sempre; valores em reais só com <c>projects.view_cost</c> (campos ausentes no JSON para os
/// demais). Nunca o salário nem o custo-hora. <c>Frozen</c>: projeto encerrado ou cancelado, custos congelados (CA 7).
/// </summary>
public sealed record ProjectTimeView(
    Guid ProjectId,
    bool Frozen,
    bool CanLog,
    bool CanLogForOthers,
    string? LinkWarning,
    Guid? MyEmployeeId,
    int RetroactiveDays,
    bool ByPerson,
    decimal PlannedHours,
    decimal LoggedHours,
    IReadOnlyList<ProjectTimeStageView> Stages,
    IReadOnlyList<ProjectTimeEntryView> Entries,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ProjectTimePersonView>? People = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<TimeEmployeeOption>? Employees = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OpenTimerView>? OpenTimers = null);

/// <summary>Etapa na aba Horas: previsto, lançado e o percentual (barra âmbar acima de 90%, vermelha acima de 100%).</summary>
public sealed record ProjectTimeStageView(
    Guid Id,
    int Sequence,
    string Code,
    string Name,
    ProjectStageStatus Status,
    decimal PlannedHours,
    decimal LoggedHours,
    decimal? Percent,
    bool Current,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null);

/// <summary>Horas por pessoa (só com <c>projects.edit</c> ou <c>projects.view_cost</c>).</summary>
public sealed record ProjectTimePersonView(
    Guid EmployeeId,
    string Name,
    decimal Hours,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null);

/// <summary>Um lançamento: <c>CanChange</c> diz se quem vê corrige e exclui; <c>Amount</c> só com <c>projects.view_cost</c>.</summary>
public sealed record ProjectTimeEntryView(
    Guid Id,
    Guid StageId,
    string StageCode,
    Guid EmployeeId,
    string EmployeeName,
    DateOnly WorkDate,
    int Minutes,
    string? Description,
    TimeEntryOrigin Origin,
    string? RecordedByName,
    bool RecordedByOther,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CorrectedAt,
    string? CorrectionReason,
    bool Mine,
    bool CostMissing,
    bool CanChange,
    uint Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null);

/// <summary>Funcionário ativo para quem lança por outro (só com <c>projects.edit</c>).</summary>
public sealed record TimeEmployeeOption(Guid Id, string Name);
