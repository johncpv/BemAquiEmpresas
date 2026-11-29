using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>Origem do lançamento de horas (EXE-04a): à mão no diálogo "Lançar horas" ou pelo cronômetro (EXE-04b).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TimeEntryOrigin>))]
public enum TimeEntryOrigin
{
    Manual,
    Timer,
}

/// <summary>
/// Horas lançadas numa etapa do projeto de serviço (<c>commercial.project_time_entries</c>, EXE-04a): o funcionário do RH, o cargo dele e o
/// custo-hora desse cargo no momento do lançamento (snapshot, nunca o salário). O custo vai para a razão <c>commercial.project_costs</c> na mesma
/// transação (fonte <c>TimeEntry</c>, <c>seq</c> 1; correção e exclusão com <c>seq</c> n+1). Nunca é apagado: a exclusão marca
/// <see cref="DeletedAt"/> e estorna o custo.
/// </summary>
[DocumentName("O lançamento de horas")]
public sealed class ProjectTimeEntry : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid ProjectId { get; init; }

    public Guid StageId { get; init; }

    public Guid EmployeeId { get; init; }

    /// <summary>Cargo do funcionário no momento do lançamento (snapshot; o RH não guarda histórico de cargo).</summary>
    public Guid? PositionId { get; init; }

    /// <summary>Dia trabalhado (data de negócio).</summary>
    public DateOnly WorkDate { get; set; }

    public int Minutes { get; set; }

    /// <summary>O que foi feito (até 500): dado pessoal, só na aba Horas para quem vê por pessoa (CA 10).</summary>
    [PersonalData]
    public string? Description { get; set; }

    /// <summary>Custo-hora do cargo no lançamento (<c>numeric(18,6)</c>); nulo sem custo-hora. Fora do diff da auditoria.</summary>
    [ProtectedSecret]
    public decimal? HourlyCostSnapshot { get; set; }

    /// <summary>
    /// Custo = minutos × custo-hora ÷ 60, 2 casas (<c>numeric(18,2)</c>); enquanto vigente, é a soma das linhas dele na razão (excluído, a razão soma 0 e
    /// aqui fica o último valor). Fora do diff da auditoria.
    /// </summary>
    [ProtectedSecret]
    public decimal Amount { get; set; }

    /// <summary>
    /// "Sem custo-hora" (CA 8): o cargo não tinha custo-hora no lançamento. A recomposição da EXE-04b (<c>HourlyCostChanged</c>) grava o custo-hora
    /// novo, o valor e a linha n+1 da razão e desliga a marca; o antes e o depois ficam em <see cref="TimeEntryCostHistory"/>.
    /// </summary>
    public bool CostMissing { get; set; }

    public TimeEntryOrigin Origin { get; init; } = TimeEntryOrigin.Manual;

    /// <summary>Início do cronômetro pelo relógio do servidor (EXE-04b CA 1); nulo no lançamento à mão.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>Fim do cronômetro pelo relógio do servidor (EXE-04b CA 1); nulo no lançamento à mão.</summary>
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>Usuário que lançou (o próprio funcionário ou alguém com <c>projects.edit</c>, CA 3).</summary>
    public Guid? RecordedBy { get; init; }

    /// <summary>Lançado por outra pessoa para o funcionário (CA 3): a aba mostra "Lançado por {usuário}".</summary>
    public bool RecordedByOther { get; init; }

    /// <summary>Motivo do lançamento em etapa concluída (só com <c>projects.edit</c>, CA 1), até 200.</summary>
    public string? Reason { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Última versão gravada na razão para este lançamento (1 no lançamento; n+1 a cada correção ou exclusão com valor).</summary>
    public int CostSeq { get; set; }

    public DateTimeOffset? CorrectedAt { get; set; }

    public Guid? CorrectedBy { get; set; }

    public string? CorrectionReason { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    public Guid? DeletedBy { get; set; }

    public string? DeletionReason { get; set; }

    public uint Version { get; set; }
}

/// <summary>Regras puras do lançamento de horas (EXE-04a CA 1, 4, 5 e 8), sem banco.</summary>
public static class ProjectTimeRules
{
    public const int MinMinutes = 1;
    public const int MaxMinutes = 24 * 60;
    public const int MaxDescription = 500;
    public const int MaxReason = 200;
    public const int DefaultRetroactiveDays = 7;
    public const int MaxRetroactiveDays = 31;

    public const string ClosedRefusal = "Projeto encerrado: as horas não mudam.";
    public const string NoEmployee = "Seu usuário não está ligado a um funcionário. Peça ao RH.";

    /// <summary>Custo = minutos × custo-hora ÷ 60, 2 casas (AwayFromZero); sem custo-hora (nulo ou zero), 0 (CA 1 e 8).</summary>
    public static decimal Cost(int minutes, decimal? hourlyCost) =>
        hourlyCost is > 0 && minutes > 0 ? Math.Round(minutes * hourlyCost.Value / 60m, 2, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>Prazo retroativo do parâmetro <c>time.retroactive_days</c>: ausente, 7; fora de 0 a 31, preso nos limites.</summary>
    public static int RetroactiveDays(decimal? stored) => stored is { } v ? (int)Math.Clamp(Math.Truncate(v), 0, MaxRetroactiveDays) : DefaultRetroactiveDays;

    /// <summary>Data do trabalho (CA 1): até hoje e no máximo <paramref name="retroactiveDays"/> dias atrás. Null quando vale.</summary>
    public static string? DateError(DateOnly workDate, DateOnly today, int retroactiveDays)
    {
        if (workDate > today)
        {
            return "A data não pode ser depois de hoje.";
        }

        return workDate < today.AddDays(-retroactiveDays)
            ? retroactiveDays == 0 ? "Lance as horas no próprio dia." : $"Lance horas de até {retroactiveDays} dias atrás."
            : null;
    }

    /// <summary>Dentro do prazo retroativo (CA 5): o autor só corrige ou exclui o que ainda está no prazo.</summary>
    public static bool WithinWindow(DateOnly workDate, DateOnly today, int retroactiveDays) => workDate <= today && workDate >= today.AddDays(-retroactiveDays);

    /// <summary>Duração de 1 min a 24 h (CA 1). Null quando vale.</summary>
    public static string? MinutesError(int minutes) => minutes is < MinMinutes or > MaxMinutes ? "Informe de 1 minuto a 24 horas." : null;

    /// <summary>Soma do dia neste módulo passando de 24 h (CA 4): <paramref name="otherMinutes"/> são os outros lançamentos vigentes do funcionário no dia.</summary>
    public static bool ExceedsDay(int otherMinutes, int minutes) => otherMinutes + minutes > MaxMinutes;

    /// <summary>Projeto aceita horas (CA 1 e 7): de serviço em andamento ou entregue.</summary>
    public static bool AcceptsProject(ProjectStatus status) => status is ProjectStatus.InProgress or ProjectStatus.Delivered;

    /// <summary>Projeto encerrado ou cancelado (CA 7): nada muda nas horas, e a aba mostra "custos congelados".</summary>
    public static bool IsFrozen(ProjectStatus status, bool contractCancelled) => contractCancelled || status is ProjectStatus.Closed or ProjectStatus.Cancelled;

    /// <summary>
    /// Etapa aceita horas (CA 1): pronta, em andamento ou aguardando aprovação; concluída só com <c>projects.edit</c> e motivo; aguardando, nunca.
    /// </summary>
    public static bool AcceptsStage(ProjectStageStatus status, bool canEditDone) => status switch
    {
        ProjectStageStatus.Ready or ProjectStageStatus.InProgress or ProjectStageStatus.AwaitingApproval => true,
        ProjectStageStatus.Done => canEditDone,
        _ => false,
    };

    /// <summary>
    /// Linha da razão para levar o custo vigente de <paramref name="current"/> a <paramref name="next"/> (CA 6): a diferença, gravada mesmo quando 0
    /// (a versão n+1 marca a correção); na exclusão, <paramref name="next"/> = 0 dá o valor negativo do vigente.
    /// </summary>
    public static decimal LedgerDifference(decimal current, decimal next) => next - current;

    /// <summary>Fonte da linha pela versão: <c>TimeEntry</c> na primeira, <c>TimeEntryCorrection</c> nas seguintes (índice único por fonte e versão).</summary>
    public static ProjectCostSource Source(int seq) => seq <= 1 ? ProjectCostSource.TimeEntry : ProjectCostSource.TimeEntryCorrection;

    /// <summary>Percentual lançado sobre o previsto (CA 9); sem previsto, nulo.</summary>
    public static decimal? Percent(decimal plannedHours, decimal loggedHours) =>
        plannedHours > 0 ? Math.Round(loggedHours / plannedHours * 100m, 1, MidpointRounding.AwayFromZero) : null;

    public static decimal Hours(int minutes) => Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);
}
