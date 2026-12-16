using BemAqui.BuildingBlocks.Paging;
using BemAqui.Catalog.Application;
using BemAqui.DemoScripts.Retail;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.HR.Application;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Application;
using BemAqui.Parties.Contracts;
using BemAqui.Identity.Domain;
using BemAqui.Pos.Application;
using BemAqui.Pos.Domain;
using CatalogCategoryService = BemAqui.Catalog.Application.CategoryService;
using InventoryCategoryService = BemAqui.Inventory.Application.CategoryService;

namespace BemAqui.DemoScripts.Supermercado;

internal sealed partial class SupermercadoRun
{
    /// <summary>Cadastros do primeiro dia, na ordem em que um mercado se implanta: grupos, estoque e catálogo, pessoas, terceiros, formas de pagamento, caixas e financeiro.</summary>
    public async Task SeedAsync()
    {
        day.At(7, 0);
        var owner = As(RetailDemo.Owner);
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
        await SeedTillsAsync();
    }

    private async Task SeedGroupsAsync(Guid owner)
    {
        var groups = Get<GroupService>();
        async Task GroupAsync(string name, string description, IReadOnlyList<MatrixEntry> modules, params string[] emails)
        {
            // O pacote do perfil já traz alguns grupos (ex.: Compras): reaproveita o que existe pelo nome e só cria o que falta.
            var existing = (await groups.ListAsync(ct)).FirstOrDefault(g => g.IsActive && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
            var id = existing?.Id ?? Ok(await groups.CreateAsync(new SaveGroupRequest(name, description, false, modules), owner, ct), "grupo " + name).Id;
            Ok(await groups.SetMembersAsync(id, emails.Select(day.UserId).ToList(), owner, ct), "membros do grupo " + name);
        }

        await GroupAsync("Compras", "Pedidos de compra aos fornecedores.", [new("purchasing", true, ["view", "create", "edit"]), new("inventory", true, ["view"])], RetailDemo.Buyer);
        await GroupAsync("Recebimento", "Entrada no estoque do que chegou de pedido aprovado.", [new("purchasing", true, ["view", "receive"])], RetailDemo.Stock);
        await GroupAsync("Caixa com sangria", "Sangria e suprimento no caixa, além da venda.", [new("pos", true, ["view", "create", "cash_out", "cash_in"])], RetailDemo.Cashier);
    }

    private async Task<StoreView> SeedStoreAsync()
    {
        As(RetailDemo.Owner);
        var stores = Get<StoreService>();
        var store = await StoreAsync();
        Ok(await stores.UpdateStoreAsync(store.Id, new StoreInput(store.Code, SupermercadoData.StoreName, store.StockLocationId, store.DefaultPriceListId), ct), "nome da loja");

        // Os caixas 02 e 03 (o 01 já vem do perfil), cada um com a sua conta de caixa.
        var bank = Get<BankAccountService>();
        foreach (var number in new[] { 2, 3 })
        {
            var account = Ok(await bank.CreateAsync(new BankAccountInput($"Caixa PDV {number:00}", BankAccountKind.Cash, null, null, null, 0m, day.Date.AddDays(-1), false), ct), "conta do caixa " + number);
            Ok(await stores.CreateRegisterAsync(store.Id, new RegisterInput(number, account.Id, RegisterUiMode.Touch), ct), "caixa " + number);
        }

        // Só cupom não fiscal na demonstração (D4 da ADR 0063): o emissor fiscal fica desligado, nenhuma nota é emitida.
        store = await StoreAsync();
        Ok(await stores.SetNonFiscalModeAsync(store.Id, new NonFiscalModeInput(true, true, StoreService.Terms().Version, store.Version), ct), "modo não fiscal da loja");
        return await StoreAsync();
    }

    private async Task SeedCatalogAsync(StoreView store)
    {
        As(RetailDemo.Owner);
        var unitService = Get<UnitService>();
        var units = (await unitService.ListAsync(true, ct)).ToDictionary(u => u.Code, u => u.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var (code, name) in new[] { ("UN", "Unidade"), ("KG", "Quilograma") })
        {
            if (!units.ContainsKey(code))
            {
                units[code] = Ok(await unitService.CreateAsync(new UnitInput(code, name), ct), "unidade " + code).Id;
            }
        }

        var inventoryCategories = Get<InventoryCategoryService>();
        var inventoryIds = (await inventoryCategories.ListAsync(ct)).GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        var catalogCategories = Get<CatalogCategoryService>();
        var catalogIds = (await catalogCategories.ListAsync(true, ct)).GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        foreach (var (name, i) in SupermercadoData.Categories.Select((n, i) => (n, i)))
        {
            if (!inventoryIds.ContainsKey(name))
            {
                inventoryIds[name] = Ok(await inventoryCategories.CreateAsync(new CategoryInput(name, null), ct), "categoria de estoque " + name).Id;
            }

            if (!catalogIds.ContainsKey(name))
            {
                catalogIds[name] = Ok(await catalogCategories.CreateAsync(new ProductCategoryInput(name, null, i + 1, null, null), ct), "categoria de produto " + name).Id;
            }
        }

        var itemService = Get<ItemService>();
        var productService = Get<ProductService>();
        var itemIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var p in SupermercadoData.Products)
        {
            var minStock = p.TracksLot ? 0m : Math.Round((decimal)p.DailyDemand * 3m, p.Weighable ? 1 : 0, MidpointRounding.AwayFromZero);
            var item = Ok(await itemService.CreateAsync(new ItemInput(ItemType.Merchandise, p.Code, p.Name, units[p.Unit], inventoryIds[p.Category], p.Ncm, null, 0, minStock, p.TracksLot, false, null), ct), "item " + p.Code);
            itemIds[p.Code] = item.Id;
            Ok(await productService.CreateAsync(new ProductCreateInput(p.Name, catalogIds[p.Category], item.Id, null, p.Plu, p.Weighable, true, false, p.Price, [new BarcodeInput(p.Gtin, null)]), ct),
                "produto " + p.Code);
        }

        // Saldo inicial do estoque: 38 dias de venda dos itens de pedido mensal e 8 dos de pedido semanal (hortifrúti, açougue, frios, padaria), no depósito da loja.
        var postings = Get<ManualPostingService>();
        var opening = SupermercadoData.Products.Select(p =>
        {
            var weekly = SupermercadoData.Suppliers[p.Supplier].Weekly;
            var qty = Math.Max(p.Weighable ? 2m : 6m, (decimal)p.DailyDemand * (weekly ? 8 : 38));
            qty = p.Weighable ? Math.Round(qty, 1, MidpointRounding.AwayFromZero) : Math.Ceiling(qty);
            return new OpeningBalanceLineInput(itemIds[p.Code], store.StockLocationId, qty, null, p.Cost, p.TracksLot ? "INICIAL" : null);
        }).ToList();
        foreach (var chunk in opening.Chunk(400))
        {
            Ok(await postings.CreateOpeningBatchAsync(new OpeningBatchInput(day.Date.AddDays(-1), chunk), ct), "saldo inicial do estoque");
        }

        var status = await postings.OpeningStatusAsync(ct);
        Ok(await postings.CompleteOpeningAsync(new CompleteStockOpeningInput(status.Version), ct), "conclusão da implantação do estoque");
    }

