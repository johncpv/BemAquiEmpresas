using BemAqui.BuildingBlocks.Paging;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.HR.Application;
using BemAqui.Parties.Application;
using BemAqui.Purchasing.Application;
using BemAqui.Purchasing.Contracts;
using BemAqui.SharedKernel;
using CommercialVersion = BemAqui.Commercial.Application.VersionInput;

namespace BemAqui.DemoScripts.Oficina;

internal sealed partial class OficinaRun
{
    private const string TitleSeparator = " · ";

    public async Task RunDayAsync()
    {
        var at = await IndexAsync();
        var first = await FirstDayAsync();
        day.At(7, 0);
        await BillsAsync(at);
        await FleetInvoicesAsync(at);
        if (day.Date.DayOfWeek == DayOfWeek.Sunday)
        {
            return;
        }

        day.At(7, 30);
        await CounterLoginAsync(at);
        await ReceiveOrdersAsync();
        await ExpireQuotesAsync();
        await ReplenishAsync(at);
        await ReplenishCounterAsync(at);
        await QuotesDayAsync(at);
        day.At(16, 0);
        await ProjectsDayAsync(at);
        day.At(17, 0);
        await WarrantyAsync(at);
        await FinanceDayAsync(first);
        await CounterDayAsync(at);
    }

    /// <summary>
    /// A manhã da vitrine: três serviços parados esperando peça (pedido de compra aprovado e ainda não recebido) e um orçamento em rascunho para o atendente
    /// preencher ao vivo. Os orçamentos sem resposta há mais de 5 dias vêm da própria história.
    /// </summary>
    public async Task OpenTodayAsync()
    {
        day.At(7, 30);
        var at = await IndexAsync();
        var page = await Get<ProjectService>().ListAsync(null, "andamento", null, null, new PageRequest(1, PageRequest.MaxPageSize), "servico", ct);
        var waiting = 0;
        foreach (var row in page.Items.OrderBy(r => r.Number))
        {
            var orders = await Get<PurchaseOrderService>().ListAsync(new PurchaseOrderListQuery(PurchaseOrderService.All, null, null, row.Id, null), new PageRequest(1, 10), ct);
            if (orders.Items.Any(o => o.Status is not (PurchaseOrderStatus.Received or PurchaseOrderStatus.Cancelled)))
            {
                waiting++;
            }
        }

        foreach (var row in page.Items.OrderBy(r => r.Number))
        {
            if (waiting >= 3)
            {
                break;
            }

            if (await HasOrderAsync(row))
            {
                continue;
            }

            if (await OrderPartAsync(row, at))
            {
                waiting++;
            }
        }

        await DraftQuoteForTodayAsync();
        await OpenCounterTodayAsync();
    }

    // ----- Orçamentos -----

    private static WorkshopService PickService(DemoRandom random, IReadOnlyList<WorkshopService> list)
    {
        var roll = random.Between(0, list.Sum(s => s.Weight) - 1);
        foreach (var service in list)
        {
            if (roll < service.Weight)
            {
                return service;
            }

            roll -= service.Weight;
        }

        return list[^1];
    }

    private async Task QuotesDayAsync(int at)
    {
        var count = day.Date.DayOfWeek == DayOfWeek.Saturday ? day.Random.Between(2, 4) : day.Random.Between(4, 8);
        for (var i = 0; i < count; i++)
        {
            day.At(8 + i, (i * 11) % 50);
            await OneQuoteAsync(at, ((8 + i) * 60) + ((i * 11) % 50));
        }
    }

