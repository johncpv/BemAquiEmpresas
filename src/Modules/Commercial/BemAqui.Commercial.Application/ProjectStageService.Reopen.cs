using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// "Reabrir etapa" (EXE-03c CA 1 a 5): a etapa concluída volta a <c>InProgress</c> e as seguintes a <c>Waiting</c>, numa transação só e tudo ou nada.
/// O servidor valida antes (a etapa e as seguintes concluídas): marco da etapa (EXE-05a CA 10), aceite vigente (EXE-01a CA 15 e 16) e a Entrega com
/// parcela ligada (proibido, decisão do mantenedor). Os eventos saem em ordem inversa: o aceite desfeito, depois, da última etapa para a reaberta, a
/// entrega desfeita (na etapa de Entrega) e o <see cref="ProjectStageReopened"/> de cada etapa concluída.
/// </summary>
public sealed partial class ProjectStageService
{
    public const string DeliveryLockedCode = "delivery_locked";
    public const string DeliveryLockedMessage = "A entrega libera parcela neste contrato. Para corrigir, use um aditivo.";
    public const string ProjectClosedCode = "project_closed";
    public const string ProjectClosedMessage = "Projeto encerrado: a etapa não é reaberta. Use um aditivo.";
    public const string ReceivableLockedText = "a parcela já foi recebida ou cobrada.";
    public const string InvoiceLockedText = "já há nota emitida depois do aceite.";

    /// <summary>Texto da auditoria da etapa reaberta (a linha do tempo lê o motivo depois deste marcador).</summary>
    public const string ReopenedMarker = " reaberta: ";

    private sealed record ReopenPlan(
        ProjectServiceStage Target, IReadOnlyList<ProjectServiceStage> Following, IReadOnlyList<ProjectServiceStage> Done, bool RevertsAcceptance, bool RevertsDelivery);

    private static Error ProjectClosed() => Error.Conflict(ProjectClosedCode, ProjectClosedMessage);

    /// <summary>Prévia do reabrir (tela): letras que voltam, aceite e entrega desfeitos, parcelas que voltam a aguardar e o bloqueio, se houver.</summary>
    public async Task<Result<ProjectStageReopenPreview>> ReopenPreviewAsync(Guid id, Guid stageId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, tracking: false, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var project = loaded.Value;
        var stage = await db.ProjectServiceStages.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stageId && s.ProjectId == id, cancellationToken);
        if (stage is null)
        {
            return StageNotFound();
        }

        if (!ServiceStageFlow.Allows(stage.Status, StageCommand.Reopen))
        {
            return Error.Conflict("invalid_stage_transition", ServiceStageFlow.Refusal(StageCommand.Reopen));
        }

