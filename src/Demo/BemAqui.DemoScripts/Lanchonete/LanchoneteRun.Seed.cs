using BemAqui.BuildingBlocks.Paging;
using BemAqui.Catalog.Application;
using BemAqui.DemoScripts.Retail;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.HR.Application;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Identity.Domain;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Application;
using BemAqui.Parties.Contracts;
using BemAqui.Pos.Application;
using CatalogCategoryService = BemAqui.Catalog.Application.CategoryService;
using InventoryCategoryService = BemAqui.Inventory.Application.CategoryService;

namespace BemAqui.DemoScripts.Lanchonete;

internal sealed partial class LanchoneteRun
{
    /// <summary>Cadastros do primeiro dia: grupos, loja, insumos e cardápio (com os kits), pessoas, terceiros, formas de pagamento, financeiro e o PIN do caixa.</summary>
    public async Task SeedAsync()
    {
        day.At(7, 0);
        var owner = As(LanchoneteData.Owner);
        await SeedGroupsAsync(owner);
        day.At(7, 20);
        var store = await SeedStoreAsync();
        day.At(8, 0);
        await SeedCatalogAsync(store);
        day.At(10, 0);
        await SeedPeopleAsync();
        day.At(11, 0);
        await SeedPartiesAsync();
        day.At(12, 0);
        await SeedPaymentAsync();
        day.At(13, 0);
        await SeedFinanceAsync();
        day.At(14, 0);
        await SeedTillAsync();
    }

