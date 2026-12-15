using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Engineering.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.Production.Contracts;
using BemAqui.Production.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Production.Application;

/// <summary>
/// OS de fabricação (PRD-01): nasce do item do projeto (automática para equipamento, pelo botão para componente), com as etapas
/// copiadas do roteiro sugerido e editáveis até a primeira etapa começar. Mesma tabela da OS de instalação, sempre filtrada pelo
/// tipo. Projeto, item, produto, centro e roteiro são só ids, validados pelos contratos dos donos (ADR 0006).
/// </summary>
public sealed partial class FabricationOrderService(
    IProductionDb db, IProjects projects, IParties parties, IItems items, IWorkCenters workCenters, IRoutingTemplates routings, INumberSequence numbers,
    IPermissionChecker permissions, ICurrentUser currentUser, IUserDirectory users, INotificationService notifications, IEventPublisher events, TimeProvider clock,
    ProductionBoardNotifier board, LaborWorkflow labor, IBomGate bom, FinishedGoods goods, ContractChecklistSource contract,
    BemAqui.Configurator.Contracts.IConfigurationRouting memorialRouting)
{
    public const string Link = "/app/producao/os/";

    public async Task<FabricationOrderPage> ListAsync(FabricationListQuery query, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(page);
        var orders = Fabrication(db.ProductionOrders.AsNoTracking());
        orders = query.Situation switch
        {
            "aberta" => orders.Where(o => o.Status == ProductionOrderStatus.Open),
            "andamento" => orders.Where(o => o.Status == ProductionOrderStatus.InProgress || o.Status == ProductionOrderStatus.Paused || o.Status == ProductionOrderStatus.Quality),
            // PRD-06a1 CA 1: "Aguardando você" de quem conclui a OS.
            "pronta" => orders.Where(o => o.Status == ProductionOrderStatus.ReadyToComplete),
            "concluida" => orders.Where(o => o.Status == ProductionOrderStatus.Completed),
            "cancelada" => orders.Where(o => o.Status == ProductionOrderStatus.Cancelled),
            _ => orders,
        };
        if (query.ProjectId is { } projectId)
        {
            orders = orders.Where(o => o.ProjectId == projectId);
        }

        if (!string.IsNullOrWhiteSpace(query.Line))
        {
            var line = query.Line.Trim();
            var centers = (await workCenters.ActiveAsync(cancellationToken)).Where(c => string.Equals(c.Line, line, StringComparison.OrdinalIgnoreCase)).Select(c => c.Id).ToList();
            orders = orders.Where(o => db.ProductionOrderSteps.Any(s => s.OrderId == o.Id && s.WorkCenterId != null && centers.Contains(s.WorkCenterId.Value)));
        }

        // Cliente e atraso vêm do projeto (Commercial): filtra pelos projetos que têm OS de fabricação.
        if (query.PartyId is not null || query.Late)
        {
            var projectIds = await orders.Select(o => o.ProjectId).Distinct().ToListAsync(cancellationToken);
            var chosen = (await projects.FindManyAsync(projectIds, cancellationToken))
                .Where(p => (query.PartyId is not { } party || p.PartyId == party) && (!query.Late || p.PromisedDate < Today)).Select(p => p.Id).ToList();
            orders = orders.Where(o => chosen.Contains(o.ProjectId));
            if (query.Late)
            {
                orders = orders.Where(o => o.Status != ProductionOrderStatus.Completed && o.Status != ProductionOrderStatus.Cancelled);
            }
        }

        var total = await orders.CountAsync(cancellationToken);
        var rows = await orders.OrderBy(o => o.Priority).ThenByDescending(o => o.CreatedAt).Skip(page.Skip).Take(page.PageSize).ToListAsync(cancellationToken);
        var ids = rows.Select(o => o.Id).ToList();
        var steps = (await db.ProductionOrderSteps.AsNoTracking().Where(s => ids.Contains(s.OrderId)).OrderBy(s => s.Sequence)
            .Select(s => new { s.OrderId, s.Code, s.Name, s.Status }).ToListAsync(cancellationToken)).ToLookup(s => s.OrderId);
        var context = await ContextAsync(rows, cancellationToken);
        var parents = await ParentNumbersAsync(rows, cancellationToken);
        // PLN-01b CA 9: risco na lista pela mesma função do Kanban (previsão de entrega do projeto depois da prometida).
        var forecasts = await ProductionBoardService.ForecastsAsync(db, [.. rows.Select(o => o.ProjectId).Distinct()], cancellationToken);
        return new FabricationOrderPage(rows.Select(o =>
        {
            var project = context.Projects.GetValueOrDefault(o.ProjectId);
            var item = context.Items.GetValueOrDefault(o.ProjectItemId.GetValueOrDefault());
            var mine = steps[o.Id].ToList();
            var assessment = ProductionOrderRisk.Evaluate(project?.PromisedDate, forecasts.GetValueOrDefault(o.ProjectId), Today, o.Status);
            return new FabricationOrderSummary(
                o.Id, o.Number, o.Status, o.ProjectId, project?.Number ?? string.Empty, project?.Name ?? string.Empty, project?.PartyId ?? Guid.Empty,
                project is null ? string.Empty : context.Parties.GetValueOrDefault(project.PartyId, string.Empty), o.ProjectItemId.GetValueOrDefault(),
                Description(o, item, parents), o.ProductId is { } product ? context.Products.GetValueOrDefault(product)?.Name : null, o.Quantity.GetValueOrDefault(), project?.PromisedDate,
                assessment.DelayDays, mine.Select(s => s.Code ?? string.Empty).ToList(), mine.Select(s => s.Name).ToList(),
                FabricationRules.CurrentIndex(mine.Select(s => s.Status).ToList()), mine.Count == 0, assessment.Risk, o.ParentOrderId,
                o.ParentOrderId is { } parent ? parents.GetValueOrDefault(parent) : null);
        }).ToList(), page.Page, page.PageSize, total);
    }

    public async Task<Result<FabricationOrderDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await Fabrication(db.ProductionOrders.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return InstallationOrderService.NotFound();
        }

        var steps = await db.ProductionOrderSteps.AsNoTracking().Where(s => s.OrderId == id).OrderBy(s => s.Sequence).ToListAsync(cancellationToken);
        var stepIds = steps.Select(s => s.Id).ToList();
        // PRD-05 CA 7: o checklist de cada etapa é o da tentativa dela (as tentativas anteriores da qualidade ficam na aba Qualidade).
        var attempts = steps.ToDictionary(s => s.Id, s => s.Attempt);
        var checklist = (await db.ProductionOrderChecklist.AsNoTracking().Where(c => c.OrderId == id && c.StepId != null).OrderBy(c => c.Sequence).ToListAsync(cancellationToken))
            .Where(c => attempts.GetValueOrDefault(c.StepId!.Value) == c.Attempt).ToLookup(c => c.StepId!.Value);
        var openNc = await db.NonConformities.AsNoTracking().CountAsync(n => n.OrderId == id && n.Status != NonConformityStatus.Closed, cancellationToken);
        var centers = (await workCenters.FindAsync(steps.Where(s => s.WorkCenterId is not null).Select(s => s.WorkCenterId!.Value).Distinct().ToList(), cancellationToken))
            .ToDictionary(c => c.Id);
        var context = await ContextAsync([order], cancellationToken);
        var parents = await ParentNumbersAsync([order], cancellationToken);
        var project = context.Projects.GetValueOrDefault(order.ProjectId);
        var item = context.Items.GetValueOrDefault(order.ProjectItemId.GetValueOrDefault());
        var product = order.ProductId is { } productId ? context.Products.GetValueOrDefault(productId) : null;
        var routing = order.RoutingTemplateId is { } routingId && await routings.FindAsync([routingId], cancellationToken) is [var template, ..] ? template : null;
        var applied = await LaborReader.AppliedMinutesAsync(db, stepIds, clock.GetUtcNow(), cancellationToken);
        // Motivo da pausa só quando todos os apontamentos abertos da etapa estão em pausa (a mesma regra do Kanban). Só leitura.
        var open = await LaborReader.OpenByStepAsync(db, stepIds, cancellationToken);
        string? PausedReason(Guid stepId) =>
            open[stepId].ToList() is { Count: > 0 } onStep && onStep.All(e => e.Paused is not null) ? ShopfloorService.PauseLabel(onStep[0].Paused!.Value) : null;
        // PRD-06a1 CA 4 e 12: o motivo do botão "Concluir OS" desabilitado, quem concluiu e o último estorno.
        // PRD-06a2 CA 1: sem o item de estoque do produto, o botão também fica desabilitado com o motivo.
        var blocker = order.Status is ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled ? null
            : await CompletionBlockerAsync(order, cancellationToken) ?? goods.ProductBlocker(order);
        var completedBy = order.Status == ProductionOrderStatus.Completed && order.CompletedBy is { } completer ? await users.DisplayNameAsync(completer, cancellationToken) : null;
        var reversedBy = order.CompletionReversedBy is { } reverser ? await users.DisplayNameAsync(reverser, cancellationToken) : null;
        var views = steps.Select(s => new FabricationStepView(
            s.Id, s.Sequence, s.Code ?? string.Empty, s.Name, s.WorkCenterId, s.WorkCenterId is { } c ? centers.GetValueOrDefault(c)?.Name : null,
            s.WorkCenterId is { } l ? centers.GetValueOrDefault(l)?.Line : null, s.StandardHours.GetValueOrDefault(), s.Status ?? ProductionStepStatus.Waiting, s.IsQualityStep,
            s.RequiresApproval, checklist[s.Id].Where(x => x.Origin != ChecklistItemOrigin.Contract).Select(x => x.Text).ToList(), LaborRules.Hours(applied.GetValueOrDefault(s.Id)),
            s.AwaitingApprovalSince is not null, s.SelfApproved, s.SelfInspection, PausedReason(s.Id),
            checklist[s.Id].Where(x => x.Origin == ChecklistItemOrigin.Contract).Select(x => new FabricationContractCheck(x.Id, x.Text, x.DiffersFromContract)).ToList())).ToList();
        var contractInfo = await ContractInfoAsync(order, steps, checklist.SelectMany(g => g).Where(c => c.Origin == ChecklistItemOrigin.Contract).ToList(), cancellationToken);
        return new FabricationOrderDetail(
            order.Id, order.Number, order.Status, order.ProjectId, project?.Number ?? string.Empty, project?.Name ?? string.Empty, project?.PartyId ?? Guid.Empty,
            project is null ? string.Empty : context.Parties.GetValueOrDefault(project.PartyId, string.Empty), project?.PromisedDate, order.ProjectItemId.GetValueOrDefault(),
            Description(order, item, parents), order.ProductId, product?.Code, product?.Name, order.Quantity.GetValueOrDefault(), order.Priority, order.RoutingTemplateId, routing?.Name,
            views, views.Sum(s => s.StandardHours), FabricationRules.CurrentIndex(steps.Select(s => s.Status).ToList()), FabricationRules.HasStarted(order.Status, steps.Select(s => s.Status)),
            DelayDays(order.Status, project?.PromisedDate), order.CancelReason, order.CancelledAt, order.CreatedAt, order.Version, order.QualityAttempt, order.SelfInspection,
            QualityRules.ReadyToComplete(steps.Select(s => s.Status)) && order.Status is not (ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled), openNc,
            order.Status == ProductionOrderStatus.Completed ? order.ActualEnd : null, completedBy, blocker, order.CompletionReversedAt, reversedBy, order.CompletionReversalReason,
            order.EntryMovementId, order.Status == ProductionOrderStatus.Completed && order.CompletedWithoutStock, contractInfo, order.ParentOrderId,
            order.ParentOrderId is { } parent ? parents.GetValueOrDefault(parent) : null);
    }

    /// <summary>
    /// CFG-04c CA 3 e pontos em aberto: o memorial de origem dos itens, a ação "Trazer a conferência do contrato" (só OS não iniciada, com etapa de qualidade e memorial
    /// com itens) e os avisos (OS iniciada sem a conferência; memorial com revisão mais nova que o checklist). Sem memorial nem itens, nada aparece.
    /// </summary>
    private async Task<FabricationContractInfo?> ContractInfoAsync(ProductionOrder order, List<ProductionOrderStep> steps, List<ProductionOrderChecklistItem> rows, CancellationToken ct)
    {
        var closed = order.Status is ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled;
        var memorial = closed || order.ProjectItemId is null ? null : await contract.ForProjectItemAsync(order.ProjectItemId, ct);
        if (rows.Count == 0 && memorial is null)
        {
            return null;
        }

        var labels = await contract.LabelsAsync(rows.Select(r => r.ConfigurationId), ct);
        var label = rows.Select(r => r.ConfigurationId).FirstOrDefault(i => i is not null) is { } first ? labels.GetValueOrDefault(first) : null;
        var started = FabricationRules.HasStarted(order.Status, steps.Select(s => s.Status));
        var hasQuality = steps.Any(s => s.IsQualityStep);
        var canBring = memorial is not null && !started && hasQuality && (rows.Count == 0 || rows.Any(r => r.ConfigurationId != memorial.ConfigurationId));
        string? notice = null;
        if (memorial is not null && started && rows.Count == 0)
        {
            notice = "A OS já começou: a conferência do contrato não entra mais no checklist.";
        }
        else if (memorial is not null && started && rows.Any(r => r.ConfigurationId != memorial.ConfigurationId))
        {
            notice = "O memorial tem revisão mais nova que o checklist.";
        }

        return new FabricationContractInfo(label ?? (memorial is null ? null : $"{memorial.Number} (revisão {memorial.Revision})"), canBring, notice);
    }

    /// <summary>Números das OS de origem das OS de conjunto (CFG-05b, ADR 0061 §5, linha 1).</summary>
    private async Task<Dictionary<Guid, string>> ParentNumbersAsync(IReadOnlyCollection<ProductionOrder> orders, CancellationToken ct)
    {
        var ids = orders.Where(o => o.ParentOrderId != null).Select(o => o.ParentOrderId!.Value).Distinct().ToList();
        return ids.Count == 0 ? [] : await db.ProductionOrders.AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Number, ct);
    }

    /// <summary>Descrição da OS: a do item de projeto; na OS do conjunto, "Conjunto da OS-…" (o nome do produto vem ao lado).</summary>
    private static string Description(ProductionOrder order, ProjectItemInfo? item, Dictionary<Guid, string> parents) =>
        order.ParentOrderId is { } parent ? ComponentOrderRules.ParentLabel(parents.GetValueOrDefault(parent, "OS")) : item?.Description ?? string.Empty;

    /// <summary>Projetos, clientes, itens do projeto e produtos das OS, de uma vez por contrato.</summary>
    private async Task<(Dictionary<Guid, ProjectSummary> Projects, Dictionary<Guid, string> Parties, Dictionary<Guid, ProjectItemInfo> Items, Dictionary<Guid, ItemSummary> Products)> ContextAsync(
        IReadOnlyCollection<ProductionOrder> orders, CancellationToken ct)
    {
        var byProject = (await projects.FindManyAsync(orders.Select(o => o.ProjectId).Distinct().ToList(), ct)).ToDictionary(p => p.Id);
        var names = (await parties.FindManyAsync(byProject.Values.Select(p => p.PartyId).Distinct().ToList(), ct)).ToDictionary(p => p.Id, p => p.TradeName ?? p.LegalName);
        var projectItems = (await projects.FindItemsAsync(orders.Where(o => o.ProjectItemId is not null).Select(o => o.ProjectItemId!.Value).Distinct().ToList(), ct)).ToDictionary(i => i.Id);
        var products = (await items.FindAsync(orders.Where(o => o.ProductId is not null).Select(o => o.ProductId!.Value).Distinct().ToList(), ct)).ToDictionary(i => i.Id);
        return (byProject, names, projectItems, products);
    }

    /// <summary>Dias de atraso pela regra única do Kanban (PRD-02 CA 4).</summary>
    private int? DelayDays(ProductionOrderStatus status, DateOnly? promised) => ProductionOrderRisk.Evaluate(promised, null, Today, status).DelayDays;

    private static IQueryable<ProductionOrder> Fabrication(IQueryable<ProductionOrder> orders) => orders.Where(o => o.Type == ProductionOrderType.Fabrication);

    private DateOnly Today => BusinessTime.Today(clock);
}