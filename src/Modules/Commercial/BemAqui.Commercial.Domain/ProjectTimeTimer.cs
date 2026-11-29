using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>
/// Cronômetro aberto (<c>commercial.project_timers</c>, EXE-04b CA 1): um por funcionário (índice único), com o início pelo relógio do servidor, o dia
/// de trabalho (data de São Paulo do início) e o cargo do funcionário no início (o custo vem do cargo, nunca do salário). Ao parar, nasce o lançamento
/// <see cref="ProjectTimeEntry"/> com <c>origin = Timer</c>, <c>started_at</c> e <c>ended_at</c>, e esta linha sai (é estado de trabalho, sem
/// movimento). Fica numa tabela própria porque o lançamento exige de 1 minuto a 24 h (<c>ck_project_time_entries_minutes</c>) e a migration só acrescenta.
/// </summary>
public sealed class ProjectTimer : Entity
{
    public Guid EmployeeId { get; init; }

    public Guid ProjectId { get; init; }

    public Guid StageId { get; init; }

    /// <summary>Cargo do funcionário no início (snapshot, como no lançamento).</summary>
    public Guid? PositionId { get; init; }

    /// <summary>Usuário que iniciou (o próprio funcionário); vira o <c>recorded_by</c> do lançamento.</summary>
    public Guid? StartedBy { get; init; }

    /// <summary>Relógio do servidor; a duração nunca vem do navegador.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Data de São Paulo do início (CA 1): o lançamento cai nesse dia, mesmo passando da meia-noite.</summary>
    public DateOnly WorkDate { get; init; }
}

/// <summary>
/// Histórico do custo de um lançamento de horas (<c>commercial.time_entry_cost_history</c>, EXE-04b CA 7): só inserção, uma linha por recomposição, com
/// o custo-hora e o valor antes e depois e a versão (<c>seq</c>) da linha da razão. Lido só com <c>projects.view_cost</c>; fora da auditoria (o valor
/// revela o custo-hora).
/// </summary>
public sealed class TimeEntryCostHistory : Entity
{
    public Guid TimeEntryId { get; init; }

    public Guid ProjectId { get; init; }

    /// <summary>Versão da linha da razão gravada junto (<c>seq</c> n+1 com a diferença).</summary>
    public int Seq { get; init; }

    public decimal? PreviousHourlyCost { get; init; }

    public decimal HourlyCost { get; init; }

    public decimal PreviousAmount { get; init; }

    public decimal Amount { get; init; }

    public TimeEntryCostReason Reason { get; init; }

    public DateTimeOffset RecordedAt { get; init; }
}

/// <summary>Por que o custo do lançamento mudou: hoje só a recomposição pelo custo-hora novo do cargo.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TimeEntryCostReason>))]
public enum TimeEntryCostReason
{
    HourlyCostChanged,
}

/// <summary>Resultado de parar o cronômetro (CA 1 e 2): gravado ou descartado, e por quê.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TimerStopOutcome>))]
public enum TimerStopOutcome
{
    /// <summary>Virou lançamento com custo.</summary>
    Recorded,

    /// <summary>Passou de 24 h: não grava, pede "Corrigir à mão" (CA 2).</summary>
    TooLong,

    /// <summary>Menos de 1 minuto: nada a lançar.</summary>
    TooShort,

    /// <summary>A soma do dia passaria de 24 h: não grava, pede "Corrigir à mão".</summary>
    DayLimit,

    /// <summary>O projeto foi encerrado ou cancelado antes de parar.</summary>
    ProjectClosed,
}

/// <summary>Regras puras do cronômetro (EXE-04b CA 1, 2 e 4), sem banco.</summary>
public static class ProjectTimerRules
{
    /// <summary>Acima disso o cronômetro não grava (CA 2).</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(24);

    /// <summary>Acima disso a barra avisa "Cronômetro aberto há {n} h. Pare ou corrija." (CA 4).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(12);

    public const string AlreadyRunning = "Você já tem um cronômetro aberto. Pare antes de iniciar outro.";

    public const string TooLongMessage = "O cronômetro passou de 24 h e não foi gravado. Corrija à mão: lance as horas com o motivo.";

    /// <summary>Minutos inteiros entre início e fim, arredondados ao minuto mais próximo (meio minuto sobe); fim antes do início, 0.</summary>
    public static int Minutes(DateTimeOffset startedAt, DateTimeOffset endedAt) =>
        endedAt <= startedAt ? 0 : (int)Math.Round((endedAt - startedAt).TotalMinutes, MidpointRounding.AwayFromZero);

    /// <summary>O que acontece ao parar, só pela duração: mais de 24 h, descarta (CA 2); menos de 1 minuto, nada a lançar; senão grava.</summary>
    public static TimerStopOutcome ByDuration(DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        if (endedAt - startedAt > MaxDuration)
        {
            return TimerStopOutcome.TooLong;
        }

        return Minutes(startedAt, endedAt) < ProjectTimeRules.MinMinutes ? TimerStopOutcome.TooShort : TimerStopOutcome.Recorded;
    }

    /// <summary>Aberto há mais de 12 h (CA 4).</summary>
    public static bool IsStale(DateTimeOffset startedAt, DateTimeOffset now) => now - startedAt > StaleAfter;

    /// <summary>Horas inteiras abertas, para o aviso (CA 4).</summary>
    public static int OpenHours(DateTimeOffset startedAt, DateTimeOffset now) => now <= startedAt ? 0 : (int)Math.Floor((now - startedAt).TotalHours);

    /// <summary>Mensagem do resultado para a tela; nula quando gravou.</summary>
    public static string? Message(TimerStopOutcome outcome) => outcome switch
    {
        TimerStopOutcome.TooLong => TooLongMessage,
        TimerStopOutcome.TooShort => "O cronômetro ficou menos de 1 minuto aberto: nada foi lançado.",
        TimerStopOutcome.DayLimit => "As horas do dia passariam de 24 h e o cronômetro não foi gravado. Corrija à mão.",
        TimerStopOutcome.ProjectClosed => "O projeto foi encerrado: o cronômetro não foi gravado.",
        _ => null,
    };

    /// <summary>Semana de segunda a domingo que contém <paramref name="day"/> (Minhas horas, CA 6).</summary>
    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
}