    private async Task SeedGroupsAsync(Guid owner)
    {
        var groups = Get<GroupService>();
        async Task GroupAsync(string name, string description, IReadOnlyList<MatrixEntry> modules, params string[] emails)
        {
            var existing = (await groups.ListAsync(ct)).FirstOrDefault(g => g.IsActive && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
            var id = existing?.Id ?? Ok(await groups.CreateAsync(new SaveGroupRequest(name, description, false, modules), owner, ct), "grupo " + name).Id;
            Ok(await groups.SetMembersAsync(id, emails.Select(day.UserId).ToList(), owner, ct), "membros do grupo " + name);
        }

        // O financeiro também compra e recebe os insumos e lança o inventário (a lanchonete não tem comprador); o dono aprova.
        await GroupAsync("Compras e estoque", "Pedidos aos fornecedores, recebimento e inventário dos insumos.",
            [new("purchasing", true, ["view", "create", "edit", "receive"]), new("inventory", true, ["view", "adjust"])], LanchoneteData.Finance);
        await GroupAsync("Caixa com sangria", "Sangria e suprimento no caixa, além da venda.", [new("pos", true, ["view", "create", "cash_out", "cash_in"])], LanchoneteData.Cashier);
    }

    private async Task<StoreView> SeedStoreAsync()
    {
        As(LanchoneteData.Owner);
        var stores = Get<StoreService>();
        var store = await StoreAsync();
        Ok(await stores.UpdateStoreAsync(store.Id, new StoreInput(store.Code, LanchoneteData.StoreName, store.StockLocationId, store.DefaultPriceListId), ct), "nome da loja");

        // Só cupom não fiscal na demonstração (D4 da ADR 0063): nenhuma NFC-e é emitida.
        store = await StoreAsync();
        Ok(await stores.SetNonFiscalModeAsync(store.Id, new NonFiscalModeInput(true, true, StoreService.Terms().Version, store.Version), ct), "modo não fiscal da loja");
        return await StoreAsync();
    }

    private async Task SeedCatalogAsync(StoreView store)
    {
        As(LanchoneteData.Owner);
        var unitService = Get<UnitService>();
        var units = (await unitService.ListAsync(true, ct)).ToDictionary(u => u.Code, u => u.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (code, name) in new[] { ("UN", "Unidade"), ("KG", "Quilograma"), ("L", "Litro") })
        {
            if (!units.ContainsKey(code))
            {
                units[code] = Ok(await unitService.CreateAsync(new UnitInput(code, name), ct), "unidade " + code).Id;
            }
        }

        var inventoryCategories = Get<InventoryCategoryService>();
        var inventoryIds = (await inventoryCategories.ListAsync(ct)).GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        foreach (var name in new[] { "Insumos", "Bebidas", "Cardápio" })
        {
            if (!inventoryIds.ContainsKey(name))
            {
                inventoryIds[name] = Ok(await inventoryCategories.CreateAsync(new CategoryInput(name, null), ct), "categoria de estoque " + name).Id;
            }
        }

        var catalogCategories = Get<CatalogCategoryService>();
        var catalogIds = (await catalogCategories.ListAsync(true, ct)).GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        foreach (var (name, i) in LanchoneteData.Categories.Select((n, i) => (n, i)))
        {
            if (!catalogIds.ContainsKey(name))
            {
                catalogIds[name] = Ok(await catalogCategories.CreateAsync(new ProductCategoryInput(name, null, i + 1, null, null), ct), "categoria de produto " + name).Id;
            }
        }

        // Os 35 insumos (as bebidas são de revenda), com o mínimo de 2 dias de uso; o bacon com mínimo alto (o estoque dele fica abaixo depois do reajuste).
        var itemService = Get<ItemService>();
        var itemIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var s in LanchoneteData.Supplies)
        {
            var use = (decimal)LanchoneteData.DailyUse(s);
            var min = s.Code == LanchoneteData.BaconCode ? Math.Round(use * 9m, 1) : s.Unit == "UN" ? Math.Ceiling(use * 2m) : Math.Round(use * 2m, 1);
            var item = Ok(await itemService.CreateAsync(new ItemInput(ItemType.Merchandise, s.Code, s.Name, units[s.Unit], inventoryIds[s.Resale ? "Bebidas" : "Insumos"], null, null, 0, min, false, false, null), ct),
                "insumo " + s.Code);
            itemIds[s.Code] = item.Id;
        }

        // O cardápio: a bebida vende o próprio insumo; o resto é kit dos insumos (o item do kit não tem estoque próprio).
        var productService = Get<ProductService>();
        var kits = Get<KitService>();
        var sequence = 0;
        foreach (var p in LanchoneteData.Products)
        {
            sequence++;
            Guid itemId;
            if (p.Kind == LcKind.Drink)
            {
                itemId = itemIds[p.Parts[0].Supply];
            }
            else
            {
                itemId = Ok(await itemService.CreateAsync(new ItemInput(ItemType.Finished, p.Code, p.Name, units["UN"], inventoryIds["Cardápio"], LanchoneteData.MenuNcm, null, 0, 0m, false, false, null), ct),
                    "item do produto " + p.Code).Id;
            }

            var product = Ok(await productService.CreateAsync(new ProductCreateInput(p.Name, catalogIds[p.Category], itemId, null, null, false, true, false, p.Price,
                [new BarcodeInput(RetailDemo.InternalGtin13(5000 + sequence), null)]), ct), "produto " + p.Code);
            if (p.Kind == LcKind.Drink)
            {
                continue;
            }

            var components = p.Parts.GroupBy(x => x.Supply, StringComparer.Ordinal).Select(g => new KitComponentInput(itemIds[g.Key], g.Sum(x => x.Qty))).ToList();
            var current = Ok(await kits.GetAsync(product.Id, ct), "kit de " + p.Code);
            Ok(await kits.SaveAsync(product.Id, new KitInput(true, components, current.Version), ct), "composição do kit " + p.Code);
        }

        // Saldo inicial dos insumos: 5 dias de uso, no estoque da loja.
        var postings = Get<ManualPostingService>();
        var opening = LanchoneteData.Supplies.Select(s =>
        {
            var qty = (decimal)LanchoneteData.DailyUse(s) * 5m;
            qty = s.Unit == "UN" ? Math.Max(6m, Math.Ceiling(qty)) : Math.Max(1m, Math.Round(qty, 1, MidpointRounding.AwayFromZero));
            return new OpeningBalanceLineInput(itemIds[s.Code], store.StockLocationId, qty, null, LanchoneteData.CostAt(s, 0), null);
        }).ToList();
        Ok(await postings.CreateOpeningBatchAsync(new OpeningBatchInput(day.Date.AddDays(-1), opening), ct), "saldo inicial do estoque");
        var status = await postings.OpeningStatusAsync(ct);
        Ok(await postings.CompleteOpeningAsync(new CompleteStockOpeningInput(status.Version), ct), "conclusão da implantação do estoque");
    }

    private async Task SeedPeopleAsync()
    {
        As(LanchoneteData.Owner);
        var schedule = (await Get<ScheduleService>().ListAsync(ct)).FirstOrDefault(s => s.IsActive)?.Id;
        var positions = Get<PositionService>();
        var byName = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var name in LanchoneteData.Employees.Select(e => e.Position).Distinct())
        {
            var monthly = LanchoneteData.Employees.Where(e => e.Position == name).Average(e => e.Salary);
            var created = Ok(await positions.CreateAsync(new PositionInput(name, null, null, schedule, 220m), ct), "cargo " + name);
            Ok(await positions.SetManualCostAsync(created.Id, Math.Round(monthly * 1.7m / 220m, 2), ct), "custo-hora do cargo " + name);
            byName[name] = created.Id;
        }

