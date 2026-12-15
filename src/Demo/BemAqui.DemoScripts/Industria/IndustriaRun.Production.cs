using BemAqui.BuildingBlocks.Paging;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Engineering.Application;
using BemAqui.Inventory.Application;
using BemAqui.Production.Application;
using BemAqui.Production.Domain;

namespace BemAqui.DemoScripts.Industria;

internal sealed partial class IndustriaRun
{
    /// <summary>Minutos de trabalho por dia de cada operador: 07:00–11:00 e 12:00–16:00.</summary>
    private const int WorkMinutes = 480;

    private const int MorningMinutes = 240;

    /// <summary>Um apontamento planejado do dia: o minuto de trabalho (0 = 07:00), a ordem de criação (desempate), quem e o quê.</summary>
    private sealed record ShopEvent(int Minute, int Seq, string Email, string What, Func<Task<BemAqui.SharedKernel.Error?>> Action);

    /// <summary>Etapa no planejamento do dia.</summary>
    private sealed class PlanStep
    {
        public required Guid Id { get; init; }

        public required string Code { get; init; }

        public required Guid? Center { get; init; }

        public required bool Quality { get; init; }

        public required int Remaining { get; set; }

        public required int Index { get; init; }

        public required PlanOrder Order { get; init; }

        /// <summary>Minuto em que fica pronta hoje (0 = já estava pronta de manhã); null = ainda esperando a anterior.</summary>
        public int? ReadyAt { get; set; }

        public bool Taken { get; set; }
    }

    private sealed class PlanOrder
    {
        public required FabricationOrderDetail Detail { get; init; }

        public required DemoDeal Deal { get; init; }

        public List<PlanStep> Steps { get; } = [];
    }

    private sealed class PlanOperator
    {
        public required string Email { get; init; }

        public required Guid Center { get; init; }

        public int Clock { get; set; }

        public PlanStep? Current { get; set; }

        /// <summary>A etapa veio pausada de ontem (fim de turno): começa o dia com "Retomar".</summary>
        public bool CarriedOver { get; set; }
    }

    private static (int Hour, int Minute) Wall(int minute) => minute < MorningMinutes ? (7 + (minute / 60), minute % 60) : (12 + ((minute - MorningMinutes) / 60), (minute - MorningMinutes) % 60);

    /// <summary>Contratos com o projeto do nome da obra, para ligar a OS à história.</summary>
    private static DemoDeal? DealOfProject(string projectName) => IndustriaData.Deals.FirstOrDefault(d => d.ProjectName == projectName);

    /// <summary>
    /// Engenharia do contrato (CA 5): no dia seguinte à assinatura, as OS dos conjuntos e as BOM de cada OS (o memorial do equipamento e a estrutura dos
    /// conjuntos); no outro dia, a liberação das BOM, menos no MZ-2, que fica na engenharia.
    /// </summary>
    private async Task EngineeringDayAsync(int at)
    {
        foreach (var deal in IndustriaData.Deals.Where(d => d.Outcome == QuoteOutcome.Contract))
        {
            if (at == deal.DecisionDay + 1)
            {
                day.At(8, 0);
                await GenerateComponentOrdersAsync(deal);
                await DraftBomsAsync(deal);
            }

            if (at == deal.DecisionDay + 2 && deal.FabricationFrom < 900)
            {
                day.At(8, 30);
                await ReleaseBomsAsync(deal);
            }
        }
    }

    private async Task<IReadOnlyList<FabricationOrderDetail>> OrdersOfAsync(Guid projectId)
    {
        var fabrication = Get<FabricationOrderService>();
        var page = await fabrication.ListAsync(new FabricationListQuery(projectId, null, null, null, false), new PageRequest(1, PageRequest.MaxPageSize), ct);
        var list = new List<FabricationOrderDetail>();
        foreach (var summary in page.Items.Where(o => o.Status != ProductionOrderStatus.Cancelled).OrderBy(o => o.Number, StringComparer.Ordinal))
        {
            list.Add(Ok(await fabrication.GetAsync(summary.Id, ct), "OS " + summary.Number));
        }

        return list;
    }

