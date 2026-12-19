using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.HR.Application;
using BemAqui.Inventory.Application;
using BemAqui.Production.Application;
using BemAqui.SharedKernel;
using CommercialVersion = BemAqui.Commercial.Application.VersionInput;

namespace BemAqui.DemoScripts.Industria;

internal sealed partial class IndustriaRun
{
    /// <summary>
    /// A linha do tempo comercial (CA 3): cada orçamento nasce no dia dele (vendas cria, o dono compõe o custo e as condições), vai ao cliente com o memorial
    /// validado e termina em contrato, recusa ou negociação.
    /// </summary>
    private async Task CommercialDayAsync(int at, DateOnly first)
    {
        foreach (var deal in IndustriaData.Deals)
        {
            if (deal.CreatedDay == at)
            {
                day.At(9, 0);
                await CreateQuoteAsync(deal);
            }

            if (deal.SentDay == at)
            {
                day.At(11, 0);
                await SendQuoteAsync(deal);
            }

            if (deal.RevisionDay == at)
            {
                day.At(14, 0);
                await ReviseQuoteAsync(deal);
            }

            if (deal.DecisionDay == at && deal.Outcome != QuoteOutcome.Negotiation)
            {
                day.At(15, 30);
                if (deal.Outcome == QuoteOutcome.Contract)
                {
                    await ApproveQuoteAsync(deal, DayOf(at, first));
                }
                else
                {
                    await LoseQuoteAsync(deal);
                }
            }
        }
    }

    private async Task<QuoteDetail> CurrentQuoteAsync(DemoDeal deal)
    {
        var party = await PartyAsync(deal.Customer);
        var page = await Get<QuoteService>().ListAsync(null, null, new PageRequest(1, 10), party, cancellationToken: ct);
        var summary = (page.Items.Count > 0 ? page.Items[0] : null) ?? throw new InvalidOperationException("Roteiro da indústria: orçamento não encontrado para " + deal.Key);
        return Ok(await Get<QuoteService>().GetAsync(summary.Id, ct), "orçamento " + deal.Key);
    }

    private static Dictionary<string, JsonElement> Answers(DemoDeal deal) => deal.Answers.ToDictionary(
        a => a.Key,
        a => a.Key == "acabamento"
            ? JsonSerializer.SerializeToElement(a.Value)
            : JsonSerializer.SerializeToElement(decimal.Parse(a.Value, CultureInfo.InvariantCulture)),
        StringComparer.Ordinal);

