using BemAqui.BuildingBlocks.Paging;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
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
using BemAqui.Purchasing.Application;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Oficina;

/// <summary>
/// Um dia do roteiro da oficina. Nada fica em memória entre os dias: cada dia relê pelos casos de uso o que precisa (itens pelo código, terceiros pelo nome,
/// projetos em andamento), e o índice do dia sai da data de corte da implantação financeira (dia 0 = o dia seguinte ao corte).
/// </summary>
internal sealed partial class OficinaRun(DemoDay day, CancellationToken ct)
{
    private Dictionary<string, ItemSummary>? items;
    private readonly Dictionary<string, Guid> parties = new(StringComparer.Ordinal);
    private Dictionary<string, Guid>? templates;
    private int? index;

    private T Get<T>()
        where T : notnull => day.Get<T>();

    private static T Ok<T>(Result<T> result, string what)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro da oficina: falha em {what}: [{result.Error!.Code}] {result.Error.Message}");
        }

        return result.Value;
    }

    private static void Ok(Result result, string what)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro da oficina: falha em {what}: [{result.Error!.Code}] {result.Error.Message}");
        }
    }

    /// <summary>Registra um passo que não pôde ser feito (com o motivo), sem parar o roteiro: só para o que é complemento da história.</summary>
    private void Note(string what, Error? error) =>
        OficinaScript.Notes.GetOrAdd(day.TenantId, _ => new()).Enqueue($"{day.Date:yyyy-MM-dd} {what}: {(error is null ? "?" : "[" + error.Code + "] " + error.Message)}");

    private Guid As(string email) => day.As(email)!.Value;

    /// <summary>Dia da história: 0 é D-90 (o primeiro dia); passa de 89 quando o modelo avança depois de gerado.</summary>
    private async Task<int> IndexAsync()
    {
        if (index is { } known)
        {
            return known;
        }

        var cutover = (await Get<OpeningService>().StatusAsync(ct)).CutoverDate
            ?? throw new InvalidOperationException("Roteiro da oficina: a implantação financeira não tem data de corte (o cadastro não rodou).");
        index = day.Date.DayNumber - cutover.DayNumber - 1;
        return index.Value;
    }

    private async Task<DateOnly> FirstDayAsync() => day.Date.AddDays(-await IndexAsync());

    private async Task<Dictionary<string, ItemSummary>> ItemsAsync()
    {
        if (items is not null)
        {
            return items;
        }

        var codes = OficinaData.Services.Select(s => s.Code).Concat(OficinaData.Parts.Select(p => p.Code)).ToList();
        items = (await Get<IItems>().FindByCodesAsync(codes, ct)).ToDictionary(i => i.Code, StringComparer.Ordinal);
        return items;
    }

    private async Task<Guid> ItemAsync(string code) =>
        (await ItemsAsync()).TryGetValue(code, out var found) ? found.Id : throw new InvalidOperationException("Roteiro da oficina: item não cadastrado: " + code);

    private async Task<Guid> PartyAsync(string legalName)
    {
        if (parties.TryGetValue(legalName, out var cached))
        {
            return cached;
        }

        var list = await Get<PartyService>().ListAsync(new PartyListQuery(legalName, null, false), new PageRequest(1, 20), ct);
        var found = list.Items.FirstOrDefault(p => p.LegalName == legalName) ?? throw new InvalidOperationException("Roteiro da oficina: terceiro não cadastrado: " + legalName);
        parties[legalName] = found.Id;
        return found.Id;
    }

    private async Task<Guid> TemplateAsync(char template)
    {
        templates ??= (await Get<StageTemplateService>().ListAsync(new StageTemplateListQuery(null, null), new PageRequest(1, PageRequest.MaxPageSize), ct)).Items
            .GroupBy(t => t.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        return templates.TryGetValue(OficinaData.TemplateName(template), out var id) ? id : throw new InvalidOperationException("Roteiro da oficina: modelo de etapas não cadastrado.");
    }

    /// <summary>A conta bancária da oficina (o perfil Comércio também traz o caixa do balcão, o cofre e a quebra de caixa: a conta vai pelo nome).</summary>
    private async Task<Guid> BankAccountAsync()
    {
        var accounts = (await Get<OpeningService>().StatusAsync(ct)).Accounts;
        return (accounts.FirstOrDefault(a => a.Name == OficinaData.BankAccountName) ?? accounts[0]).Id;
    }

    private async Task<Guid> AccountAsync(string code) =>
        (await Get<AccountService>().ListAsync(ct)).First(a => a.AcceptsEntries && (a.Code == code || a.Code.StartsWith(code + ".", StringComparison.Ordinal))).Id;

    private async Task<Guid> DefaultLocationAsync()
    {
        var list = await Get<LocationService>().ListAsync(new LocationListQuery(null, false), new PageRequest(1, PageRequest.MaxPageSize), ct);
        return list.Items.First(l => l.IsDefault).Id;
    }

    private static readonly string[] FamilyCategories =
    [
        "Filtros", "Filtros", "Filtros", "Filtros", "Lubrificantes e fluidos", "Lubrificantes e fluidos", "Lubrificantes e fluidos", "Freios", "Freios", "Freios", "Freios",
        "Ignição", "Ignição", "Motor e correias", "Motor e correias", "Motor e correias", "Transmissão", "Suspensão e direção", "Suspensão e direção", "Suspensão e direção",
        "Suspensão e direção", "Suspensão e direção", "Suspensão e direção", "Suspensão e direção", "Suspensão e direção", "Transmissão", "Elétrica", "Elétrica", "Elétrica",
        "Arrefecimento", "Acessórios", "Acessórios", "Escapamento e injeção", "Escapamento e injeção", "Escapamento e injeção", "Ar-condicionado", "Rodas e rolamentos",
    ];

    /// <summary>
    /// Cadastros do primeiro dia, na ordem em que uma oficina se implanta: parâmetros, grupos que faltam, estoque (30 serviços e 220 peças), cargos e funcionários,
    /// modelos de etapas, terceiros e a implantação financeira (o dia de corte é a véspera do primeiro dia).
    /// </summary>
    public async Task SeedAsync()
    {
        day.At(7, 0);
        var owner = As(OficinaData.Owner);
        Ok(await Get<TenantParametersService>().SavePricingAsync(PricingMode.Margin, ct), "modo de preço por margem");
        Ok(await Get<CommercialParametersService>().UpdateAsync(new CommercialParametersInput(40m, 30), ct), "parâmetros comerciais");
        Ok(await Get<PurchasingParametersService>().UpdateAsync(new PurchasingParametersInput(2), ct), "parâmetros de compras");
        await SeedGroupsAsync(owner);
        day.At(7, 30);
        await SeedInventoryAsync();
        day.At(9, 0);
        var mechanic = await SeedPeopleAsync();
        day.At(10, 0);
        await SeedTemplatesAsync(mechanic);
        day.At(13, 0);
        await SeedPartiesAsync();
        day.At(14, 0);
        await SeedFinanceAsync();
        day.At(14, 30);
        await SeedCounterAsync();
    }

    private async Task SeedGroupsAsync(Guid owner)
    {
        var groups = Get<GroupService>();
        async Task GroupAsync(string name, string description, IReadOnlyList<MatrixEntry> modules, params string[] emails)
        {
            var existing = (await groups.ListAsync(ct)).FirstOrDefault(g => g.Name == name);
            var groupId = existing?.Id ?? Ok(await groups.CreateAsync(new SaveGroupRequest(name, description, false, modules), owner, ct), "grupo " + name).Id;
            Ok(await groups.SetMembersAsync(groupId, emails.Select(day.UserId).ToList(), owner, ct), "membros do grupo " + name);
        }

        await GroupAsync("Compras", "Solicitações, cotações e pedidos de compra.",
            [new("purchasing", true, ["view", "create", "edit"]), new("inventory", true, ["view"]), new("projects", true, ["view"])], OficinaData.Buyer);
        await GroupAsync("Recebimento", "Entrada no estoque do que chegou de pedido aprovado.", [new("purchasing", true, ["view", "receive"])], OficinaData.Stock);
        await GroupAsync("Mecânica", "Etapas e checklist dos serviços da oficina (o mecânico vê e avança o serviço).",
            [new("projects", true, ["view", "edit"]), new("inventory", true, ["view"])], OficinaData.Mechanic);
        await GroupAsync("Tesouraria", "Baixa de pagamento das ordens aprovadas.", [new("finance", true, ["view", "pay"])], OficinaData.Finance);
    }

    private async Task SeedInventoryAsync()
    {
        As(OficinaData.Owner);
        var unitService = Get<UnitService>();
        var units = (await unitService.ListAsync(true, ct)).ToDictionary(u => u.Code, u => u.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (code, name) in new[] { ("UN", "Unidade"), ("L", "Litro") })
        {
            if (!units.ContainsKey(code))
            {
                units[code] = Ok(await unitService.CreateAsync(new UnitInput(code, name), ct), "unidade " + code).Id;
            }
        }

        var categoryService = Get<BemAqui.Inventory.Application.CategoryService>();
        var categories = (await categoryService.ListAsync(ct)).GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        foreach (var name in FamilyCategories.Append("Serviços").Distinct())
        {
            if (!categories.ContainsKey(name))
            {
                categories[name] = Ok(await categoryService.CreateAsync(new CategoryInput(name, null), ct), "categoria " + name).Id;
            }
        }

        var itemService = Get<ItemService>();
        foreach (var service in OficinaData.Services)
        {
            Ok(await itemService.CreateAsync(new ItemInput(ItemType.Service, service.Code, service.Name, units["UN"], categories["Serviços"], null, null, 0, 0m, false, false, 3), ct),
                "serviço " + service.Code);
        }

        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var part in OficinaData.Parts)
        {
            // Peça com garantia padrão de 3 meses (CAD-02a). A família de pedido sob encomenda não fica no estoque.
            ids[part.Code] = Ok(await itemService.CreateAsync(new ItemInput(ItemType.Merchandise, part.Code, part.Name, units[part.Unit], categories[FamilyCategories[part.Family]],
                "87089990", null, 0, part.OnDemand ? 0m : 4m, false, false, 3), ct), "peça " + part.Code).Id;
        }

        var locations = Get<LocationService>();
        var list = await locations.ListAsync(new LocationListQuery(null, false), new PageRequest(1, PageRequest.MaxPageSize), ct);
        var location = list.Items.FirstOrDefault(l => l.IsDefault)?.Id
            ?? Ok(await locations.CreateAsync(new LocationInput("EST", "Estoque de peças", true), ct), "local do estoque").Id;
        var postings = Get<ManualPostingService>();
        var opening = OficinaData.Parts.Where(p => !p.OnDemand)
            .Select(p => new OpeningBalanceLineInput(ids[p.Code], location, p.Unit == "L" ? 40m : 10m + (p.Family % 7), null, p.Cost, null)).ToList();
        foreach (var chunk in opening.Chunk(400))
        {
            Ok(await postings.CreateOpeningBatchAsync(new OpeningBatchInput(day.Date.AddDays(-1), chunk), ct), "saldo inicial do estoque");
        }

        var status = await postings.OpeningStatusAsync(ct);
        Ok(await postings.CompleteOpeningAsync(new CompleteStockOpeningInput(status.Version), ct), "conclusão da implantação do estoque");
    }

    private async Task<Guid> SeedPeopleAsync()
    {
        As(OficinaData.Owner);
        var schedule = (await Get<BemAqui.HR.Application.ScheduleService>().ListAsync(ct)).FirstOrDefault(s => s.IsActive)?.Id;
        var positions = Get<PositionService>();
        var byName = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var (name, cbo) in OficinaData.Positions)
        {
            var created = Ok(await positions.CreateAsync(new PositionInput(name, cbo, null, schedule, 220m), ct), "cargo " + name);
            Ok(await positions.SetManualCostAsync(created.Id, name == "Mecânico" ? OficinaData.MechanicHourlyCost : 28m, ct), "custo-hora do cargo " + name);
            byName[name] = created.Id;
        }

        var employees = Get<EmployeeService>();
        var admission = day.Date.AddYears(-2);
        foreach (var employee in OficinaData.Employees)
        {
            var input = new EmployeeCreateInput(employee.Name, DemoDocuments.Cpf(employee.CpfSeed), employee.Birth, admission.AddDays(employee.CpfSeed * 9), byName[employee.Position], schedule,
                employee.Salary, $"F{employee.CpfSeed:000}");
            var created = Ok(await employees.CreateAsync(input, ct), "funcionário " + employee.Name);
            if (employee.UserEmail is { } email)
            {
                Ok(await employees.LinkUserAsync(created.Employee.Id, new UserLinkInput(day.UserId(email)), ct), "vínculo do usuário " + email);
            }
        }

        return byName["Mecânico"];
    }

    /// <summary>Os três modelos de etapas do segmento Oficina (o pacote do perfil não tem modelo de oficina); a Revisão é o padrão do segmento.</summary>
    private async Task SeedTemplatesAsync(Guid mechanic)
    {
        As(OficinaData.Owner);
        var service = Get<StageTemplateService>();
        foreach (var template in new[] { 'R', 'P', 'T' })
        {
            var steps = OficinaData.Steps(template).Select(s => new StageStepInput(null, s.Name, s.Code, s.Role == 'D' ? StageRole.Delivery : StageRole.Execution, s.Hours, mechanic, false, s.Checklist)).ToList();
            var created = Ok(await service.CreateAsync(new StageTemplateInput(OficinaData.TemplateName(template), "workshop", steps, null), ct), "modelo de etapas " + OficinaData.TemplateName(template));
            if (template == 'R')
            {
                Ok(await service.SetDefaultAsync(created.Id, new StageTemplateVersionInput(created.Version), ct), "modelo padrão do segmento");
            }
        }
    }

    private async Task SeedPartiesAsync()
    {
        var service = Get<PartyService>();
        var n = 0;
        async Task CreateAsync(string email, PartyKind kind, string? document, string name, string? trade, PartyRoleKind role, string user)
        {
            n++;
            As(user);
            var address = new AddressInput(AddressKind.Billing, $"01{n % 1000:000}000", "Rua Fictícia " + n, (100 + (n * 3 % 800)).ToString(System.Globalization.CultureInfo.InvariantCulture), null, "Centro", "São Paulo",
                "3550308", "SP", true);
            var phone = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"(11) 5550-{100 + (n % 100):0000}");
            var contact = new ContactInput(kind == PartyKind.PJ ? "Contato " + (trade ?? name) : name, null, email, phone, role == PartyRoleKind.Customer);
            Ok(await service.CreateAsync(new CreatePartyRequest(kind, document, name, trade, [role], Email: email, Phone: phone, BillingAddress: address, MainContact: contact), ct), "terceiro " + name);
        }

        for (var i = 0; i < OficinaData.People.Count; i++)
        {
            await CreateAsync($"cliente{i + 1:000}@oficina-clientes.example", PartyKind.PF, DemoDocuments.Cpf(1_000 + i), OficinaData.People[i], null, PartyRoleKind.Customer, OficinaData.Sales);
        }

        for (var f = 0; f < OficinaData.Fleets.Count; f++)
        {
            var fleet = OficinaData.Fleets[f];
            await CreateAsync($"frota{f + 1}@oficina-clientes.example", PartyKind.PJ, DemoDocuments.Cnpj(10 + f), fleet.Name, fleet.Trade, PartyRoleKind.Customer, OficinaData.Sales);
        }

        var suppliers = OficinaData.Suppliers.Concat([OficinaData.Landlord, OficinaData.Energy, OficinaData.Accountant, OficinaData.Payroll, OficinaData.Taxes]).ToList();
        for (var s = 0; s < suppliers.Count; s++)
        {
            await CreateAsync($"fornecedor{s + 1:00}@oficina-fornecedores.example", PartyKind.PJ, DemoDocuments.Cnpj(100 + s), suppliers[s], null, PartyRoleKind.Supplier, OficinaData.Owner);
        }
    }

    private const decimal OpeningCash = 45_000m;

    private async Task SeedFinanceAsync()
    {
        As(OficinaData.Owner);
        var opening = Get<OpeningService>();
        var cutover = day.Date.AddDays(-1);
        Ok(await opening.SetCutoverAsync(new CutoverInput(cutover), ct), "data de corte");

        // O perfil Comércio já traz a "Conta bancária principal" (destino do Pix e dos cartões do balcão): ela vira a conta movimento da oficina, sem duplicar.
        var banks = Get<BankAccountService>();
        var input = new BankAccountInput(OficinaData.BankAccountName, BankAccountKind.Bank, "077", "0001", "1234567-0", OpeningCash, cutover, true);
        var existing = (await banks.ListAsync(new BankAccountListQuery(null, false), new PageRequest(1, PageRequest.MaxPageSize), ct)).Items.FirstOrDefault(a => a.Kind == BankAccountKind.Bank);
        var account = existing is null ? Ok(await banks.CreateAsync(input, ct), "conta bancária") : Ok(await banks.UpdateAsync(existing.Id, input, ct), "conta bancária do perfil");
        var status = await opening.StatusAsync(ct);
        var lines = status.Accounts.Select(a => new OpeningBalanceLine(a.Id, a.Id == account.Id ? OpeningCash : a.Name == "Cofre" ? OficinaData.SafeOpening : 0m)).ToList();
        Ok(await opening.SaveBalancesAsync(new OpeningBalancesInput(lines), ct), "saldos de abertura");
        status = await opening.StatusAsync(ct);
        Ok(await opening.CompleteAsync(new CompleteOpeningInput("Implantação da empresa de demonstração.", status.Version), ct), "conclusão da implantação financeira");
        index = 0;
    }
}