    private async Task GenerateComponentOrdersAsync(DemoDeal deal)
    {
        As(IndustriaData.Production);
        var project = await ProjectOfAsync(deal) ?? throw new InvalidOperationException("Roteiro da indústria: projeto não encontrado para " + deal.Key);
        var detail = Ok(await Get<ProjectService>().GetAsync(project.Id, ct), "projeto " + deal.Key);
        var items = await ItemsAsync();
        var components = IndustriaData.Components.Select(c => items[c.Code].Id).ToHashSet();
        var fabrication = Get<FabricationOrderService>();
        var existing = (await OrdersOfAsync(project.Id)).Select(o => o.ProjectItemId).ToHashSet();
        foreach (var item in detail.Items.Where(i => i.ItemId is { } id && components.Contains(id) && !existing.Contains(i.Id)))
        {
            Ok(await fabrication.GenerateAsync(new FabricationGenerateInput(item.Id), ct), $"OS do conjunto {item.Description} ({deal.Key})");
        }
    }

    /// <summary>Material por unidade da OS: o do configurador no equipamento, a estrutura no conjunto.</summary>
    private static IReadOnlyList<(string Item, decimal Qty)> BomOf(DemoDeal deal, string? productCode) =>
        productCode is "PC-STD" or "MZ-STD" ? IndustriaData.EquipmentMaterial(deal.Configurator, deal.Answers) : IndustriaData.Component(productCode!).Bom;

    private async Task DraftBomsAsync(DemoDeal deal)
    {
        As(IndustriaData.Owner);
        var project = await ProjectOfAsync(deal);
        var boms = Get<BomService>();
        var items = await ItemsAsync();
        foreach (var order in await OrdersOfAsync(project!.Id))
        {
            var created = await boms.CreateAsync(new BomCreateInput(order.Id, null), ct);
            if (created.IsFailure)
            {
                Note($"BOM da {order.Number}", created.Error);
                continue;
            }

            var lines = BomOf(deal, order.ProductCode).Select(l => new BomLineInput(null, items[l.Item].Id, l.Qty, null, 0m, null)).ToList();
            Ok(await boms.SaveAsync(created.Value.Id, new BomUpdate(lines, created.Value.Version), ct), $"linhas da BOM da {order.Number}");
        }
    }

    private async Task ReleaseBomsAsync(DemoDeal deal)
    {
        As(IndustriaData.Owner);
        var project = await ProjectOfAsync(deal);
        var boms = Get<BomService>();
        foreach (var order in await OrdersOfAsync(project!.Id))
        {
            var view = await boms.GetOrderAsync(order.Id, ct);
            if (view.IsFailure || view.Value.Draft is not { } draft)
            {
                Note($"BOM em rascunho da {order.Number}", view.Error);
                continue;
            }

            Ok(await boms.ReleaseAsync(draft.Id, new BomVersionInput(draft.Version), ct), $"liberação da BOM da {order.Number}");
        }
    }

    /// <summary>
    /// O chão de fábrica de um dia útil (CA 6): o almoxarifado baixa o material reservado das OS que estão na janela, cada operador aponta as etapas do
    /// posto dele pelo app (iniciar, pausar no almoço e no fim do turno, retomar, finalizar), o supervisor inspeciona o teste e conclui as OS prontas.
    /// </summary>
    private async Task ProductionDayAsync(int at)
    {
        var plan = new List<PlanOrder>();
        foreach (var deal in IndustriaData.Deals.Where(d => d.Outcome == QuoteOutcome.Contract && at >= d.FabricationFrom))
        {
            if (await ProjectOfAsync(deal) is not { } project)
            {
                continue;
            }

            foreach (var order in await OrdersOfAsync(project.Id))
            {
                if (order.Status is ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled)
                {
                    continue;
                }

                plan.Add(BuildPlan(order, deal));
            }
        }

        if (plan.Count == 0)
        {
            return;
        }

        day.At(7, 0);
        await IssueMaterialAsync(plan);
        var operators = await OperatorsAsync(plan);
        var events = PlanShopfloor(plan, operators);
        events.AddRange(PlanQuality(plan));
        foreach (var e in events.OrderBy(e => e.Minute).ThenBy(e => e.Seq))
        {
            var (hour, minute) = Wall(e.Minute);
            day.At(hour, minute);
            As(e.Email);
            if (await e.Action() is { } error)
            {
                Note(e.What, error);
            }
        }

        day.At(16, 30);
        await CompleteReadyOrdersAsync(plan);
    }