    private async Task CreateQuoteAsync(DemoDeal deal)
    {
        var quotes = Get<QuoteService>();
        As(IndustriaData.Sales);
        var quote = Ok(await quotes.CreateAsync(new QuoteCreateInput(await PartyAsync(deal.Customer), null, null), ct), "novo orçamento " + deal.Key);
        var delivery = deal.DeliveryDays > 0 ? deal.DeliveryDays : 45 + day.Stream(deal.CreatedDay, "prazo-" + deal.Key).Between(0, 4) * 5;
        quote = Ok(await quotes.UpdateHeaderAsync(quote.Id, new QuoteHeaderInput(null, null, delivery, $"Proposta {deal.Key}: fabricação, entrega e instalação.", quote.Version), ct),
            "cabeçalho do orçamento " + deal.Key);

        // O configurador gera o equipamento com o memorial; quem configura é o dono (o módulo do configurador nasce só com o Proprietário).
        As(IndustriaData.Owner);
        var configurator = (await quotes.ConfiguratorsAsync(ct)).First(c => c.Code == deal.Configurator);
        quote = Ok(await quotes.ApplyConfigurationAsync(quote.Id, new QuoteConfigureApplyInput(configurator.Id, null, Answers(deal), quote.Version, null, false, false), ct),
            "configuração do orçamento " + deal.Key);

        As(IndustriaData.Sales);
        var items = await ItemsAsync();
        foreach (var line in deal.Components)
        {
            quote = Ok(await quotes.AddItemAsync(quote.Id, new QuoteItemInput(QuoteItemKind.Product, items[line.Component].Id, line.Description, line.Qty, null, false, quote.Version), ct),
                $"item {line.Component} do orçamento {deal.Key}");
        }

        As(IndustriaData.Owner);
        await ComposeCostsAsync(deal, quote.Id);
        quote = Ok(await quotes.GetAsync(quote.Id, ct), "orçamento " + deal.Key);
        // No MZ-2 (obra grande, BOM em revisão), o cliente combinou a segunda parcela numa data: a entrada que tira o caixa do vale (o "momento uau").
        var second = deal.SecondParcelDay is { } secondDay
            ? new QuoteMilestoneInput("Segunda parcela (data combinada)", 50m, MilestoneTrigger.Date, null, DayOf(secondDay, await FirstDayAsync()), null)
            : new QuoteMilestoneInput("Fabricação concluída", 40m, MilestoneTrigger.Event, TriggerEvent.FabricationDone, null, 10);
        IReadOnlyList<QuoteMilestoneInput> milestones =
        [
            new("Sinal na assinatura", deal.SecondParcelDay is null ? 40m : 30m, MilestoneTrigger.Event, TriggerEvent.Signature, null, 0),
            second,
            new("Aceite técnico da instalação", 20m, MilestoneTrigger.Event, TriggerEvent.TechnicalAcceptance, null, 10),
        ];
        Ok(await quotes.SaveConditionsAsync(quote.Id, new QuoteConditionsInput(milestones, null, quote.Version), ct), "condições do orçamento " + deal.Key);
    }

