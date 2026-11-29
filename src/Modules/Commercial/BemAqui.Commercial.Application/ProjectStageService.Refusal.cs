using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Etapa que pode receber o retorno da recusa (EXE-06 CA 6).</summary>
public sealed record ProjectRefusalReturnOption(Guid StageId, string Code, string Name, StageRole Role);

/// <summary>Recusa registrada (EXE-06 CA 6 e 10), para o diálogo e o histórico.</summary>
public sealed record ProjectRefusalView(
    int Sequence, DateOnly OccurredOn, string Reason, string ReturnStageCode, string ReturnStageName, DateTimeOffset RecordedAt, string? RecordedByName);

/// <summary>
/// "Registrar recusa" (EXE-06 CA 6 e 7): se dá para recusar agora e o motivo quando não dá, as etapas de retorno e a sugerida, a data da entrega (a
/// data da recusa vai da entrega até hoje) e as recusas já registradas.
/// </summary>
public sealed record ProjectRefusalOptions(
    bool Allowed, string? BlockedCode, string? BlockedReason, IReadOnlyList<ProjectRefusalReturnOption> ReturnOptions, Guid? SuggestedStageId, DateOnly? DeliveredOn,
    IReadOnlyList<ProjectRefusalView> Refusals);

/// <summary>Registrar a recusa (EXE-06 CA 6 e 7): versão do projeto, a situação vista, a etapa de retorno, a data e o motivo (até 500).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProjectRefusalInput(uint Version, ProjectStatus? ExpectedStatus, Guid ReturnStageId, DateOnly? OccurredOn, string? Reason);

/// <summary>
/// Recusa do cliente (EXE-06), no padrão da reprovação de qualidade (PRD-05): o registro da recusa, a etapa de retorno sugerida e escolhida, o aviso ao
/// responsável e o mesmo núcleo do reabrir da EXE-03c (tudo ou nada, travas da EXE-05a, eventos em ordem inversa).
/// </summary>
public sealed partial class ProjectStageService
{
    public const string RefusedNotificationType = "projects.refused";

    public async Task<Result<ProjectRefusalOptions>> RefusalOptionsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, tracking: false, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var project = loaded.Value;
        var stages = await db.ProjectServiceStages.AsNoTracking().Where(s => s.ProjectId == id).OrderBy(s => s.Sequence).ToListAsync(cancellationToken);
        var options = RefusalRules.ReturnOptions(stages, s => (s.Sequence, s.Role, s.Status))
            .Select(s => new ProjectRefusalReturnOption(s.Id, s.Code, s.Name, s.Role)).ToList();
        var suggested = RefusalRules.Suggested(options, o => o.Role);
        var blocked = await RefusalBlockAsync(project, stages.Count > 0, cancellationToken);
        var rows = await db.ProjectRefusals.AsNoTracking().Where(r => r.ProjectId == id).OrderByDescending(r => r.Sequence).ToListAsync(cancellationToken);
        var refusals = new List<ProjectRefusalView>();
        foreach (var r in rows)
        {
            refusals.Add(new(r.Sequence, r.OccurredOn, r.Reason, r.ReturnStageCode, r.ReturnStageName, r.RecordedAt,
                r.RecordedBy is { } by ? await users.DisplayNameAsync(by, cancellationToken) : null));
        }