    private static PlanOrder BuildPlan(FabricationOrderDetail order, DemoDeal deal)
    {
        var planned = new PlanOrder { Detail = order, Deal = deal };
        var steps = order.Steps.OrderBy(s => s.Sequence).ToList();
        for (var i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (s.Status == ProductionStepStatus.Done)
            {
                continue;
            }

            // No retrabalho, as etapas da pintura ao teste valem de novo a cada tentativa (o apontado soma as tentativas).
            var attempts = deal.Rework && i >= 3 && i <= 5 ? order.QualityAttempt : 1;
            var target = s.StandardHours * LaborFactor(order.Number, s.Code, deal) * attempts;
            var remaining = (int)Math.Ceiling((target - s.AppliedHours) * 60m);
            planned.Steps.Add(new PlanStep
            {
                Id = s.Id, Code = s.Code, Center = s.WorkCenterId, Quality = s.IsQualityStep, Remaining = Math.Max(remaining, 15), Index = i, Order = planned,
                ReadyAt = s.Status is ProductionStepStatus.Ready or ProductionStepStatus.InProgress or ProductionStepStatus.Paused ? 0 : null,
                Taken = s.Status is ProductionStepStatus.InProgress or ProductionStepStatus.Paused,
            });
        }

        return planned;
    }

    /// <summary>
    /// Quanto a etapa leva de verdade em relação ao padrão, estável pela OS e pela etapa (o sorteio do dia mudaria a cada dia): de -3% a +7%; no PC-2, a solda
    /// e a montagem do equipamento estouram (o aço mais grosso da revisão do projeto).
    /// </summary>
    private static decimal LaborFactor(string orderNumber, string code, DemoDeal deal)
    {
        unchecked
        {
            var hash = 23;
            foreach (var c in orderNumber + code)
            {
                hash = (hash * 31) + c;
            }

            var factor = 1m + ((Math.Abs(hash % 11) - 3) / 100m);
            return deal.Rework && code is "S" or "M" ? factor + IndustriaData.Pc2LaborOverrun : factor;
        }
    }

    private async Task<List<PlanOperator>> OperatorsAsync(List<PlanOrder> plan)
    {
        var centers = (await Get<WorkCenterService>().ListAsync(new WorkCenterListQuery(null, false), new PageRequest(1, 50), ct)).Items.ToDictionary(c => c.Name, c => c.Id, StringComparer.Ordinal);
        var shopfloor = Get<ShopfloorService>();
        var operators = new List<PlanOperator>();
        var steps = plan.SelectMany(o => o.Steps).ToDictionary(s => s.Id);
        foreach (var employee in IndustriaData.Employees.Where(e => e.UserEmail?.StartsWith("operador", StringComparison.Ordinal) == true))
        {
            var center = IndustriaData.Positions.First(p => p.Name == employee.Position).Center!;
            var op = new PlanOperator { Email = employee.UserEmail!, Center = centers[center] };
            As(op.Email);
            var queue = await shopfloor.QueueAsync(ct);
            if (queue.IsSuccess && queue.Value.Current is { } current && steps.TryGetValue(current.StepId, out var mine))
            {
                op.Current = mine;
                mine.Taken = true;
                op.CarriedOver = current.Status == ProductionStepStatus.Paused;
            }

            operators.Add(op);
        }

        return operators;
    }