        var employees = Get<EmployeeService>();
        var admission = day.Date.AddYears(-1);
        foreach (var employee in LanchoneteData.Employees)
        {
            var birth = new DateOnly(1985 + (employee.CpfSeed % 15), 1 + (employee.CpfSeed % 12), 1 + (employee.CpfSeed % 27));
            var created = Ok(await employees.CreateAsync(new EmployeeCreateInput(employee.Name, RetailDemo.TestCpf(employee.CpfSeed), birth, admission.AddDays(employee.CpfSeed % 60),
                byName[employee.Position], schedule, employee.Salary, $"L{employee.CpfSeed:000}"), ct), "funcionário " + employee.Name);
            if (employee.Email is { } email)
            {
                Ok(await employees.LinkUserAsync(created.Employee.Id, new UserLinkInput(day.UserId(email)), ct), "vínculo do usuário " + email);
            }
        }
    }

    private async Task SeedPartiesAsync()
    {
        As(LanchoneteData.Owner);
        var service = Get<PartyService>();
        var address = new AddressInput(AddressKind.Billing, "01001000", "Rua Fictícia", "200", null, "Centro", "São Paulo", "3550308", "SP", true);
        var n = 40;
        foreach (var name in LanchoneteData.Suppliers.Concat(LanchoneteData.MonthlyBills.Select(b => b.Party).Distinct()))
        {
            n++;
            Ok(await service.CreateAsync(new CreatePartyRequest(PartyKind.PJ, RetailDemo.TestCnpj(n), name, null, [PartyRoleKind.Supplier], Notes: "Cadastro fictício de demonstração.",
                BillingAddress: address), ct), "fornecedor " + name);
        }

        foreach (var (name, i) in LanchoneteData.Customers.Select((c, i) => (c, i)))
        {
            Ok(await service.CreateAsync(new CreatePartyRequest(PartyKind.PF, RetailDemo.TestCpf(700 + i), name, null, [PartyRoleKind.Customer], Notes: "Cadastro fictício de demonstração."), ct),
                "cliente " + name);
        }
    }

    private async Task SeedPaymentAsync()
    {
        As(LanchoneteData.Owner);
        var bankId = await BankAccountAsync();
        var methods = Get<PaymentMethodService>();
        var all = (await methods.ListAsync(true, new PageRequest(1, PageRequest.MaxPageSize), ct)).Items;
        if (!all.Any(m => m.Type == PaymentMethodType.OnAccount))
        {
            Ok(await methods.CreateAsync(new PaymentMethodRequest("Fiado", PaymentMethodType.OnAccount, bankId, null, "05"), ct), "forma de pagamento Fiado");
        }

        // Taxas da maquininha do plano: débito 1,4% em D+1 e crédito 3,2% em D+30.
        await RetailCounter.AddAcquirerFeesAsync(methods, day.Date.AddYears(-1), ct, debit: 1.4m, credit: 3.2m, installments: 3.99m);

        var terms = Get<PaymentTermService>();
        var existing = (await terms.ListAsync(true, new PageRequest(1, PageRequest.MaxPageSize), ct)).Items.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var days in LanchoneteData.SupplierTerms.Where(d => d > 0).Distinct())
        {
            var name = $"{days} dias";
            if (!existing.Contains(name))
            {
                Ok(await terms.CreateAsync(new PaymentTermInput(name, [new Installment(days, 100m)]), ct), "condição " + name);
            }
        }
    }

    private async Task<Guid> BankAccountAsync() =>
        (await Get<OpeningService>().StatusAsync(ct)).Accounts.FirstOrDefault(a => a.Name.Contains("bancária", StringComparison.OrdinalIgnoreCase))?.Id
            ?? (await Get<OpeningService>().StatusAsync(ct)).Accounts[0].Id;

    private async Task SeedFinanceAsync()
    {
        As(LanchoneteData.Owner);
        var opening = Get<OpeningService>();
        Ok(await opening.SetCutoverAsync(new CutoverInput(day.Date.AddDays(-1)), ct), "data de corte");
        var status = await opening.StatusAsync(ct);
        var lines = status.Accounts.Select(a => new OpeningBalanceLine(a.Id,
            a.Name.Contains("bancária", StringComparison.OrdinalIgnoreCase) ? LanchoneteData.OpeningBank : a.Name.Contains("Cofre", StringComparison.OrdinalIgnoreCase) ? 500m : 0m)).ToList();
        Ok(await opening.SaveBalancesAsync(new OpeningBalancesInput(lines), ct), "saldos de abertura");
        status = await opening.StatusAsync(ct);
        Ok(await opening.CompleteAsync(new CompleteOpeningInput("Implantação da empresa de demonstração.", status.Version), ct), "conclusão da implantação financeira");
        index = 0;
    }

    /// <summary>O PIN da caixa e do atendente (os dois têm login), o PIN de supervisor da gerente e a primeira entrada no caixa 01.</summary>
    private async Task SeedTillAsync()
    {
        As(LanchoneteData.Owner);
        var pins = Get<PosPinService>();
        foreach (var email in new[] { LanchoneteData.Cashier, LanchoneteData.Attendant })
        {
            Ok(await pins.SetMineAsync(day.UserId(email), true, new SetPosPinInput(RetailDemo.OperatorPin, RetailDemo.OperatorPin), ct), "PIN de " + email);
        }

        await RetailCounter.SupervisorAsync(pins, Get<PosOfflineAccessService>(), day.UserId(LanchoneteData.Manager), ct);

        var till = await TillAsync();
        await LoginAsync(till, LanchoneteData.Cashier);
    }
}
