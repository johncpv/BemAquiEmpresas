using System.Reflection;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Commercial.Application;
using BemAqui.Configurator.Application;
using BemAqui.Engineering.Application;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.HR.Application;
using BemAqui.Identity.Application;
using BemAqui.Identity.Contracts;
using BemAqui.Identity.Domain;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Application;
using BemAqui.Parties.Contracts;
using BemAqui.Production.Application;
using BemAqui.Production.Contracts;
using BemAqui.Purchasing.Application;
using ConfiguratorVersion = BemAqui.Configurator.Application.VersionInput;

namespace BemAqui.DemoScripts.Industria;

internal sealed partial class IndustriaRun
{
    /// <summary>
    /// Cadastros do primeiro dia (CA 1 e 2), na ordem em que uma empresa real se implanta: parâmetros, grupos que faltam, estoque, fábrica, pessoas,
    /// engenharia, configuradores, terceiros e a implantação financeira (o dia de corte é a véspera do primeiro dia).
    /// </summary>
    public async Task SeedAsync()
    {
        day.At(7, 0);
        var owner = As(IndustriaData.Owner);
        Ok(await Get<TenantParametersService>().SavePricingAsync(PricingMode.Margin, ct), "modo de preço por margem");
        // A política de preço pelo custo médio do estoque: o memorial do configurador custa o material pelo que está na prateleira (sem política gravada, o
        // orçamento cai no último custo usado em outro orçamento, que no primeiro é zero).
        Ok(await Get<BemAqui.Pricing.Application.PricingPolicyService>().SaveAsync(new BemAqui.Pricing.Application.PricingPolicyInput(BemAqui.Pricing.Contracts.CostBasis.AverageCost,
            BemAqui.SharedKernel.PriceFormationMode.Margin, IndustriaData.TargetMarginPct, 0m, 0m, 0m, BemAqui.SharedKernel.PriceRounding.Cent, null, 5m), ct), "política de preço");
        Ok(await Get<CommercialParametersService>().UpdateAsync(new CommercialParametersInput(IndustriaData.TargetMarginPct, 30), ct), "parâmetros comerciais");
        // A cotação de aço por projeto passa de R$ 5 mil: o anexo da proposta do fornecedor fica para a operação real (a demonstração não guarda arquivo).
        Ok(await Get<PurchasingParametersService>().UpdateAsync(new PurchasingParametersInput(10, QuoteAttachmentAmount: 1_000_000m), ct), "parâmetros de compras");
        await SeedGroupsAsync(owner);

        day.At(7, 30);
        var location = await SeedInventoryAsync();
        day.At(9, 0);
        var centers = await SeedCentersAsync();
        await SeedPeopleAsync(centers);
        day.At(10, 0);
        await SeedEngineeringAsync(centers);
        day.At(11, 0);
        await SeedConfiguratorsAsync();
        day.At(13, 0);
        await SeedPartiesAsync();
        day.At(14, 0);
        await SeedFinanceAsync();
        await Get<InstallationTemplateService>().SeedAsync(ct);
        _ = location;
    }

    private async Task SeedGroupsAsync(Guid owner)
    {
        var groups = Get<GroupService>();
        async Task GroupAsync(string name, string description, IReadOnlyList<MatrixEntry> modules, params string[] emails)
        {
            var saved = Ok(await groups.CreateAsync(new SaveGroupRequest(name, description, false, modules), owner, ct), "grupo " + name);
            Ok(await groups.SetMembersAsync(saved.Id, emails.Select(day.UserId).ToList(), owner, ct), "membros do grupo " + name);
        }

        await GroupAsync("Compras", "Solicitações, cotações e pedidos de compra.",
            [new("purchasing", true, ["view", "create", "edit"]), new("inventory", true, ["view"]), new("projects", true, ["view"])], IndustriaData.Buyer);
        await GroupAsync("Recebimento", "Entrada no estoque do que chegou de pedido aprovado.", [new("purchasing", true, ["view", "receive"])], IndustriaData.Stock);
        await GroupAsync("Qualidade", "Inspeção e decisão da etapa de qualidade da OS.", [new("production", true, ["view", "approve_quality"])], IndustriaData.Production);
        await GroupAsync("Tesouraria", "Baixa de pagamento das ordens aprovadas.", [new("finance", true, ["view", "pay"])], IndustriaData.Finance);
    }