    private async Task SeedPeopleAsync()
    {
        As(RetailDemo.Owner);
        var schedule = (await Get<ScheduleService>().ListAsync(ct)).FirstOrDefault(s => s.IsActive)?.Id;
        var positions = Get<PositionService>();
        var byName = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var name in SupermercadoData.Positions)
        {
            var monthly = SupermercadoData.Employees.Where(e => e.Position == name).Select(e => e.Salary).DefaultIfEmpty(2_000m).Average();
            var created = Ok(await positions.CreateAsync(new PositionInput(name, null, null, schedule, 220m), ct), "cargo " + name);
            Ok(await positions.SetManualCostAsync(created.Id, Math.Round(monthly * 1.7m / 220m, 2), ct), "custo-hora do cargo " + name);
            byName[name] = created.Id;
        }

        var employees = Get<EmployeeService>();
        var admission = day.Date.AddYears(-2);
        foreach (var employee in SupermercadoData.Employees)
        {
            var created = Ok(await employees.CreateAsync(new EmployeeCreateInput(employee.Name, RetailDemo.TestCpf(employee.CpfSeed), employee.Birth, admission.AddDays(employee.CpfSeed * 5), byName[employee.Position],
                schedule, employee.Salary, $"F{employee.CpfSeed:000}"), ct), "funcionário " + employee.Name);
            var email = employee.Position switch
            {
                "Gerente de loja" => RetailDemo.Manager,
                "Operador de caixa" when employee.CpfSeed == 103 => RetailDemo.Cashier,
                "Estoquista" => RetailDemo.Stock,
                _ => null,
            };
            if (email is not null)
            {
                Ok(await employees.LinkUserAsync(created.Employee.Id, new UserLinkInput(day.UserId(email)), ct), "vínculo do usuário " + email);
            }
        }
    }

    private async Task SeedPartiesAsync()
    {
        As(RetailDemo.Owner);
        var service = Get<PartyService>();
        var address = new AddressInput(AddressKind.Billing, "01001000", "Rua Fictícia", "100", null, "Centro", "São Paulo", "3550308", "SP", true);
        var n = 0;
        foreach (var supplier in SupermercadoData.Suppliers)
        {
            n++;
            Ok(await service.CreateAsync(new CreatePartyRequest(PartyKind.PJ, RetailDemo.TestCnpj(n), supplier.Name, null, [PartyRoleKind.Supplier], Notes: "Cadastro fictício de demonstração.",
                BillingAddress: address), ct), "fornecedor " + supplier.Name);
        }

        foreach (var bill in SupermercadoData.MonthlyBills.Select(b => b.Party).Distinct())
        {
            n++;
            Ok(await service.CreateAsync(new CreatePartyRequest(PartyKind.PJ, RetailDemo.TestCnpj(n), bill, null, [PartyRoleKind.Supplier], Notes: "Cadastro fictício de demonstração.",
                BillingAddress: address), ct), "fornecedor " + bill);
        }

        As(RetailDemo.Manager);
        foreach (var (name, i) in SupermercadoData.Customers.Select((c, i) => (c, i)))
        {
            Ok(await service.CreateAsync(new CreatePartyRequest(PartyKind.PF, RetailDemo.TestCpf(500 + i), name, null, [PartyRoleKind.Customer], Notes: "Cadastro fictício de demonstração."), ct), "cliente " + name);
        }
    }

    private async Task SeedPaymentAsync()
    {
        As(RetailDemo.Owner);
        var bankId = await BankAccountAsync();
        var methods = Get<PaymentMethodService>();
        var all = (await methods.ListAsync(true, new PageRequest(1, PageRequest.MaxPageSize), ct)).Items;
        if (!all.Any(m => m.Type == PaymentMethodType.OnAccount))
        {
            Ok(await methods.CreateAsync(new PaymentMethodRequest("Fiado", PaymentMethodType.OnAccount, bankId, null, "05"), ct), "forma de pagamento Fiado");
        }

        // Taxas da maquininha (a adquirente real fica fora da demonstração): débito D+1, crédito à vista D+30, parcelado D+30.
        var from = day.Date.AddYears(-1);
        foreach (var method in all)
        {
            var fee = method.Type switch
            {
                PaymentMethodType.Debit => (1.39m, 1),
                PaymentMethodType.Credit => (2.49m, 30),
                PaymentMethodType.CreditInstallments => (3.99m, 30),
                _ => (0m, 0),
            };
            if (fee.Item1 > 0)
            {
                Ok(await methods.AddFeeAsync(method.Id, new AcquirerFeeInput(CardBrand.Any, method.Type == PaymentMethodType.CreditInstallments ? 2 : 1, fee.Item1, fee.Item2, from), ct), "taxa de " + method.Name);
            }
        }

        var terms = Get<PaymentTermService>();
        var existing = (await terms.ListAsync(true, new PageRequest(1, PageRequest.MaxPageSize), ct)).Items.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var days in SupermercadoData.TermDays.Where(d => d > 0))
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
        As(RetailDemo.Owner);
        var opening = Get<OpeningService>();
        var cutover = day.Date.AddDays(-1);
        Ok(await opening.SetCutoverAsync(new CutoverInput(cutover), ct), "data de corte");
        var status = await opening.StatusAsync(ct);
        var lines = status.Accounts.Select(a => new OpeningBalanceLine(a.Id,
            a.Name.Contains("bancária", StringComparison.OrdinalIgnoreCase) ? 95_000m : a.Name.Contains("Cofre", StringComparison.OrdinalIgnoreCase) ? 4_000m : 0m)).ToList();
        Ok(await opening.SaveBalancesAsync(new OpeningBalancesInput(lines), ct), "saldos de abertura");
        status = await opening.StatusAsync(ct);
        Ok(await opening.CompleteAsync(new CompleteOpeningInput("Implantação da empresa de demonstração.", status.Version), ct), "conclusão da implantação financeira");
        index = 0;
    }
}