        return await PreviewCoreAsync(project, stage, refusal: false, cancellationToken);
    }

    /// <summary>Prévia comum ao reabrir e à recusa (EXE-06 CA 9): na recusa, a parcela ligada ao aceite não trava a entrega.</summary>
    private async Task<ProjectStageReopenPreview> PreviewCoreAsync(Project project, ProjectServiceStage stage, bool refusal, CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(project, stage, tracking: false, cancellationToken);
        var blocked = ServiceStagePlan.AcceptsStages(project.Status) ? await BlockAsync(project, plan, refusal, cancellationToken) : ProjectClosed();
        var codes = plan.Done.Select(s => s.Code).ToList();
        IReadOnlyList<MilestonePreviewLine> lines = [];
        var withFinance = false;
        if (blocked is null)
        {
            (lines, withFinance) = await execution.ReturningAsync(project, codes, plan.RevertsAcceptance, cancellationToken);
        }

        IReadOnlyList<string> reasons = blocked is null ? [] : blocked.Data?.GetValueOrDefault("blocked") as IReadOnlyList<string> ?? [blocked.Message];
        return new ProjectStageReopenPreview(
            [stage.Code, .. plan.Following.Select(s => s.Code)], plan.RevertsAcceptance, plan.RevertsDelivery, lines, withFinance ? lines.Sum(l => l.Amount ?? 0) : null,
            withFinance, blocked?.Code, reasons);
    }

    /// <summary>
    /// Reabrir (CA 1 a 5): motivo (até 200) e situação vista obrigatórios; trava o projeto, confere tudo antes e grava tudo numa transação só. Reabrir
    /// com o aceite vigente exige também <c>projects.register_acceptance</c> e desfaz o aceite pelo <see cref="ProjectExecutionService.RevertAcceptanceAsync"/>.
    /// </summary>
    public async Task<Result<ProjectStagesView>> ReopenStageAsync(Guid id, Guid stageId, ProjectStageReopenInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = input.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > ServiceStageFlow.ReopenReasonMaxLength)
        {
            return QuoteService.Invalid("reason", "Informe o motivo, com até 200 caracteres.");
        }

        if (input.ExpectedStatus is null)
        {
            return QuoteService.Invalid("expectedStatus", "Informe a situação do projeto que você viu na tela.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var loaded = await CommandAsync(id, stageId, input.Version, StageCommand.Reopen, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (project, stage) = loaded.Value;
        if (project.Status != input.ExpectedStatus)
        {
            return Stale();
        }

        if (await ReopenCoreAsync(project, stage, reason, refusal: false, cancellationToken) is { } failed)
        {
            return failed;
        }

        return await CommitAsync(transaction, project, cancellationToken);
    }

    /// <summary>
    /// Núcleo do reabrir (EXE-03c CA 1 a 5), sem transação nem gravação: o chamador já travou o projeto (<c>CommandAsync</c>) e grava depois. A recusa do
    /// cliente (EXE-06 CA 6 e 8) usa o mesmo núcleo, com a única diferença de que a parcela ligada ao aceite não trava a entrega.
    /// </summary>
    private async Task<Error?> ReopenCoreAsync(Project project, ProjectServiceStage stage, string reason, bool refusal, CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(project, stage, tracking: true, cancellationToken);
        if (plan.RevertsAcceptance && !await permissions.HasPermissionAsync("projects", "register_acceptance", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Reabrir com o aceite do cliente registrado exige a permissão de registrar o aceite. Fale com o administrador.");
        }

        if (await BlockAsync(project, plan, refusal, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        var today = BusinessTime.Today(clock);
        var occurred = plan.Done.ToDictionary(s => s.Id, s => s.CompletedOn ?? today);
        var deliveredOn = project.DeliveredOn;
        if (plan.RevertsAcceptance)
        {
            // Mesma transação: o desfazer aceite grava o aceite desfeito e publica o TechnicalAcceptanceReverted primeiro (CA 2).
            var reverted = await execution.RevertAcceptanceAsync(project.Id, new ProjectAcceptanceRevertInput(project.Version, reason, project.Status), cancellationToken);
            if (reverted.IsFailure)
            {
                return reverted.Error;
            }
        }

        origin.Label = "Etapa " + stage.Code + ReopenedMarker + reason;
        foreach (var following in plan.Following)
        {
            Reset(following, ProjectStageStatus.Waiting);
            following.StartedAt = null;
        }

        Reset(stage, ProjectStageStatus.InProgress);
        project.StagesChangedAt = Now;
        if (plan.RevertsDelivery)
        {
            project.Status = ProjectStatus.InProgress;
            project.DeliveredOn = null;
            project.DeliveredBy = null;
            project.DeliveredManually = false;
        }

        var reopened = plan.Done.Select(s => new ReopenedStage(s.Sequence, s.Code, s.Role, s.CompletionVersion, occurred[s.Id])).ToList();
        foreach (var integrationEvent in ReopenEvents(project.Id, project.ContractId, reopened, plan.RevertsDelivery ? deliveredOn ?? today : null))
        {
            events.Publish(integrationEvent);
        }

        return null;
    }

    /// <summary>Etapa concluída que o reabrir desfaz: sequência, letra, papel, a <c>completion_version</c> desfeita e a data da conclusão.</summary>
    public sealed record ReopenedStage(int Sequence, string Code, StageRole Role, int Version, DateOnly CompletedOn);

    /// <summary>
    /// Eventos do reabrir em ordem inversa (CA 2 e 5): da última etapa para a reaberta, o <see cref="ProjectStageReopened"/> de cada uma; na de Entrega,
    /// com a entrega desfeita (<paramref name="deliveredOn"/> informado), o <see cref="ProjectDeliveryReverted"/> antes. O aceite desfeito sai antes de
    /// todos, pelo desfazer aceite da EXE-01a (gravação anterior na mesma transação).
    /// </summary>
    public static IReadOnlyList<IIntegrationEvent> ReopenEvents(Guid projectId, Guid contractId, IReadOnlyCollection<ReopenedStage> done, DateOnly? deliveredOn)
    {
        ArgumentNullException.ThrowIfNull(done);
        var list = new List<IIntegrationEvent>();
        foreach (var stage in done.OrderByDescending(s => s.Sequence))
        {
            if (deliveredOn is { } delivered && stage.Role == StageRole.Delivery)
            {
                list.Add(new ProjectDeliveryReverted(projectId, contractId, stage.Version, delivered));
            }

            list.Add(new ProjectStageReopened(projectId, contractId, stage.Code, stage.Version, stage.CompletedOn));
        }

        return list;
    }

    /// <summary>Volta a etapa à situação pedida sem a conclusão (o checklist fica como estava; a <c>completion_version</c> também).</summary>
    private static void Reset(ProjectServiceStage stage, ProjectStageStatus status)
    {
        stage.Status = status;
        stage.CompletedOn = null;
        stage.CompletedAt = null;
        stage.CompletedBy = null;
        stage.ApprovedBy = null;
        stage.SelfApproved = false;
    }

    /// <summary>A etapa, as seguintes e as concluídas entre elas; desfaz a entrega (Entrega concluída no projeto entregue) e o aceite vigente (Aceite concluído ou entrega desfeita).</summary>
    private async Task<ReopenPlan> PlanAsync(Project project, ProjectServiceStage stage, bool tracking, CancellationToken ct)
    {
        var query = tracking ? db.ProjectServiceStages : db.ProjectServiceStages.AsNoTracking();
        var following = await query.Where(s => s.ProjectId == project.Id && s.Sequence > stage.Sequence).OrderBy(s => s.Sequence).ToListAsync(ct);
        List<ProjectServiceStage> done = [stage, .. following.Where(s => s.Status == ProjectStageStatus.Done)];
        var revertsDelivery = project.Status == ProjectStatus.Delivered && done.Any(s => s.Role == StageRole.Delivery);
        var accepted = await db.ProjectAcceptances.AsNoTracking().AnyAsync(a => a.ProjectId == project.Id && a.RevertedAt == null, ct);
        var revertsAcceptance = accepted && (revertsDelivery || done.Any(s => s.Role == StageRole.Acceptance));
        return new ReopenPlan(stage, following, done, revertsAcceptance, revertsDelivery);
    }

    /// <summary>
    /// Validação antes de gravar (CA 1, 3 e 4), nesta ordem: projeto encerrado ou contrato concluído (<c>project_closed</c>); Entrega com parcela de
    /// entrega, aceite ou fabricação (<c>delivery_locked</c>); depois a lista de todas as etapas travadas (<c>stage_locked</c>, com <c>blocked</c>).
    /// </summary>
    private async Task<Error?> BlockAsync(Project project, ReopenPlan plan, bool refusal, CancellationToken ct)
    {
        if (await db.Contracts.AsNoTracking().Where(c => c.Id == project.ContractId).Select(c => c.Status).FirstAsync(ct) == ContractStatus.Completed)
        {
            return ProjectClosed();
        }

        if (plan.Done.Any(s => s.Role == StageRole.Delivery) && await DeliveryLockedAsync(project.ContractId, includeAcceptance: !refusal, ct))
        {
            return Error.Conflict(DeliveryLockedCode, DeliveryLockedMessage);
        }

        var blocked = new List<string>();
        foreach (var done in plan.Done)
        {
            if (await execution.StageLockedAsync(project, done.Code, done.CompletedOn ?? BusinessTime.Today(clock), ct) is not null)
            {
                blocked.Add($"A etapa {done.Code}: {ReceivableLockedText}");
            }
        }

        if (plan.RevertsAcceptance && await execution.AcceptanceLockAsync(project, ct) is { } acceptanceLock)
        {
            var code = plan.Done.FirstOrDefault(s => s.Role == StageRole.Acceptance)?.Code;
            var text = acceptanceLock == ProjectExecutionService.AcceptanceLockedInvoice ? InvoiceLockedText : ReceivableLockedText;
            blocked.Add(code is null ? "O aceite do cliente: " + text : $"A etapa {code}: {text}");
        }

        return blocked.Count == 0
            ? null
            : Error.Conflict(ProjectExecutionService.StageLockedCode, string.Join(" ", blocked) + " Para corrigir, use um aditivo.")
                with { Data = new Dictionary<string, object?> { ["blocked"] = blocked } };
    }

    /// <summary>
    /// O contrato (ou aditivo aprovado ou aguardando aprovação) tem parcela ligada à entrega, ao aceite ou à fabricação concluída (CA 4). Na recusa do
    /// cliente (EXE-06 CA 8, <paramref name="includeAcceptance"/> falso), a parcela do aceite não conta: sem aceite vigente, ela nunca foi liberada.
    /// </summary>
    private async Task<bool> DeliveryLockedAsync(Guid contractId, bool includeAcceptance, CancellationToken ct) =>
        await db.ContractMilestones.AsNoTracking().AnyAsync(m => m.ContractId == contractId && (m.TriggerEvent == TriggerEvent.Delivered || (includeAcceptance && m.TriggerEvent == TriggerEvent.TechnicalAcceptance) || m.TriggerEvent == TriggerEvent.FabricationDone), ct)
        || await (from m in db.ContractAmendmentMilestones.AsNoTracking()
                  join a in db.ContractAmendments.AsNoTracking() on m.AmendmentId equals a.Id
                  where a.ContractId == contractId && (a.Status == AmendmentStatus.Approved || a.Status == AmendmentStatus.PendingApproval)
                      && (m.TriggerEvent == TriggerEvent.Delivered || (includeAcceptance && m.TriggerEvent == TriggerEvent.TechnicalAcceptance) || m.TriggerEvent == TriggerEvent.FabricationDone)
                  select m.Id).AnyAsync(ct);
}