    /// <summary>
    /// A composição de custo (CA 4): o memorial do equipamento como veio do configurador, a mão de obra pelas horas do roteiro e o custo-hora do cargo, e a
    /// instalação pelo valor do instalador; nos conjuntos, o material da estrutura pelo custo médio do estoque.
    /// </summary>
    private async Task ComposeCostsAsync(DemoDeal deal, Guid quoteId)
    {
        var quotes = Get<QuoteService>();
        var detail = Ok(await quotes.GetAsync(quoteId, ct), "orçamento " + deal.Key);
        var costs = Ok(await quotes.CostsAsync(quoteId, ct), "custos do orçamento " + deal.Key);
        var labor = await LaborRatesAsync();
        var items = await ItemsAsync();
        var version = detail.Version;
        foreach (var item in detail.Items)
        {
            var lines = new List<QuoteCostLineInput>();
            RoutingSize size;
            decimal perUnit;
            if (item.Kind == QuoteItemKind.Equipment)
            {
                var current = costs.Items.First(c => c.ItemId == item.Id);
                lines.AddRange(current.Lines.Where(l => l.CostType == CostType.Material && l.Origin is not null)
                    .Select(l => new QuoteCostLineInput(CostType.Material, l.Description, l.ItemId, null, null, null, l.Quantity, l.UnitCost)));
                if (deal.Installer is { } installer)
                {
                    lines.Add(new QuoteCostLineInput(CostType.Installation, "Instalação no cliente (terceirizada)", null, null, null, await PartyAsync(installer), 1m, deal.InstallationValue));
                }

                var memorial = current.Lines.Where(l => l.CostType == CostType.Material && l.Origin is not null).Sum(l => l.Quantity * l.UnitCost);
                var data = IndustriaData.EquipmentMaterial(deal.Configurator, deal.Answers).Sum(l => l.Qty * IndustriaData.CoreItems.First(i => i.Code == l.Item).BaseCost);
                IndustriaScript.Diagnostics.Enqueue(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{deal.Key} memorial {memorial:0} ({current.Lines.Count(l => l.Origin is not null)} linhas) x estrutura do roteiro {data:0}"));
                size = RoutingSize.Heavy;
                perUnit = 1m;
            }
            else
            {
                var component = IndustriaData.Components.First(c => items[c.Code].Id == item.ItemId);
                foreach (var (code, qty) in component.Bom)
                {
                    lines.Add(new QuoteCostLineInput(CostType.Material, null, items[code].Id, null, null, null, qty, await UnitCostAsync(code)));
                }

                size = component.Size;
                perUnit = item.Quantity;
            }

            var hours = IndustriaData.Hours(size);
            for (var s = 0; s < IndustriaData.Steps.Count; s++)
            {
                var (centerId, positionId) = labor[s];
                lines.Add(new QuoteCostLineInput(CostType.Labor, IndustriaData.Steps[s].Name, null, centerId, positionId, null, Math.Round(hours[s] / perUnit, 4, MidpointRounding.AwayFromZero), null));
            }

            Ok(await quotes.SetCostsAsync(quoteId, item.Id, new QuoteCostsInput(lines, null, version), ct), $"composição do item {item.Description} ({deal.Key})");
            version = Ok(await quotes.GetAsync(quoteId, ct), "orçamento " + deal.Key).Version;
        }
    }

    /// <summary>Custo médio do item no estoque (o que a compra deixou); sem saldo ainda, o custo de cadastro do roteiro.</summary>
    private async Task<decimal> UnitCostAsync(string code)
    {
        var detail = Ok(await Get<ItemService>().GetAsync(await ItemAsync(code), ct), "item " + code);
        return detail.AverageCost > 0 ? detail.AverageCost : IndustriaData.CoreItems.First(i => i.Code == code).BaseCost;
    }

    /// <summary>Posto e cargo de cada etapa (C, S, U, P, M, T, E), pelos cadastros do primeiro dia.</summary>
    private async Task<IReadOnlyList<(Guid Center, Guid Position)>> LaborRatesAsync()
    {
        var centers = (await Get<WorkCenterService>().ListAsync(new WorkCenterListQuery(null, false), new PageRequest(1, 50), ct)).Items.ToDictionary(c => c.Name, c => c.Id, StringComparer.Ordinal);
        var positions = (await Get<PositionService>().ListAsync(new PositionListQuery(null, false), new PageRequest(1, 50), ct)).Items.ToDictionary(p => p.Name, p => p.Id, StringComparer.Ordinal);
        return IndustriaData.Steps.Select((s, i) => (centers[IndustriaData.Centers[s.Center]], positions[IndustriaData.PositionOfStep(i)])).ToList();
    }

    private async Task SendQuoteAsync(DemoDeal deal)
    {
        var quote = await CurrentQuoteAsync(deal);
        await ValidateMemorialsAsync(quote);
        As(IndustriaData.Sales);
        quote = Ok(await Get<QuoteService>().GetAsync(quote.Id, ct), "orçamento " + deal.Key);
        Ok(await Get<QuoteService>().SendAsync(quote.Id, new CommercialVersion(quote.Version), ct), "envio do orçamento " + deal.Key);
    }

    /// <summary>O memorial de cálculo do equipamento validado pelo dono antes do envio (a regra da empresa: validar antes de enviar).</summary>
    private async Task ValidateMemorialsAsync(QuoteDetail quote)
    {
        As(IndustriaData.Owner);
        var configurations = Get<ConfigurationService>();
        foreach (var item in quote.Items.Where(i => i.Configuration is not null))
        {
            var rows = await configurations.ListAsync(new ConfigurationFilter("all", false, item.Configuration!.Number), new PageRequest(1, 10), ct);
            var row = rows.Items.Where(r => r.QuoteItemId == item.Id).OrderByDescending(r => r.Revision).FirstOrDefault();
            if (row is null || row.Status == ConfigurationStatus.Validated)
            {
                continue;
            }

            var view = Ok(await configurations.GetAsync(row.Id, ct), "memorial " + row.Number);
            Ok(await configurations.ValidateAsync(row.Id, new ValidateConfigurationInput(view.Version, "Conferido com o projeto e a capacidade pedida."), ct), "validação do memorial " + row.Number);
        }
    }

    private async Task ReviseQuoteAsync(DemoDeal deal)
    {
        var quotes = Get<QuoteService>();
        var quote = await CurrentQuoteAsync(deal);
        As(IndustriaData.Sales);
        var revised = await quotes.NewRevisionAsync(quote.Id, new CommercialVersion(quote.Version), ct);
        if (revised.IsFailure)
        {
            Note("nova revisão do orçamento " + deal.Key, revised.Error);
            return;
        }

        await ValidateMemorialsAsync(revised.Value);
        As(IndustriaData.Sales);
        var current = Ok(await quotes.GetAsync(revised.Value.Id, ct), "revisão do orçamento " + deal.Key);
        var sent = await quotes.SendAsync(current.Id, new CommercialVersion(current.Version), ct);
        if (sent.IsFailure)
        {
            Note("envio da revisão do orçamento " + deal.Key, sent.Error);
        }
    }

    private async Task LoseQuoteAsync(DemoDeal deal)
    {
        var quote = await CurrentQuoteAsync(deal);
        As(IndustriaData.Sales);
        var reason = deal.Key == "R-2" ? QuoteLostReason.Deadline : deal.Key == "R-3" ? QuoteLostReason.Competitor : QuoteLostReason.Price;
        Ok(await Get<QuoteService>().LoseAsync(quote.Id, new QuoteLoseInput(reason, "Cliente informou por telefone.", quote.Version), ct), "recusa do orçamento " + deal.Key);
    }

    /// <summary>"Aprovar e gerar contrato" pelo dono (CA 3): contrato, projeto com o nome da obra, o orçado e as parcelas dos marcos.</summary>
    private async Task ApproveQuoteAsync(DemoDeal deal, DateOnly signedAt)
    {
        var quote = await CurrentQuoteAsync(deal);
        As(IndustriaData.Owner);
        var approvals = Get<QuoteApprovalService>();
        var preview = Ok(await approvals.PreviewAsync(quote.Id, ct), "prévia da aprovação " + deal.Key);
        var account = preview.SuggestedRevenueAccountId ?? preview.RevenueAccounts[0].Id;
        var approved = Ok(await approvals.ApproveAsync(quote.Id, new ApproveInput(signedAt, account, quote.Version), ct), "aprovação do orçamento " + deal.Key);
        if (approved.ProjectId is { } projectId && deal.ProjectName is { } name)
        {
            var projects = Get<ProjectService>();
            var project = Ok(await projects.GetAsync(projectId, ct), "projeto " + deal.Key);
            Ok(await projects.UpdateAsync(projectId, new ProjectUpdateInput(name, day.UserId(IndustriaData.Production), project.SiteAddressId, project.Version), ct), "nome do projeto " + deal.Key);
        }
    }

    /// <summary>O projeto do contrato (o único do cliente na história).</summary>
    private async Task<ProjectSummary?> ProjectOfAsync(DemoDeal deal) =>
        (await Get<ProjectService>().ListByPartyAsync(await PartyAsync(deal.Customer), ct)) is { Count: > 0 } list ? list[0] : null;

    /// <summary>Orçamento em rascunho para a apresentação configurar ao vivo (docs/demo/03 §6, passo 1 e 2): o cliente do N-1, sem itens.</summary>
    private async Task DraftQuoteForTodayAsync()
    {
        As(IndustriaData.Sales);
        var party = await PartyAsync(IndustriaData.Customers[14].Name);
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

        var header = await quotes.UpdateHeaderAsync(quote.Value.Id, new QuoteHeaderInput(null, null, 60, "Plataforma de carga para a câmara fria (pedido por telefone hoje).", quote.Value.Version), ct);
        if (header.IsFailure)
        {
            Note("cabeçalho do orçamento do dia", header.Error);
        }
    }
}