    /// <summary>
    /// O plano do dia, guloso pela prioridade (data prometida): o operador mais cedo livre pega a etapa pronta do posto dele (ou a que vai ficar pronta
    /// primeiro hoje), trabalha até terminar ou até o fim do turno, com a pausa do almoço; a etapa seguinte da OS fica pronta na hora em que esta termina.
    /// </summary>
    private List<ShopEvent> PlanShopfloor(List<PlanOrder> plan, List<PlanOperator> operators)
    {
        var shopfloor = Get<ShopfloorService>();
        var events = new List<ShopEvent>();
        var seq = 0;
        void Add(int minute, PlanOperator op, string what, Func<Task<BemAqui.SharedKernel.Error?>> action) => events.Add(new ShopEvent(minute, seq++, op.Email, what, action));
        static async Task<BemAqui.SharedKernel.Error?> Run<T>(Task<BemAqui.SharedKernel.Result<T>> call) => (await call).Error;

        var priority = plan.OrderBy(o => o.Detail.PromisedDate ?? DateOnly.MaxValue).ThenBy(o => o.Detail.Number, StringComparer.Ordinal).ToList();
        while (true)
        {
            var op = operators.Where(o => o.Clock < WorkMinutes).OrderBy(o => o.Clock).ThenBy(o => o.Email, StringComparer.Ordinal).FirstOrDefault();
            if (op is null)
            {
                break;
            }

            if (op.Current is { } step)
            {
                var stepId = step.Id;
                var label = $"{step.Order.Detail.Number} etapa {step.Code}";
                if (op.CarriedOver)
                {
                    Add(op.Clock, op, "retomar " + label, () => Run(shopfloor.ResumeAsync(stepId, ct)));
                    op.CarriedOver = false;
                }

                var end = Math.Min(op.Clock + step.Remaining, WorkMinutes);
                if (op.Clock < MorningMinutes && end > MorningMinutes)
                {
                    Add(MorningMinutes, op, "pausa do almoço " + label, () => Run(shopfloor.PauseAsync(stepId, new ShopfloorPauseInput(PauseReason.Break, null), ct)));
                    Add(MorningMinutes, op, "volta do almoço " + label, () => Run(shopfloor.ResumeAsync(stepId, ct)));
                }

                step.Remaining -= end - op.Clock;
                if (step.Remaining <= 0)
                {
                    Add(end, op, "finalizar " + label, () => Run(shopfloor.FinishAsync(stepId, new ShopfloorFinishInput(false), ct)));
                    step.Order.Steps.Remove(step);
                    if (step.Order.Steps.FirstOrDefault() is { } next)
                    {
                        next.ReadyAt = end;
                    }

                    op.Current = null;
                }
                else
                {
                    Add(end, op, "fim do turno " + label, () => Run(shopfloor.PauseAsync(stepId, new ShopfloorPauseInput(PauseReason.EndOfShift, null), ct)));
                }

                op.Clock = end;
                continue;
            }

            // A próxima etapa do posto: a primeira etapa não concluída de cada OS, pronta (ou que vai ficar pronta hoje), fora a de qualidade.
            var candidate = priority
                .Select(o => o.Steps.FirstOrDefault())
                .Where(s => s is { Quality: false, Taken: false, ReadyAt: not null } && s.Center == op.Center && s.ReadyAt < WorkMinutes - 30)
                .Select(s => s!)
                .OrderBy(s => Math.Max(s.ReadyAt!.Value, op.Clock))
                .FirstOrDefault();
            if (candidate is null)
            {
                op.Clock = WorkMinutes;
                continue;
            }

            var start = Math.Max(candidate.ReadyAt!.Value, op.Clock);
            if (start >= MorningMinutes - 15 && start < MorningMinutes)
            {
                start = MorningMinutes;
            }

            var id = candidate.Id;
            candidate.Taken = true;
            Add(start, op, $"iniciar {candidate.Order.Detail.Number} etapa {candidate.Code}", () => Run(shopfloor.StartAsync(id, ct)));
            op.Clock = start;
            op.Current = candidate;
        }

        return events;
    }

    /// <summary>
    /// O teste (etapa de qualidade) pelo supervisor, que não aponta nenhuma outra etapa (segregação): começa quando a etapa fica pronta e cabe no turno,
    /// marca o checklist e aprova; no PC-2, a primeira tentativa reprova a pintura e volta à etapa P, com a tinta da repintura baixada acima da BOM.
    /// </summary>
    private IEnumerable<ShopEvent> PlanQuality(List<PlanOrder> plan)
    {
        var quality = Get<QualityService>();
        var clock = 0;
        var seq = 100_000;
        foreach (var order in plan.OrderBy(o => o.Detail.PromisedDate ?? DateOnly.MaxValue).ThenBy(o => o.Detail.Number, StringComparer.Ordinal))
        {
            // O teste começa quando a etapa anterior terminou (de manhã ou hoje, no plano dos operadores) e cabe no turno.
            if (order.Steps.FirstOrDefault() is not { Quality: true, Taken: false, ReadyAt: { } readyAt } step)
            {
                continue;
            }

            // O teste não tem pausa: o que atravessa o almoço segue direto (o apontado é a hora de relógio), então termina uma hora de trabalho antes no plano.
            var start = Math.Max(clock, readyAt);
            var wallEnd = start + step.Remaining;
            var end = start >= MorningMinutes || wallEnd <= MorningMinutes ? wallEnd : Math.Max(MorningMinutes, wallEnd - 60);
            if (end > WorkMinutes)
            {
                continue;
            }

            var stepId = step.Id;
            var orderId = order.Detail.Id;
            var reject = order.Deal.Rework && order.Detail.QualityAttempt == 1 && order.Detail.ProductCode is "PC-STD";
            var label = $"teste da {order.Detail.Number}";
            yield return new ShopEvent(start, seq++, IndustriaData.Production, "iniciar " + label, async () => (await quality.StartAsync(stepId, ct)).Error);
            yield return new ShopEvent(end, seq++, IndustriaData.Production, (reject ? "reprovar " : "aprovar ") + label, () => DecideQualityAsync(orderId, stepId, reject));
            clock = end;
        }
    }

