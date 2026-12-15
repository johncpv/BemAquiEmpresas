using BemAqui.Commercial.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>
/// Recusa do cliente no projeto de serviço (<c>commercial.project_refusals</c>, EXE-06 CA 6): registro, não estado (como a NC da reprovação de
/// qualidade, PRD-05). Só inclusão; numerada por projeto (1, 2, …). A etapa de retorno fica com letra e nome da hora da recusa, para o histórico
/// não mudar se a etapa for editada depois.
/// </summary>
[DocumentName("A recusa do cliente")]
public sealed class ProjectRefusal : Entity, IAuditable
{
    public const int ReasonMaxLength = 500;

    public Guid ProjectId { get; init; }

    public int Sequence { get; init; }

    /// <summary>Data do fato (o cliente recusou), entre a entrega e hoje.</summary>
    public DateOnly OccurredOn { get; init; }

    public string Reason { get; init; } = string.Empty;

    public Guid ReturnStageId { get; init; }

    public string ReturnStageCode { get; init; } = string.Empty;

    public string ReturnStageName { get; init; } = string.Empty;

    /// <summary>Data da entrega desfeita pela recusa.</summary>
    public DateOnly? DeliveredOn { get; init; }

    public DateTimeOffset RecordedAt { get; init; }

    public Guid? RecordedBy { get; init; }
}

/// <summary>Regras puras da recusa (EXE-06 CA 6): quais etapas podem receber o retorno e qual o sistema sugere.</summary>
public static class RefusalRules
{
    public const string NeedsStagesCode = "refusal_needs_stages";
    public const string NeedsStagesMessage = "Use um modelo de etapas para escolher a etapa de retorno.";
    public const string NotAllowedCode = "refusal_not_allowed";
    public const string NotAllowedMessage = "A recusa é registrada com o projeto entregue e sem aceite do cliente.";
    public const string ReturnInvalidMessage = "Escolha uma etapa concluída de Execução ou de Entrega para o retorno.";

    /// <summary>Etapas de retorno (CA 6): as concluídas de Execução ou de Entrega, na ordem.</summary>
    public static IReadOnlyList<T> ReturnOptions<T>(IEnumerable<T> stages, Func<T, (int Sequence, StageRole Role, ProjectStageStatus Status)> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return stages.Where(s => read(s) is { Status: ProjectStageStatus.Done, Role: not StageRole.Acceptance }).OrderBy(s => read(s).Sequence).ToList();
    }

    /// <summary>Sugerida (CA 6, como a etapa de retorno da reprovação de qualidade): a última de Execução concluída; sem ela, a última opção (a Entrega).</summary>
    public static T? Suggested<T>(IReadOnlyList<T> options, Func<T, StageRole> role)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.LastOrDefault(o => role(o) == StageRole.Execution) ?? (options.Count > 0 ? options[^1] : null);
    }

    /// <summary>Recusa só no projeto entregue e sem aceite vigente (CA 6 e 7).</summary>
    public static bool Allows(ProjectStatus status, bool accepted) => status == ProjectStatus.Delivered && !accepted;

    /// <summary>Texto da linha do tempo (CA 10).</summary>
    public static string TimelineText(string reason, string code, string name) => $"Recusa do cliente: {reason}. Volta para a etapa {code} {name}";
}