    private async Task<Guid> SeedInventoryAsync()
    {
        As(IndustriaData.Owner);
        var unitService = Get<UnitService>();
        var units = (await unitService.ListAsync(true, ct)).ToDictionary(u => u.Code, u => u.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (code, name) in new[] { ("UN", "Unidade"), ("M", "Metro"), ("M2", "Metro quadrado"), ("L", "Litro"), ("KG", "Quilograma") })
        {
            if (!units.ContainsKey(code))
            {
                units[code] = Ok(await unitService.CreateAsync(new UnitInput(code, name), ct), "unidade " + code).Id;
            }
        }

        var all = IndustriaData.CoreItems.Concat(IndustriaData.FillerItems()).ToList();
        var categoryService = Get<BemAqui.Inventory.Application.CategoryService>();
        var categories = (await categoryService.ListAsync(ct)).GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        foreach (var name in all.Select(i => i.Category).Distinct())
        {
            if (!categories.ContainsKey(name))
            {
                categories[name] = Ok(await categoryService.CreateAsync(new CategoryInput(name, null), ct), "categoria " + name).Id;
            }
        }

        var itemService = Get<ItemService>();
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var item in all)
        {
            var input = new ItemInput(item.Type, item.Code, item.Name, units[item.Unit], categories[item.Category], item.Ncm, null, 0, 0m, false, false, null,
                item.Type is ItemType.Component or ItemType.Finished ? item.Supply : null);
            ids[item.Code] = Ok(await itemService.CreateAsync(input, ct), "item " + item.Code).Id;
        }

        var locations = Get<LocationService>();
        var list = await locations.ListAsync(new LocationListQuery(null, false), new PageRequest(1, PageRequest.MaxPageSize), ct);
        var location = list.Items.FirstOrDefault(l => l.IsDefault)?.Id
            ?? Ok(await locations.CreateAsync(new LocationInput("ALM", "Almoxarifado central", true), ct), "local do almoxarifado").Id;

        var postings = Get<ManualPostingService>();
        var opening = all.Where(i => i.OpeningQty > 0 && i.BaseCost > 0).Select(i => new OpeningBalanceLineInput(ids[i.Code], location, i.OpeningQty, null, i.BaseCost, null)).ToList();
        foreach (var chunk in opening.Chunk(400))
        {
            Ok(await postings.CreateOpeningBatchAsync(new OpeningBatchInput(day.Date.AddDays(-1), chunk), ct), "saldo inicial do estoque");
        }