    private async Task<BemAqui.SharedKernel.Error?> DecideQualityAsync(Guid orderId, Guid stepId, bool reject)
    {
        var quality = Get<QualityService>();
        var detail = await quality.GetAsync(stepId, ct);
        if (detail.IsFailure)
        {
            return detail.Error;
        }

        foreach (var item in detail.Value.Checklist.Where(c => c.Result is null))
        {
            var result = reject && item.Text.StartsWith("Acabamento", StringComparison.Ordinal) ? BemAqui.Production.Domain.ChecklistResult.NonConforming : BemAqui.Production.Domain.ChecklistResult.Done;
            if ((await quality.MarkAsync(stepId, item.Id, new QualityChecklistInput(result), ct)).Error is { } marked)
            {
                return marked;
            }
        }

        var order = Ok(await Get<FabricationOrderService>().GetAsync(orderId, ct), "OS do teste");
        if (!reject)
        {
            return (await quality.ApproveAsync(stepId, new QualityApproveInput(order.Version), ct)).Error;
        }

        var painting = order.Steps.First(s => s.Code == "P").Id;
        var rejected = await quality.RejectAsync(stepId, new QualityRejectInput(
            "Película de tinta abaixo da espessura e escorrimento na torre.", "Diluição fora da especificação na aplicação.", "Lixar, repintar e repetir o teste de carga.",
            day.UserId(IndustriaData.Production), painting, order.Version), ct);
        if (rejected.IsFailure)
        {
            return rejected.Error;
        }

        await IssueReworkMaterialAsync(order);
        return null;
    }

    /// <summary>A tinta e o fundo da repintura, acima da BOM (com o motivo); acima do limite do almoxarifado, o dono aprova.</summary>
    private async Task IssueReworkMaterialAsync(FabricationOrderDetail order)
    {
        As(IndustriaData.Stock);
        var requisitions = Get<MaterialRequisitionService>();
        var draft = Ok(await requisitions.DraftAsync(order.Id, ct), "requisição da repintura");
        var location = (draft.Lines.Count > 0 ? draft.Lines[0].LocationId : (Guid?)null) ?? await DefaultLocationAsync();
        var deal = DealOfProject(order.ProjectName)!;
        var material = IndustriaData.EquipmentMaterial(deal.Configurator, deal.Answers).Where(l => l.Item is "TINTA-EP" or "PRIMER").ToList();
        var lines = new List<RequisitionLineInput>();
        foreach (var (code, qty) in material)
        {
            lines.Add(new RequisitionLineInput(null, await ItemAsync(code), location, null, qty, "Repintura da torre após a reprovação no teste (NC da qualidade)."));
        }

        var issued = await requisitions.IssueAsync(order.Id, new RequisitionInput(lines), ct);
        if (issued.IsFailure)
        {
            Note("material da repintura", issued.Error);
            return;
        }

        if (issued.Value.Status == BemAqui.Inventory.Domain.MaterialRequisitionStatus.PendingApproval)
        {
            As(IndustriaData.Owner);
            var approved = await requisitions.ApproveAsync(issued.Value.Id, new RequisitionDecisionInput("Repintura aprovada: custo do retrabalho do PC-2.", issued.Value.Version), ct);
            if (approved.IsFailure)
            {
                Note("aprovação do material da repintura", approved.Error);
            }
        }

        As(IndustriaData.Production);
    }

    private async Task<Guid> DefaultLocationAsync()
    {
        var list = await Get<LocationService>().ListAsync(new LocationListQuery(null, false), new PageRequest(1, PageRequest.MaxPageSize), ct);
        return list.Items.First(l => l.IsDefault).Id;
    }

