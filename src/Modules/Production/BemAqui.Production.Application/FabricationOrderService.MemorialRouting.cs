using BemAqui.Configurator.Contracts;
using BemAqui.Production.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Production.Application;

/// <summary>Corpo de "Aplicar o roteiro do memorial" (CFG-06 CA 9): a versão da OS que a pessoa abriu.</summary>
public sealed record FabricationMemorialRoutingInput(uint Version);

/// <summary>Prévia do "Aplicar o roteiro do memorial" (CFG-06 CA 9): o memorial, o que sai, as horas que mudam, os avisos e o resultado (etapas e horas).</summary>
public sealed record MemorialRoutingPreview(
    string Label, IReadOnlyList<MemorialRoutingRemoved> Removed, IReadOnlyList<MemorialRoutingHours> Changed, IReadOnlyList<string> Warnings, int StepCount, decimal TotalHours);

/// <summary>
/// A faixa das etapas da OS (CFG-06 CA 8 e 9): <see cref="Applied"/> com o rótulo "CFG-…, rev. N", o que saiu, as horas que mudaram e os avisos gravados na
/// criação; e, na OS não iniciada que ainda não recebeu o memorial vigente, a ação "Aplicar o roteiro do memorial" com a prévia.
/// </summary>
public sealed record FabricationMemorialRoutingView(
    bool Applied,
    string? Label,
    IReadOnlyList<MemorialRoutingRemoved> Removed,
    IReadOnlyList<MemorialRoutingHours> Changed,
    IReadOnlyList<string> Warnings,
    bool CanApply,
    MemorialRoutingPreview? Preview);

public sealed partial class FabricationOrderService
{
    /// <summary>CFG-E2 (revisão de segurança M-2): a leitura da faixa calcula o configurador; limite por usuário e empresa, mais barato que o do Simular.</summary>
    public const string MemorialRoutingRateLimitPolicy = "production-memorial-routing";

    public const int MemorialRoutingPerMinute = 30;

    /// <summary>
    /// CFG-06 CA 6, 7, 10 e 11: com as etapas copiadas do roteiro escolhido, pede ao Configurador o roteiro pelo memorial validado do item e aplica a decisão
    /// (etapas que entram, horas). Sem memorial, sem regras ou com o módulo desligado, as etapas voltam como vieram. Nunca falha a criação da OS.
    /// </summary>
    private async Task<List<FabricationStepDraft>> AdjustByMemorialAsync(ProductionOrder order, Guid projectItemId, Guid routingId, string routingName, List<FabricationStepDraft> steps,
        CancellationToken ct)
    {
        var routing = await ConfiguredRoutingAsync(projectItemId, steps, ct);
        if (routing is null)
        {
            return steps;
        }

        var (applied, changes) = MemorialRoutingRules.Apply(steps, routing, routingName);
        order.RoutingFromConfigurationRootId = routing.RootId;
        order.RoutingConfigurationRevision = routing.Revision;
        order.RoutingConfigurationChanges = MemorialRoutingRules.Serialize(changes);
        pendingRoutingNotices.Add((routing, routingId, routingName)); // o aviso sai depois do SaveChanges de quem chama
        return applied;
    }

    /// <summary>Avisos de letra ausente das OS montadas na criação; saem depois do SaveChanges, como os demais avisos.</summary>
    private readonly List<(ConfiguredRouting Routing, Guid RoutingId, string Name)> pendingRoutingNotices = [];

    private async Task FlushMissingRoutingNoticesAsync(CancellationToken ct)
    {
        var pending = pendingRoutingNotices.ToList();
        pendingRoutingNotices.Clear();
        foreach (var (routing, routingId, name) in pending)
        {
            await NotifyMissingRoutingCodesAsync(routing, routingId, name, ct);
        }
    }