    /// <summary>Um orçamento do dia, às <paramref name="minute"/> (minutos do dia): a troca de óleo do cliente pessoa pode ter o óleo comprado no balcão.</summary>
    private async Task OneQuoteAsync(int at, int minute)
    {
        var random = day.Random;
        var vehicle = OficinaData.Vehicles[random.Between(0, OficinaData.Vehicles.Count - 1)];
        var fleet = vehicle.Owner < 0;
        var customer = fleet ? OficinaData.Fleets[-vehicle.Owner - 1].Name : OficinaData.People[vehicle.Owner];
        var services = new List<WorkshopService> { PickService(random, OficinaData.Services) };
        if (random.Chance(0.25))
        {
            var extra = PickService(random, OficinaData.Services.Where(s => s.Template == 'T').ToList());
            if (extra != services[0])
            {
                services.Add(extra);
            }
        }

        var approved = random.Chance(OficinaData.ApprovedRate);
        var lost = !approved && random.Chance(OficinaData.LostRate / (1 - OficinaData.ApprovedRate));
        var title = vehicle.Label + TitleSeparator + string.Join(" + ", services.Select(s => s.Name));
        // DEMO-08b: na troca de óleo do cliente pessoa aprovada, às vezes o cliente compra o óleo no balcão; o orçamento leva só a mão de obra e o filtro.
        var oilAtCounter = at > 0 && approved && !fleet && services.Any(s => s.Code == OficinaData.OilChangeCode) && OficinaData.OilAtCounter(vehicle.Plate, day.Date);

        As(OficinaData.Sales);
        var quotes = Get<QuoteService>();
        var quote = Ok(await quotes.CreateAsync(new QuoteCreateInput(await PartyAsync(customer), null, null), ct), "novo orçamento " + vehicle.Plate);
        quote = Ok(await quotes.UpdateHeaderAsync(quote.Id, new QuoteHeaderInput(null, null, random.Between(1, 3), title, quote.Version), ct), "cabeçalho do orçamento " + vehicle.Plate);
        var planned = new List<(QuoteCostLineInput Line, bool Service)>();
        foreach (var service in services)
        {
            quote = Ok(await quotes.AddItemAsync(quote.Id, new QuoteItemInput(QuoteItemKind.Service, await ItemAsync(service.Code), service.Name, 1m, OficinaData.LaborPrice(service), false, quote.Version), ct),
                "serviço " + service.Code);
            planned.Add((new QuoteCostLineInput(CostType.Labor, service.Name, null, null, await MechanicPositionAsync(), null, service.Hours, null), true));
        }

        foreach (var service in services)
        {
            foreach (var (family, qty) in service.Parts)
            {
                if (oilAtCounter && service.Code == OficinaData.OilChangeCode && family == OficinaData.OilFamily)
                {
                    continue;
                }

                var part = OficinaData.PartOf(family, vehicle.Class);
                // Peça de estoque no orçamento de serviço: o produto não aceita item de mercadoria num orçamento só de serviço (viraria projeto de fabricação), então a peça
                // entra como linha de serviço sem vínculo ao estoque; o custo da composição aponta para a peça do estoque (lacuna registrada no relatório da DEMO-08).
                quote = Ok(await quotes.AddItemAsync(quote.Id, new QuoteItemInput(QuoteItemKind.Service, null, part.Name, qty, part.Price, false, quote.Version), ct), "peça " + part.Code);
                planned.Add((new QuoteCostLineInput(CostType.Material, null, await ItemAsync(part.Code), null, null, null, 1m, part.Cost), false));
            }
        }

        As(OficinaData.Owner);
        var ordered = quote.Items.OrderBy(i => i.Sequence).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            Ok(await quotes.SetCostsAsync(quote.Id, ordered[i].Id, new QuoteCostsInput([planned[i].Line], null, quote.Version), ct), "custo do item " + ordered[i].Description);
            quote = Ok(await quotes.GetAsync(quote.Id, ct), "orçamento " + vehicle.Plate);
        }

        As(OficinaData.Sales);
        if (services[0].Template != 'R')
        {
            Ok(await quotes.ChangeTemplateAsync(quote.Id, new QuoteTemplateChangeInput(await TemplateAsync(services[0].Template), null, quote.Version), ct), "modelo de etapas do orçamento");
            quote = Ok(await quotes.GetAsync(quote.Id, ct), "orçamento " + vehicle.Plate);
        }