    /// <summary>O almoxarifado baixa para a OS o que já está reservado para ela (o aço chega com a compra do projeto e vai sendo baixado).</summary>
    private async Task IssueMaterialAsync(List<PlanOrder> plan)
    {
        As(IndustriaData.Stock);
        var requisitions = Get<MaterialRequisitionService>();
        var onHand = new Dictionary<(Guid Item, Guid Location), decimal>();
        foreach (var order in plan)
        {
            var draft = await requisitions.DraftAsync(order.Detail.Id, ct);
            if (order.Deal.Rework && order.Detail.ProductCode is "PC-STD" or "TOR")
            {
                IndustriaScript.Diagnostics.Enqueue(draft.IsFailure ? $"{day.Date:MM-dd} baixa {order.Detail.Number}: {draft.Error!.Message}" : string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"{day.Date:MM-dd} baixa {order.Detail.Number}: BOM {draft.Value.BomReleased} fechada {draft.Value.OrderClosed} linhas {draft.Value.Lines.Count} com reserva {draft.Value.Lines.Count(l => l.ReservationId is not null)} reservado {draft.Value.Lines.Sum(l => l.Reserved):0.#} prateleira {draft.Value.Lines.Sum(l => l.OnHand):0.#}"));
            }

            if (draft.IsFailure || !draft.Value.BomReleased || draft.Value.OrderClosed)
            {
                continue;
            }

            // O disponível fica negativo quando as reservas de vários projetos passam do saldo (o aço chega por projeto): baixa o que tem na prateleira.
            var lines = new List<RequisitionLineInput>();
            foreach (var l in draft.Value.Lines.Where(l => l.ReservationId is not null && l.Reserved > 0))
            {
                var key = (l.ItemId, l.LocationId);
                var shelf = onHand.TryGetValue(key, out var left) ? left : l.OnHand;
                var qty = Math.Min(l.Reserved, shelf);
                if (qty > 0)
                {
                    lines.Add(new RequisitionLineInput(l.ReservationId, l.ItemId, l.LocationId, null, qty, null));
                    onHand[key] = shelf - qty;
                }
            }

            if (lines.Count == 0)
            {
                continue;
            }

            var issued = await requisitions.IssueAsync(order.Detail.Id, new RequisitionInput(lines), ct);
            if (issued.IsFailure)
            {
                Note("baixa de material da " + order.Detail.Number, issued.Error);
            }
        }
    }

    /// <summary>"Concluir OS" pelo supervisor (production.approve): o produto entra no estoque pelo custo apurado.</summary>
    private async Task CompleteReadyOrdersAsync(List<PlanOrder> plan)
    {
        As(IndustriaData.Production);
        var fabrication = Get<FabricationOrderService>();
        var location = await DefaultLocationAsync();
        foreach (var order in plan)
        {
            var current = Ok(await fabrication.GetAsync(order.Detail.Id, ct), "OS " + order.Detail.Number);
            if (current.Status != ProductionOrderStatus.ReadyToComplete && !current.ReadyToComplete)
            {
                continue;
            }

            var completed = await fabrication.CompleteOrderAsync(current.Id, new CompleteOrderInput(current.Version, location, null, true), ct);
            if (completed.IsFailure)
            {
                Note("conclusão da " + current.Number, completed.Error);
            }
        }
    }

    /// <summary>Na manhã da vitrine, quem parou no fim do turno retoma a etapa (o app do operador abre com a etapa em andamento).</summary>
    private async Task ResumeShopfloorAsync()
    {
        var shopfloor = Get<ShopfloorService>();
        foreach (var employee in IndustriaData.Employees.Where(e => e.UserEmail?.StartsWith("operador", StringComparison.Ordinal) == true))
        {
            As(employee.UserEmail!);
            var queue = await shopfloor.QueueAsync(ct);
            if (queue.IsSuccess && queue.Value.Current is { Status: ProductionStepStatus.Paused } current)
            {
                var resumed = await shopfloor.ResumeAsync(current.StepId, ct);
                if (resumed.IsFailure)
                {
                    Note("retomada da etapa " + current.StepCode, resumed.Error);
                }
            }
        }
    }

    /// <summary>Recalcula o plano de capacidade com a carga do dia (a tela de capacidade lê o plano gravado).</summary>
    private async Task PlanAsync()
    {
        As(IndustriaData.Production);
        var result = await Get<PlanningService>().RecalculateNowAsync(ct);
        _ = result;
    }

}
