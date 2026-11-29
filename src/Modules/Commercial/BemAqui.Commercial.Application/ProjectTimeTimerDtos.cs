using System.Text.Json.Serialization;
using BemAqui.Commercial.Domain;

namespace BemAqui.Commercial.Application;

/// <summary>"Iniciar cronômetro" (EXE-04b CA 1): o projeto e a etapa; o funcionário é sempre o ligado ao usuário e o início é o relógio do servidor.</summary>
public sealed record TimerStartInput(Guid ProjectId, Guid StageId);

/// <summary>
/// <c>GET /me/timer</c> (CA 4): o cronômetro aberto do funcionário ligado ao usuário (ou nada), o aviso de vínculo e o relógio do servidor, para a barra
/// mostrar o estado do servidor em todas as abas e aparelhos.
/// </summary>
public sealed record MyTimerView(TimerView? Timer, string? LinkWarning, DateTimeOffset ServerNow);

/// <summary>
/// Cronômetro aberto: <c>ElapsedSeconds</c> pelo relógio do servidor; <c>Stale</c> e <c>Warning</c> ("Cronômetro aberto há {n} h. Pare ou corrija.")
/// depois de 12 h (CA 4).
/// </summary>
public sealed record TimerView(
    Guid Id,
    Guid ProjectId,
    string ProjectNumber,
    string ProjectName,
    Guid StageId,
    string StageCode,
    string StageName,
    DateTimeOffset StartedAt,
    DateOnly WorkDate,
    long ElapsedSeconds,
    bool Stale,
    string? Warning);

/// <summary>Resultado de "Parar" (CA 1 e 2): gravado (com o lançamento e os minutos) ou descartado, com a mensagem para a tela.</summary>
public sealed record TimerStopView(TimerStopOutcome Outcome, string? Message, Guid ProjectId, Guid? EntryId, int? Minutes);

/// <summary>Cronômetro aberto de alguém no projeto (aba Horas, só com <c>projects.edit</c>, que pode parar, CA 5).</summary>
public sealed record OpenTimerView(Guid Id, string EmployeeName, string StageCode, DateTimeOffset StartedAt, long ElapsedSeconds);

/// <summary>Projeto e etapa que aceitam horas, para "Lançar horas" e "Iniciar cronômetro" em Minhas horas (CA 6).</summary>
public sealed record TimeTarget(Guid ProjectId, string ProjectNumber, string ProjectName, Guid StageId, string StageCode, string StageName);

/// <summary>
/// Minhas horas (CA 6): a semana de segunda a domingo com os lançamentos do funcionário ligado ao usuário por dia, o total, as sugestões (últimos
/// projetos e etapas usados que ainda aceitam horas) e as etapas que aceitam horas. Valores em reais só com <c>projects.view_cost</c>.
/// </summary>
public sealed record MyWeekView(
    DateOnly WeekStart,
    DateOnly WeekEnd,
    DateOnly Today,
    int TotalMinutes,
    IReadOnlyList<MyDayView> Days,
    IReadOnlyList<TimeTarget> Suggestions,
    IReadOnlyList<TimeTarget> Targets,
    string? LinkWarning,
    int RetroactiveDays,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null);

public sealed record MyDayView(DateOnly Date, int Minutes, IReadOnlyList<MyTimeEntryView> Entries);

/// <summary>Um lançamento meu em Minhas horas; <c>Amount</c> só com <c>projects.view_cost</c>.</summary>
public sealed record MyTimeEntryView(
    Guid Id,
    Guid ProjectId,
    string ProjectNumber,
    string ProjectName,
    Guid StageId,
    string StageCode,
    string StageName,
    int Minutes,
    string? Description,
    TimeEntryOrigin Origin,
    bool CostMissing,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Amount = null);

/// <summary>Uma recomposição do custo do lançamento (CA 7), só com <c>projects.view_cost</c>.</summary>
public sealed record TimeEntryCostHistoryView(int Seq, decimal? PreviousHourlyCost, decimal HourlyCost, decimal PreviousAmount, decimal Amount, TimeEntryCostReason Reason, DateTimeOffset RecordedAt);