    private async Task<ConfiguredRouting?> ConfiguredRoutingAsync(Guid projectItemId, List<FabricationStepDraft> steps, CancellationToken ct)
    {
        if (steps.Count == 0)
        {
            return null;
        }

        try
        {
            return await memorialRouting.RoutingAsync(projectItemId, MemorialRoutingRules.Inputs(steps), ct);
        }
#pragma warning disable CA1031 // CA 7: a OS nasce com o roteiro como ele é se o Configurador falhar.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>CA 10: quem edita o configurador recebe, uma vez por configurador, roteiro e letra, o aviso de regra de etapa que o roteiro não tem.</summary>
    private async Task NotifyMissingRoutingCodesAsync(ConfiguredRouting routing, Guid routingId, string routingName, CancellationToken ct)
    {
        if (routing.MissingCodes.Count == 0)
        {
            return;
        }

        var link = $"/app/configurador/modelos/{routing.ConfiguratorId}?aba=roteiro";
        foreach (var user in await users.UsersWithPermissionAsync("configurator.edit", ct))
        {
            foreach (var code in routing.MissingCodes)
            {
                await notifications.NotifyOnceAsync(user, "configurator.routing_step_missing", MemorialRoutingRules.MissingNotice(routingName, code, routing.ConfiguratorName), link,
                    $"routing-missing:{routing.ConfiguratorId:N}:{routingId:N}:{code}", ct);
            }
        }
    }

    /// <summary>
    /// A faixa das etapas (CFG-06 CA 8) e a ação "Aplicar o roteiro do memorial" (CA 9): a ação só aparece na OS aberta, sem etapa iniciada, com roteiro, e
    /// quando o memorial validado vigente do item tem regras de roteiro e ainda não foi aplicado (raiz e revisão) às etapas.
    /// </summary>
    public async Task<Result<FabricationMemorialRoutingView>> MemorialRoutingAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await Fabrication(db.ProductionOrders.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return InstallationOrderService.NotFound();
        }

        var changes = order.RoutingFromConfigurationRootId is null ? null : MemorialRoutingRules.Deserialize(order.RoutingConfigurationChanges);
        var applied = changes is not null;
        var label = changes is null ? null : $"{changes.Number}, rev. {changes.Revision}";
        MemorialRoutingPreview? preview = null;
        var steps = await db.ProductionOrderSteps.AsNoTracking().Where(s => s.OrderId == id).Select(s => s.Status).ToListAsync(cancellationToken);
        var editable = order.Status is not (ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled) && !FabricationRules.HasStarted(order.Status, steps);
        if (editable && order.ProjectItemId is { } projectItemId && order.RoutingTemplateId is { } routingId
            && (await routings.FindAsync([routingId], cancellationToken)) is [var routing])
        {
            var drafts = Drafts(routing);
            var configured = await ConfiguredRoutingAsync(projectItemId, drafts, cancellationToken);
            if (configured is not null && (configured.RootId != order.RoutingFromConfigurationRootId || configured.Revision != order.RoutingConfigurationRevision))
            {
                var (result, next) = MemorialRoutingRules.Apply(drafts, configured, routing.Name);
                preview = new MemorialRoutingPreview($"{configured.Number}, rev. {configured.Revision}", next.Removed, next.Changed, next.Warnings, result.Count, result.Sum(s => s.StandardHours));
            }
        }

        return new FabricationMemorialRoutingView(applied, label, changes?.Removed ?? [], changes?.Changed ?? [], changes?.Warnings ?? [], preview is not null, preview);
    }

    /// <summary>
    /// "Aplicar o roteiro do memorial" (CFG-06 CA 9): numa OS aberta e não iniciada, as etapas dão lugar às do roteiro da OS ajustadas pelo memorial validado
    /// vigente do item. Sem memorial com regras de roteiro: 409. Só as etapas mudam (nada de estoque, financeiro ou fiscal).
    /// </summary>
    public async Task<Result<FabricationOrderDetail>> ApplyMemorialRoutingAsync(Guid id, FabricationMemorialRoutingInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadEditableAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (order, current) = loaded.Value;
        if (order.ProjectItemId is not { } projectItemId || order.RoutingTemplateId is not { } routingId || (await routings.FindAsync([routingId], cancellationToken)) is not [var routing])
        {
            return Error.Conflict("memorial_routing_unavailable", "Esta OS não tem roteiro para ajustar pelo memorial.");
        }

        var drafts = Drafts(routing);
        var configured = await ConfiguredRoutingAsync(projectItemId, drafts, cancellationToken);
        if (configured is null)
        {
            return Error.Conflict("memorial_routing_unavailable", "O item desta OS não tem memorial validado com regras de roteiro.");
        }

        if (configured.RootId == order.RoutingFromConfigurationRootId && configured.Revision == order.RoutingConfigurationRevision)
        {
            return Error.Conflict("memorial_routing_unchanged", "O roteiro desta OS já segue o memorial vigente. Recarregue a tela.");
        }

        var (applied, changes) = MemorialRoutingRules.Apply(drafts, configured, routing.Name);
        order.RoutingFromConfigurationRootId = configured.RootId;
        order.RoutingConfigurationRevision = configured.Revision;
        order.RoutingConfigurationChanges = MemorialRoutingRules.Serialize(changes);
        await ReplaceStepsAsync(order, current, applied, cancellationToken);
        await board.ChangedAsync(order.Id, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await NotifyMissingRoutingCodesAsync(configured, routingId, routing.Name, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    private static List<FabricationStepDraft> Drafts(Engineering.Contracts.RoutingTemplateInfo routing) =>
        [.. routing.Steps.OrderBy(s => s.Sequence).Select(s => new FabricationStepDraft(null, s.Sequence, s.Name, s.Code, s.WorkCenterId, s.StandardHours, s.IsQualityStep, s.RequiresApproval,
            s.Checklist.OrderBy(c => c.Sequence).Select(c => c.Text).ToList()))];

    /// <summary>"Trocar roteiro" ou etapas regravadas do zero: a OS deixa de dizer que segue o memorial.</summary>
    private static void ClearMemorialRouting(ProductionOrder order)
    {
        order.RoutingFromConfigurationRootId = null;
        order.RoutingConfigurationRevision = null;
        order.RoutingConfigurationChanges = null;
    }
}