        return new ProjectRefusalOptions(blocked is null, blocked?.Code, blocked?.Message, options, suggested?.StageId, project.DeliveredOn, refusals);
    }

    /// <summary>Prévia da recusa (CA 9): o efeito de voltar à etapa escolhida, com a trava da entrega sem contar a parcela do aceite.</summary>
    public async Task<Result<ProjectStageReopenPreview>> RefusalPreviewAsync(Guid id, Guid returnStageId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, tracking: false, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var project = loaded.Value;
        var stage = await db.ProjectServiceStages.AsNoTracking().FirstOrDefaultAsync(s => s.Id == returnStageId && s.ProjectId == id, cancellationToken);
        if (stage is null)
        {
            return StageNotFound();
        }

        if (!IsReturnOption(stage))
        {
            return ReturnInvalid();
        }

        if (await RefusalBlockAsync(project, hasStages: true, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        return await PreviewCoreAsync(project, stage, refusal: true, cancellationToken);
    }

    /// <summary>
    /// "Registrar recusa" (CA 6 a 8), numa transação: confere a permissão de aprovar (a rota já exige a de registrar o aceite), trava o projeto, grava a
    /// recusa n e reabre a etapa escolhida pelo núcleo do reabrir (as seguintes voltam a aguardar e a entrega é desfeita). Avisa o responsável da etapa e
    /// o responsável do projeto.
    /// </summary>
    public async Task<Result<ProjectStagesView>> RefuseAsync(Guid id, ProjectRefusalInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > ProjectRefusal.ReasonMaxLength)
        {
            return QuoteService.Invalid("reason", "Informe o motivo da recusa, com até 500 caracteres.");
        }

        if (input.ExpectedStatus is null)
        {
            return QuoteService.Invalid("expectedStatus", "Informe a situação do projeto que você viu na tela.");
        }

        if (input.OccurredOn is not { } occurredOn)
        {
            return QuoteService.Invalid("occurredOn", "Informe a data da recusa.");
        }

        if (!await permissions.HasPermissionAsync("projects", "approve", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Registrar a recusa volta etapas e exige também a permissão de aprovar projetos. Fale com o administrador.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var loaded = await CommandAsync(id, input.ReturnStageId, input.Version, StageCommand.Reopen, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!.Code == "invalid_stage_transition" ? ReturnInvalid() : loaded.Error!;
        }

        var (project, stage) = loaded.Value;
        if (project.Status != input.ExpectedStatus)
        {
            return Stale();
        }

        if (await RefusalBlockAsync(project, hasStages: true, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        if (!IsReturnOption(stage))
        {
            return ReturnInvalid();
        }

        var today = BusinessTime.Today(clock);
        if (project.DeliveredOn is { } delivered && occurredOn < delivered || occurredOn > today)
        {
            return QuoteService.Invalid("occurredOn", "A data da recusa vai da entrega até hoje.");
        }

        var sequence = (await db.ProjectRefusals.Where(r => r.ProjectId == id).MaxAsync(r => (int?)r.Sequence, cancellationToken) ?? 0) + 1;
        db.ProjectRefusals.Add(new ProjectRefusal
        {
            ProjectId = id, Sequence = sequence, OccurredOn = occurredOn, Reason = reason, ReturnStageId = stage.Id, ReturnStageCode = stage.Code,
            ReturnStageName = stage.Name, DeliveredOn = project.DeliveredOn, RecordedAt = Now, RecordedBy = currentUser.UserId,
        });

        if (await ReopenCoreAsync(project, stage, $"recusa do cliente nº {sequence}", refusal: true, cancellationToken) is { } failed)
        {
            return failed;
        }

        var me = currentUser.UserId;
        var text = $"O cliente recusou o aceite de {project.Number}: {Excerpt(reason)}. Voltou para a etapa {stage.Code} {stage.Name}.";
        foreach (var user in new[] { stage.ResponsibleUserId, project.ManagerUserId }.OfType<Guid>().Distinct().Where(u => u != me))
        {
            notifications.Notify(user, RefusedNotificationType, text, "/app/projetos/" + id + "?aba=etapas");
        }

        return await CommitAsync(transaction, project, cancellationToken);
    }

    private static bool IsReturnOption(ProjectServiceStage stage) => stage.Status == ProjectStageStatus.Done && stage.Role != StageRole.Acceptance;

    private static Error ReturnInvalid() => QuoteService.Invalid("returnStageId", RefusalRules.ReturnInvalidMessage);

    private static string Excerpt(string text) => text.Length <= 80 ? text : text[..77] + "...";

    /// <summary>Recusa só com etapas, no projeto entregue e sem aceite vigente (CA 6 e 7); encerrado ou contrato concluído, <c>project_closed</c>.</summary>
    private async Task<Error?> RefusalBlockAsync(Project project, bool hasStages, CancellationToken ct)
    {
        if (!ServiceStagePlan.AcceptsStages(project.Status))
        {
            return ProjectClosed();
        }

        if (!hasStages)
        {
            return Error.Conflict(RefusalRules.NeedsStagesCode, RefusalRules.NeedsStagesMessage);
        }

        var accepted = await db.ProjectAcceptances.AsNoTracking().AnyAsync(a => a.ProjectId == project.Id && a.RevertedAt == null, ct);
        return RefusalRules.Allows(project.Status, accepted) ? null : Error.Conflict(RefusalRules.NotAllowedCode, RefusalRules.NotAllowedMessage);
    }
}