        var status = await postings.OpeningStatusAsync(ct);
        Ok(await postings.CompleteOpeningAsync(new CompleteStockOpeningInput(status.Version), ct), "conclusão da implantação do estoque");
        return location;
    }

    private async Task<IReadOnlyList<Guid>> SeedCentersAsync()
    {
        As(IndustriaData.Owner);
        var service = Get<WorkCenterService>();
        var ids = new List<Guid>();
        foreach (var name in IndustriaData.Centers)
        {
            ids.Add(Ok(await service.CreateAsync(new WorkCenterInput(name, "Linha 1", [new Shift("07:00", "11:00"), new Shift("12:00", "16:00")]), ct), "posto " + name).Id);
        }

        return ids;
    }

    private async Task SeedPeopleAsync(IReadOnlyList<Guid> centers)
    {
        As(IndustriaData.Owner);
        var schedule = (await Get<BemAqui.HR.Application.ScheduleService>().ListAsync(ct)).FirstOrDefault(s => s.IsActive)?.Id;
        var positions = Get<PositionService>();
        var byName = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var position in IndustriaData.Positions)
        {
            Guid? center = position.Center is { } c ? centers[IndustriaData.Centers.ToList().IndexOf(c)] : null;
            var created = Ok(await positions.CreateAsync(new PositionInput(position.Name, position.Cbo, center, schedule, 220m), ct), "cargo " + position.Name);
            Ok(await positions.SetManualCostAsync(created.Id, position.HourlyCost, ct), "custo-hora do cargo " + position.Name);
            byName[position.Name] = created.Id;
        }

        var employees = Get<EmployeeService>();
        var admission = day.Date.AddYears(-2);
        foreach (var employee in IndustriaData.Employees)
        {
            var input = new EmployeeCreateInput(employee.Name, TestCpf(employee.CpfSeed), employee.Birth, admission.AddDays(employee.CpfSeed * 9), byName[employee.Position], schedule,
                employee.Salary, $"F{employee.CpfSeed:000}");
            var created = Ok(await employees.CreateAsync(input, ct), "funcionário " + employee.Name);
            if (employee.UserEmail is { } email)
            {
                Ok(await employees.LinkUserAsync(created.Employee.Id, new UserLinkInput(day.UserId(email)), ct), "vínculo do usuário " + email);
            }
        }
    }

    private async Task SeedEngineeringAsync(IReadOnlyList<Guid> centers)
    {
        As(IndustriaData.Owner);
        var routings = Get<RoutingTemplateService>();
        var items = await ItemsAsync();
        foreach (var size in new[] { RoutingSize.Heavy, RoutingSize.Medium, RoutingSize.Light })
        {
            var hours = IndustriaData.Hours(size);
            var steps = IndustriaData.Steps.Select((s, i) => new RoutingStepInput(null, s.Name, s.Code, centers[s.Center], hours[i], s.Quality, false,
                s.Quality ? ["Teste de carga com a carga nominal", "Conferência do memorial de cálculo", "Acabamento sem falhas"] : [])).ToList();
            var routing = Ok(await routings.CreateAsync(new RoutingTemplateInput(IndustriaData.RoutingName(size), size == RoutingSize.Heavy ? "Equipamento" : "Conjunto", steps), ct),
                "roteiro " + size);
            var linked = size == RoutingSize.Heavy ? ["PC-STD", "MZ-STD"] : IndustriaData.Components.Where(c => c.Size == size).Select(c => c.Code).ToList();
            foreach (var code in linked)
            {
                Ok(await routings.LinkItemAsync(routing.Id, new RoutingItemLinkInput(items[code].Id), ct), "roteiro do item " + code);
            }
        }

        var boms = Get<StandardBomService>();
        foreach (var component in IndustriaData.Components.Where(c => c.Standard))
        {
            var draft = Ok(await boms.CreateAsync(new StandardBomCreateInput(items[component.Code].Id, null), ct), "estrutura padrão " + component.Code);
            var saved = Ok(await boms.SaveAsync(draft.Id, new StandardBomUpdate(component.Bom.Select(l => new BomLineInput(null, items[l.Item].Id, l.Qty, null, 0m, null)).ToList(), draft.Version), ct),
                "linhas da estrutura " + component.Code);
            Ok(await boms.ReleaseAsync(saved.Id, new BomVersionInput(saved.Version), ct), "liberação da estrutura " + component.Code);
        }
    }

    private async Task SeedConfiguratorsAsync()
    {
        As(IndustriaData.Owner);
        var revisions = Get<ConfiguratorRevisionService>();
        var cases = Get<ConfiguratorTestCaseService>();
        foreach (var (resource, code, name) in new[] { ("plataforma-pc", "PC", "Plataforma de carga PC"), ("mezanino-mz", "MZ", "Mezanino metálico MZ") })
        {
            var imported = Ok(await revisions.ImportAsync(new ImportInput(ReadResource(resource), null, code, name, null), null, ct), "importação do configurador " + code);
            var revision = Ok(await revisions.GetAsync(imported.ConfiguratorId, imported.RevisionId, ct), "revisão do configurador " + code);
            foreach (var scenario in revision.Definition.Scenarios)
            {
                var scenarioId = scenario.Id ?? throw new InvalidOperationException("Cenário sem id no configurador " + code);
                var run = Ok(await cases.RunAsync(imported.ConfiguratorId, imported.RevisionId, new RunCasesInput(scenarioId), ct), "cenário " + scenario.Name);
                var result = run.Results.Single();
                revision = Ok(await revisions.PromoteTestCaseAsync(imported.ConfiguratorId, imported.RevisionId, scenarioId,
                    new PromoteCaseInput(revision.Version, result.HasPasted ? "pasted" : "calculated", result.Signature!), ct), "caso de teste " + scenario.Name);
            }

            var preview = Ok(await revisions.PreviewReleaseAsync(imported.ConfiguratorId, imported.RevisionId, ct), "prévia da liberação " + code);
            if (!preview.CanRelease)
            {
                throw new InvalidOperationException($"Roteiro da indústria: o configurador {code} não pode ser liberado: {string.Join("; ", preview.Problems)}");
            }

            Ok(await revisions.ReleaseAsync(imported.ConfiguratorId, imported.RevisionId, new ConfiguratorVersion(revision.Version), ct), "liberação do configurador " + code);
        }
    }

    internal static string ReadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Industria.{name}.json")
            ?? throw new InvalidOperationException("Recurso do roteiro não encontrado: " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private async Task SeedPartiesAsync()
    {
        As(IndustriaData.Sales);
        var service = Get<PartyService>();
        var n = 0;
        foreach (var party in IndustriaData.AllParties)
        {
            n++;
            As(party.Role == PartyRoleKind.Customer ? IndustriaData.Sales : IndustriaData.Owner);

            var address = new AddressInput(AddressKind.Billing, $"12{n:000}000", "Rua Fictícia " + n, (100 + (n * 7)).ToString(System.Globalization.CultureInfo.InvariantCulture), null,
                "Distrito Industrial", party.City, party.Ibge, party.State, true);
            var email = "contato" + n.ToString("00", System.Globalization.CultureInfo.InvariantCulture) + "@amostra-terceiros.example";
            var contact = new ContactInput(party.Role == PartyRoleKind.Customer ? "Compras " + (party.TradeName ?? party.Name) : "Atendimento", null, email, party.Phone, party.Role == PartyRoleKind.Customer);
            Ok(await service.CreateAsync(new CreatePartyRequest(PartyKind.PJ, party.Document, party.Name, party.TradeName, [party.Role], Email: email, Phone: party.Phone,
                BillingAddress: address, MainContact: contact), ct), "terceiro " + party.Name);
        }
    }

    private async Task SeedFinanceAsync()
    {
        As(IndustriaData.Owner);
        var opening = Get<OpeningService>();
        var cutover = day.Date.AddDays(-1);
        Ok(await opening.SetCutoverAsync(new CutoverInput(cutover), ct), "data de corte");
        var account = Ok(await Get<BankAccountService>().CreateAsync(new BankAccountInput("Conta movimento (DEMO)", BankAccountKind.Bank, "077", "0001", "1234567-0", IndustriaData.OpeningCash, cutover, true), ct),
            "conta bancária");
        Ok(await opening.SaveBalancesAsync(new OpeningBalancesInput([new OpeningBalanceLine(account.Id, IndustriaData.OpeningCash)]), ct), "saldo de abertura");
        var status = await opening.StatusAsync(ct);
        Ok(await opening.CompleteAsync(new CompleteOpeningInput("Implantação da empresa de demonstração.", status.Version), ct), "conclusão da implantação financeira");
        index = 0;
    }
}