        // Frota paga 30 dias depois da entrega; cliente pessoa paga no ato (Pix ou cartão).
        Ok(await quotes.SaveConditionsAsync(quote.Id, new QuoteConditionsInput(
            [new("Pagamento na entrega do veículo", 100m, MilestoneTrigger.Event, TriggerEvent.Delivered, null, fleet ? 30 : 0)], null, quote.Version), ct), "condições do orçamento " + vehicle.Plate);
        quote = Ok(await quotes.GetAsync(quote.Id, ct), "orçamento " + vehicle.Plate);
        quote = Ok(await quotes.SendAsync(quote.Id, new CommercialVersion(quote.Version), ct), "envio do orçamento " + vehicle.Plate);
        if (lost)
        {
            var reasons = new[] { QuoteLostReason.Price, QuoteLostReason.Competitor, QuoteLostReason.Deadline, QuoteLostReason.CustomerGaveUp };
            Ok(await quotes.LoseAsync(quote.Id, new QuoteLoseInput(reasons[random.Between(0, reasons.Length - 1)], "Cliente respondeu pelo telefone.", quote.Version), ct), "recusa do orçamento " + vehicle.Plate);
            return;
        }

        if (approved)
        {
            await ApproveQuoteAsync(quote, title);
            if (oilAtCounter)
            {
                counterOil.Add(new CounterOil(await PartyAsync(customer), vehicle.Class, Math.Min(minute + 25, OficinaData.CounterCloseMinute(day.Date) - 2)));
            }
        }
    }

    /// <summary>"Aprovar e gerar contrato" pelo dono: contrato, projeto de serviço com as etapas do modelo e o recebível do marco; o projeto leva o veículo no título.</summary>
    private async Task ApproveQuoteAsync(QuoteDetail quote, string title)
    {
        As(OficinaData.Owner);
        var approvals = Get<QuoteApprovalService>();
        var preview = Ok(await approvals.PreviewAsync(quote.Id, ct), "prévia da aprovação " + quote.Number);
        var account = preview.SuggestedRevenueAccountId ?? preview.RevenueAccounts[0].Id;
        var approved = Ok(await approvals.ApproveAsync(quote.Id, new ApproveInput(day.Date, account, quote.Version), ct), "aprovação do orçamento " + quote.Number);
        if (approved.ProjectId is { } projectId)
        {
            var projects = Get<ProjectService>();
            var project = Ok(await projects.GetAsync(projectId, ct), "projeto " + quote.Number);
            var name = title.Length <= 200 ? title : title[..200];
            Ok(await projects.UpdateAsync(projectId, new ProjectUpdateInput(name, day.UserId(OficinaData.Mechanic), project.SiteAddressId, project.Version), ct), "nome do projeto " + quote.Number);
        }
    }

    /// <summary>Sem resposta há mais de {QuoteExpiryDays} dias o orçamento é dado como perdido; só ficam em aberto os recentes (os da vitrine, com mais de 5 dias, são os "sem resposta").</summary>
    private async Task ExpireQuotesAsync()
    {
        As(OficinaData.Sales);
        var quotes = Get<QuoteService>();
        var page = await quotes.ListAsync(null, "enviado", new PageRequest(1, PageRequest.MaxPageSize), cancellationToken: ct);
        var limit = day.Date.AddDays(-OficinaData.QuoteExpiryDays);
        foreach (var summary in page.Items.Where(q => DateOnly.FromDateTime(q.CreatedAt.UtcDateTime) < limit))
        {
            var detail = Ok(await quotes.GetAsync(summary.Id, ct), "orçamento " + summary.Number);
            var lost = await quotes.LoseAsync(summary.Id, new QuoteLoseInput(QuoteLostReason.NoAnswer, "Sem resposta do cliente.", detail.Version), ct);
            if (lost.IsFailure)
            {
                Note("orçamento sem resposta " + summary.Number, lost.Error);
            }
        }
    }

    private Guid? mechanicPosition;

    private async Task<Guid> MechanicPositionAsync()
    {
        if (mechanicPosition is { } known)
        {
            return known;
        }

        var list = await Get<PositionService>().ListAsync(new PositionListQuery(null, false), new PageRequest(1, PageRequest.MaxPageSize), ct);
        mechanicPosition = list.Items.First(p => p.Name == "Mecânico").Id;
        return mechanicPosition.Value;
    }

    /// <summary>Orçamento em rascunho para o atendente completar ao vivo (docs/demo/03 §4, passo 1): um cliente, sem itens.</summary>
    private async Task DraftQuoteForTodayAsync()
    {
        As(OficinaData.Sales);
        var party = await PartyAsync(OficinaData.People[7]);
        var quotes = Get<QuoteService>();
        if ((await quotes.ListAsync(null, "rascunho", new PageRequest(1, 10), party, cancellationToken: ct)).Items.Count > 0)
        {
            return;
        }

        var quote = await quotes.CreateAsync(new QuoteCreateInput(party, null, null), ct);
        if (quote.IsFailure)
        {
            Note("orçamento do dia", quote.Error);
            return;
        }

        var header = await quotes.UpdateHeaderAsync(quote.Value.Id, new QuoteHeaderInput(null, null, 1, "ZZH2K09 — Hatch 1.0 2019 · Revisão preventiva (10 mil km)", quote.Value.Version), ct);
        if (header.IsFailure)
        {
            Note("cabeçalho do orçamento do dia", header.Error);
        }
    }

    // ----- Projetos de serviço -----

    private async Task ProjectsDayAsync(int at)
    {
        var page = await Get<ProjectService>().ListAsync(null, "andamento", null, null, new PageRequest(1, PageRequest.MaxPageSize), "servico", ct);
        foreach (var row in page.Items.OrderBy(r => r.Number))
        {
            await AdvanceAsync(row, at);
        }
    }

    /// <summary>O mecânico avança o serviço do dia: inicia a etapa, marca o checklist e conclui (a Entrega, pelo dono). Na Execução, serviço com peça sob encomenda espera a peça chegar.</summary>
    private async Task AdvanceAsync(ProjectListRow row, int at)
    {
        var stages = Get<ProjectStageService>();
        var view = Ok(await stages.GetAsync(row.Id, ct), "etapas do projeto " + row.Number);
        var template = view.TemplateName == OficinaData.QuickTemplate ? 'T' : view.TemplateName == OficinaData.RepairTemplate ? 'P' : 'R';
        for (var done = 0; done < OficinaData.StagesPerDay(template); done++)
        {
            var current = view.Stages.OrderBy(s => s.Sequence).FirstOrDefault(s => s.Status != ProjectStageStatus.Done);
            if (current is null)
            {
                return;
            }

            if (current.Code == "X" && NeedsPart(row) && !await PartArrivedAsync(row, at))
            {
                return;
            }

            As(current.Role == StageRole.Delivery ? OficinaData.Owner : OficinaData.Mechanic);
            if (current.Status == ProjectStageStatus.Ready)
            {
                view = Ok(await stages.StartStageAsync(row.Id, current.Id, new ProjectStageStartInput(view.Version, await StatusAsync(row), day.Date), ct), $"início da etapa {current.Name} ({row.Number})");
                current = view.Stages.First(s => s.Id == current.Id);
            }

            foreach (var check in current.Checklist.Where(c => c.Result is null))
            {
                view = Ok(await stages.MarkAsync(row.Id, current.Id, check.Sequence, new ProjectStageCheckInput(StageChecklistResult.Done, view.Version), ct), $"checklist de {current.Name} ({row.Number})");
            }

            var seen = await StatusAsync(row);
            view = Ok(await stages.CompleteStageAsync(row.Id, current.Id, new ProjectStageCompleteInput(day.Date, view.Version, seen), ct), $"conclusão da etapa {current.Name} ({row.Number})");
        }
    }

    /// <summary>A situação do projeto que o usuário viu na tela: as etapas com marco ou entrega pedem a situação para não agir sobre tela velha.</summary>
    private async Task<ProjectStatus> StatusAsync(ProjectListRow row) => Ok(await Get<ProjectService>().GetAsync(row.Id, ct), "projeto " + row.Number).Status;

    /// <summary>Serviço de peça sob encomenda (a família não fica no estoque) ou 27% dos demais: a decisão sai do número do projeto, sem estado entre os dias.</summary>
    private static bool NeedsPart(ProjectListRow row) => ServicesOf(row.Name).Any(s => s.OnDemand) || OficinaData.Hash(row.Number) % 100 < OficinaData.ExtraOnDemandPct;

    private static List<WorkshopService> ServicesOf(string projectName)
    {
        var at = projectName.IndexOf(TitleSeparator, StringComparison.Ordinal);
        if (at < 0)
        {
            return [];
        }

        var names = projectName[(at + TitleSeparator.Length)..].Split(" + ");
        return [.. names.Select(n => OficinaData.Services.FirstOrDefault(s => s.Name == n)).Where(s => s is not null).Select(s => s!)];
    }

    private static int ClassOf(string projectName)
    {
        for (var c = 0; c < OficinaData.Classes.Count; c++)
        {
            if (projectName.Contains(" — " + OficinaData.Classes[c] + " ", StringComparison.Ordinal))
            {
                return c;
            }
        }

        return 0;
    }

    private async Task<bool> HasOrderAsync(ProjectListRow row)
    {
        var list = await Get<PurchaseOrderService>().ListAsync(new PurchaseOrderListQuery(PurchaseOrderService.All, null, null, row.Id, null), new PageRequest(1, 10), ct);
        return list.Items.Any(o => o.Status != PurchaseOrderStatus.Cancelled);
    }

    private async Task<bool> PartArrivedAsync(ProjectListRow row, int at)
    {
        var list = await Get<PurchaseOrderService>().ListAsync(new PurchaseOrderListQuery(PurchaseOrderService.All, null, null, row.Id, null), new PageRequest(1, 10), ct);
        var live = list.Items.Where(o => o.Status != PurchaseOrderStatus.Cancelled).ToList();
        if (live.Count == 0)
        {
            await OrderPartAsync(row, at);
            return false;
        }

        return live.All(o => o.Status == PurchaseOrderStatus.Received);
    }

    // ----- Compras -----

    /// <summary>
    /// Compra de peça sob demanda (CA 3): o comprador faz o pedido do projeto (o serviço parado), o dono aprova e o almoxarifado recebe no dia seguinte. A embreagem sobe
    /// 22% a partir do dia 40 (o fornecedor reajustou), por isso o custo real do serviço fica acima do orçado. Devolve false se o pedido não pôde ser feito.
    /// </summary>
    private async Task<bool> OrderPartAsync(ProjectListRow row, int at)
    {
        var services = ServicesOf(row.Name);
        var cls = ClassOf(row.Name);
        var line = services.SelectMany(s => s.Parts).Cast<(int Family, decimal Qty)?>().FirstOrDefault();
        if (line is null)
        {
            return false;
        }

        var part = OficinaData.PartOf(line.Value.Family, cls);
        var factor = part.Family == 16 && at >= 40 ? 1.22m : 1m + ((OficinaData.Hash(row.Number, 3) % 7) / 100m);
        var price = Math.Round(part.Cost * factor, 2, MidpointRounding.AwayFromZero);
        As(OficinaData.Buyer);
        var created = await CreateOrderAsync(OficinaData.Suppliers[part.Family % OficinaData.Suppliers.Count], row.Id, $"Peça sob encomenda para {row.Name}.", [(part, line.Value.Qty, price)]);
        if (created is null)
        {
            Note("pedido de peça " + row.Number, null);
            return false;
        }

        return true;
    }

    private async Task<Guid?> CreateOrderAsync(string supplier, Guid? projectId, string notes, IReadOnlyList<(WorkshopPart Part, decimal Qty, decimal Price)> lines)
    {
        var orders = Get<PurchaseOrderService>();
        var terms = await Get<PartyService>().PaymentTermOptionsAsync(ct);
        var input = new PurchaseOrderInput(await PartyAsync(supplier), projectId, terms.Count > 0 ? terms[0].Id : null, day.Date.AddDays(1), 0m, 0m, notes,
            await LinesAsync(lines));
        var created = await orders.CreateAsync(input, ct);
        if (created.IsFailure)
        {
            Note("pedido de compra", created.Error);
            return null;
        }

        var submitted = Ok(await orders.SubmitAsync(created.Value.Id, new PurchaseOrderVersionInput(created.Value.Version), ct), "envio do pedido " + created.Value.Number);
        As(OficinaData.Owner);
        if (submitted.Status == PurchaseOrderStatus.PendingApproval)
        {
            Ok(await orders.ApproveAsync(submitted.Id, new PurchaseOrderDecisionInput("Aprovado.", submitted.Version), ct), "aprovação do pedido " + submitted.Number);
        }

        As(OficinaData.Buyer);
        return submitted.Id;
    }

    private async Task<IReadOnlyList<PurchaseOrderLineInput>> LinesAsync(IReadOnlyList<(WorkshopPart Part, decimal Qty, decimal Price)> lines)
    {
        var result = new List<PurchaseOrderLineInput>();
        foreach (var (part, qty, price) in lines)
        {
            result.Add(new PurchaseOrderLineInput(await ItemAsync(part.Code), qty, null, price, null));
        }

        return result;
    }

    /// <summary>Todas as segundas-feiras o comprador repõe o estoque de peças de giro (pedido de estoque geral, a um fornecedor por semana).</summary>
    private async Task ReplenishAsync(int at)
    {
        if (day.Date.DayOfWeek != DayOfWeek.Monday && at != 0)
        {
            return;
        }

        var stocked = OficinaData.Parts.Where(p => !p.OnDemand).ToList();
        var chosen = new Dictionary<string, (WorkshopPart Part, decimal Qty, decimal Price)>(StringComparer.Ordinal);
        var total = 0m;
        while (total < OficinaData.WeeklyReplenishment)
        {
            var part = stocked[day.Random.Between(0, stocked.Count - 1)];
            if (chosen.ContainsKey(part.Code))
            {
                continue;
            }

            var qty = part.Unit == "L" ? 20m : day.Random.Between(3, 8);
            chosen[part.Code] = (part, qty, part.Cost);
            total += qty * part.Cost;
        }

        As(OficinaData.Buyer);
        await CreateOrderAsync(OficinaData.Suppliers[(at / 7) % OficinaData.Suppliers.Count], null, "Reposição semanal do estoque de peças.", [.. chosen.Values]);
    }

    /// <summary>O almoxarifado recebe o que o fornecedor entregou: pedido aprovado com data prevista até hoje (gera o título a pagar pela condição do fornecedor).</summary>
    private async Task ReceiveOrdersAsync()
    {
        As(OficinaData.Stock);
        var orders = Get<PurchaseOrderService>();
        var receipts = Get<GoodsReceiptService>();
        var location = await DefaultLocationAsync();
        foreach (var status in new[] { PurchaseOrderStatus.Approved, PurchaseOrderStatus.Sent, PurchaseOrderStatus.PartiallyReceived })
        {
            var page = await orders.ListAsync(new PurchaseOrderListQuery(PurchaseOrderService.All, status, null, null, null), new PageRequest(1, PageRequest.MaxPageSize), ct);
            foreach (var summary in page.Items.Where(o => o.ExpectedDate <= day.Date))
            {
                var detail = Ok(await orders.DetailAsync(summary.Id, ct), "pedido " + summary.Number);
                var lines = detail.Lines.Where(l => l.Quantity - l.QuantityReceived > 0)
                    .Select(l => new GoodsReceiptLineInput(l.Id, l.Quantity - l.QuantityReceived, false, null, null, location)).ToList();
                Ok(await receipts.RegisterAsync(summary.Id, new GoodsReceiptInput(day.Date, null, null, "Conferido na entrada.", lines, detail.Version), ct), "recebimento do pedido " + summary.Number);
            }
        }
    }
}
