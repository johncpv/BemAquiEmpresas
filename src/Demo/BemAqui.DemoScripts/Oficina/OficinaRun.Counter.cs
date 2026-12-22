using System.Globalization;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Catalog.Application;
using BemAqui.DemoScripts.Retail;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Inventory.Contracts;
using BemAqui.Pos.Application;
using BemAqui.SharedKernel;
using CatalogCategoryService = BemAqui.Catalog.Application.CategoryService;

namespace BemAqui.DemoScripts.Oficina;

/// <summary>O óleo de uma troca de óleo aprovada que o cliente compra no balcão: o cliente, a classe do veículo e o minuto da venda.</summary>
internal sealed record CounterOil(Guid Customer, int VehicleClass, int Minute);

/// <summary>
/// DEMO-08b: o caixa do balcão de peças (decisão do PO de 16/12/2026: "não existe oficina sem PDV"). A loja e o caixa 01 vêm do perfil Comércio (pacote
/// <c>pos.retail</c>); o roteiro renomeia a loja, liga ao estoque da oficina, cadastra as 48 peças de balcão no catálogo e vende pelo mesmo caminho do aparelho
/// real (<see cref="RetailTill"/>): abertura com fundo de troco, vendas avulsas de peça (Pix, cartão e dinheiro), o óleo das trocas de óleo comprado no balcão
/// e o fechamento com contagem. A venda baixa o estoque pelo PDV.
/// </summary>
internal sealed partial class OficinaRun
{
    private static readonly string[] Brands = ["Visa", "Mastercard", "Elo", "Visa", "Mastercard"];

    /// <summary>Óleos das trocas de óleo aprovadas hoje que o cliente compra no balcão (só dentro do dia; nada fica entre os dias).</summary>
    private readonly List<CounterOil> counterOil = [];

    private Guid? counterOperator;

    /// <summary>O balcão no primeiro dia: a loja do perfil vira o "Balcão de peças" no estoque da oficina, cupom não fiscal, as 48 peças no catálogo, as taxas da maquininha e o PIN do caixa.</summary>
    private async Task SeedCounterAsync()
    {
        As(OficinaData.Owner);
        var stores = Get<StoreService>();
        var list = await stores.ListAsync(ct);
        var store = list.Count > 0 ? list[0] : throw new InvalidOperationException("Roteiro da oficina: o perfil Comércio não criou a loja do balcão (pacote pos.retail).");
        Ok(await stores.UpdateStoreAsync(store.Id, new StoreInput(store.Code, OficinaData.CounterStoreName, await DefaultLocationAsync(), store.DefaultPriceListId), ct), "balcão de peças");

        // Só cupom não fiscal na demonstração (D4 da ADR 0063): o recibo sai com "NÃO É DOCUMENTO FISCAL" e nenhuma NFC-e é emitida.
        store = (await stores.ListAsync(ct))[0];
        Ok(await stores.SetNonFiscalModeAsync(store.Id, new NonFiscalModeInput(true, true, StoreService.Terms().Version, store.Version), ct), "modo não fiscal do balcão");

        var categories = Get<CatalogCategoryService>();
        var categoryIds = (await categories.ListAsync(true, ct)).GroupBy(c => c.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        var products = Get<ProductService>();
        var sequence = 0;
        foreach (var part in OficinaData.CounterParts)
        {
            var category = FamilyCategories[part.Family];
            if (!categoryIds.TryGetValue(category, out var categoryId))
            {
                categoryId = Ok(await categories.CreateAsync(new ProductCategoryInput(category, null, categoryIds.Count + 1, null, null), ct), "categoria do balcão " + category).Id;
                categoryIds[category] = categoryId;
            }

            sequence++;
            Ok(await products.CreateAsync(new ProductCreateInput(part.Name, categoryId, await ItemAsync(part.Code), null, null, false, true, false, part.Price,
                [new BarcodeInput(RetailDemo.InternalGtin13(sequence), null)]), ct), "produto do balcão " + part.Code);
        }

        await RetailCounter.AddAcquirerFeesAsync(Get<PaymentMethodService>(), day.Date.AddYears(-1), ct);

        var pins = Get<PosPinService>();
        var cashier = day.UserId(OficinaData.Cashier);
        Ok(await pins.SetMineAsync(cashier, true, new SetPosPinInput(RetailDemo.OperatorPin, RetailDemo.OperatorPin), ct), "PIN do caixa@");
        await RetailCounter.SupervisorAsync(pins, Get<PosOfflineAccessService>(), day.UserId(OficinaData.Sales), ct);
        var till = await TillAsync();
        Ok(await pins.LoginAsync(till.Identity, new PosPinLoginInput(cashier, RetailDemo.OperatorPin), RetailCounter.DemoHost, null, ct), "primeira entrada no caixa do balcão");
    }

    /// <summary>O aparelho do caixa 01, registrado de novo quando a cadeia em memória não é a do aparelho ativo (outro processo, modelo restaurado).</summary>
    private async Task<TillState> TillAsync()
    {
        As(OficinaData.Owner);
        var store = (await Get<StoreService>().ListAsync(ct))[0];
        var register = store.Registers.Where(r => r.IsActive).OrderBy(r => r.Number).First();
        if (RetailTill.TryGet(day.TenantId, register.Id, out var state) && RetailTill.IsCurrent(state, register))
        {
            return state;
        }

        return await RetailTill.RegisterAsync(Get<RegisterDeviceService>(), day.TenantId, day.UserId(OficinaData.Owner), store.Code, store.Id, register.Id, register.Number, ct);
    }

    /// <summary>A caixa entra por PIN às 7h30 (a sessão por PIN vale 12 horas); o primeiro dia só implanta (o catálogo do caixa desce do outbox no fim do dia).</summary>
    private async Task CounterLoginAsync(int at)
    {
        if (at <= 0)
        {
            return;
        }

        var till = await TillAsync();
        var cashier = day.UserId(OficinaData.Cashier);
        Ok(await Get<PosPinService>().LoginAsync(till.Identity, new PosPinLoginInput(cashier, RetailDemo.OperatorPin), RetailCounter.DemoHost, null, ct), "entrada no caixa do balcão");
        counterOperator = cashier;
    }

    /// <summary>
    /// As vendas do balcão no dia, subidas depois do expediente da oficina (como o aparelho que sobe a fila), sempre depois do recebimento de compra da manhã
    /// (o mesmo padrão do supermercado: recebimento primeiro, venda depois). Avulsas de 8 a 16 por dia útil (5 a 8 no sábado) e o óleo das trocas de óleo.
    /// </summary>
    private async Task CounterDayAsync(int at)
    {
        if (at <= 0 || counterOperator is not { } operatorId)
        {
            return;
        }

        var till = await TillAsync();
        var catalog = await RetailCounter.CatalogAsync(Get<PosCatalogSyncService>(), till, ct);
        var rng = day.Stream(at, "balcao");
        var close = OficinaData.CounterCloseMinute(day.Date);
        var walkIns = day.Date.DayOfWeek == DayOfWeek.Saturday ? rng.Between(5, 8) : rng.Between(8, 16);
        var coupons = new List<(int Minute, int Second, IReadOnlyList<TillLine> Lines, Guid? Customer)>();
        for (var i = 0; i < walkIns; i++)
        {
            coupons.Add((rng.Between(OficinaData.CounterOpenMinute, close - 1), rng.Between(0, 59), WalkInLines(catalog, rng), null));
        }

        foreach (var oil in counterOil)
        {
            coupons.Add((oil.Minute, rng.Between(0, 59), [Line(catalog, OficinaData.PartOf(OficinaData.OilFamily, oil.VehicleClass), 4)], oil.Customer));
        }

        var ordered = coupons.OrderBy(c => c.Minute).ThenBy(c => c.Second).ToList();
        var events = new List<TillEvent>();
        var session = Guid.CreateVersion7();
        var cashId = catalog.Methods["Cash"].Id;
        var openAt = RetailCounter.AtMinute(day.Date, OficinaData.CounterOpenMinute - 5);
        events.Add(RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.Open(till, session, openAt, operatorId, OficinaData.CounterFloatCents), openAt));
        var cash = OficinaData.CounterFloatCents;
        var byMethod = new Dictionary<Guid, long>();
        foreach (var (minute, second, lines, customer) in ordered)
        {
            var saleAt = RetailCounter.AtMinute(day.Date, minute, second);
            var tender = CounterTender(catalog, rng, lines.Sum(RetailTill.LineCents), customer is not null);
            var (_, payload) = RetailTill.Sale(till, session, saleAt, operatorId, lines, tender, customer);
            events.Add(RetailTill.Seal(till, PosEventIngestion.SaleKind, payload, saleAt));
            byMethod[tender.MethodId] = byMethod.GetValueOrDefault(tender.MethodId) + tender.AmountCents;
            if (tender.MethodId == cashId)
            {
                cash += tender.AmountCents;
            }
        }

        // Fechamento com contagem às cegas: o caixa confere e bate (o fundo de troco fica na gaveta).
        var closeAt = RetailCounter.AtMinute(day.Date, close + 10);
        events.Add(RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.CountStarted(session, closeAt, operatorId), closeAt));
        var countedAt = closeAt.AddMinutes(4);
        var counts = byMethod.Where(m => m.Key != cashId).Select(m => (m.Key, m.Value)).Append((cashId, cash)).ToList();
        events.Add(RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.Counted(session, countedAt, operatorId, Math.Min(OficinaData.CounterFloatCents, cash), ordered.Count, counts), countedAt));
        await RetailTill.FlushAsync(Get<PosEventIngestion>(), Get<SyncDivergenceService>(), till, events, t => RetailCounter.AdvanceTo(day, t), ct);
    }

    private static TillLine Line(RetailCatalog catalog, WorkshopPart part, double quantity) =>
        catalog.Items.TryGetValue(part.Name, out var pdv)
            ? new TillLine(pdv.ProductId, part.Name, part.Unit, false, quantity, pdv.PriceCents, pdv.Version, null)
            : throw new InvalidOperationException("Roteiro da oficina: a peça não desceu para o caixa do balcão: " + part.Code);

    /// <summary>Venda avulsa: 60% leva uma peça só, o resto duas ou três; óleo e aditivo de 1 a 4 litros, palheta e lâmpada um par, o resto 1 ou 2.</summary>
    private static List<TillLine> WalkInLines(RetailCatalog catalog, DemoRandom rng)
    {
        var count = rng.Between(1, 100) <= 60 ? 1 : rng.Between(2, 3);
        var picked = new Dictionary<string, TillLine>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var family = OficinaData.CounterFamilies[rng.Between(0, OficinaData.CounterFamilies.Count - 1)];
            var part = OficinaData.PartOf(family, rng.Between(0, OficinaData.Classes.Count - 1));
            if (picked.ContainsKey(part.Code))
            {
                continue;
            }

            var quantity = part.Unit == "L" ? rng.Between(1, 4) : family is 30 or 31 ? 1 : rng.Between(1, 100) <= 80 ? 1 : 2;
            picked[part.Code] = Line(catalog, part, quantity);
        }

        return [.. picked.Values];
    }

    /// <summary>Forma de pagamento: dinheiro 25% (só na venda avulsa), Pix 35%, débito 20%, crédito à vista 20%.</summary>
    private static TillTender CounterTender(RetailCatalog catalog, DemoRandom rng, long total, bool withCustomer)
    {
        TillTender Tender(string type, long? received = null, string? brand = null, int? installments = null, string? nsu = null)
        {
            var (id, name) = catalog.Methods[type];
            return new TillTender(id, name, type, total, received, brand, installments, nsu);
        }

        string Nsu() => rng.Between(100_000, 999_999).ToString(CultureInfo.InvariantCulture);
        var roll = rng.Between(0, 99);
        if (roll < 25 && !withCustomer)
        {
            return Tender("Cash", (total + 999) / 1000 * 1000);
        }

        if (roll < 60)
        {
            return Tender("Pix");
        }

        return roll < 80 ? Tender("Debit", null, rng.Pick(Brands), null, Nsu()) : Tender("Credit", null, rng.Pick(Brands), 1, Nsu());
    }

    /// <summary>
    /// Toda segunda-feira o comprador repõe as peças do balcão que ficaram abaixo do ponto de pedido (o saldo do estoque já tem a baixa das vendas do caixa),
    /// num pedido à distribuidora; o almoxarifado recebe no dia seguinte, antes de o caixa abrir.
    /// </summary>
    private async Task ReplenishCounterAsync(int at)
    {
        if (at <= 0 || day.Date.DayOfWeek != DayOfWeek.Monday)
        {
            return;
        }

        As(OficinaData.Buyer);
        var location = await DefaultLocationAsync();
        var parts = new List<(Guid Id, WorkshopPart Part)>();
        foreach (var part in OficinaData.CounterParts)
        {
            parts.Add((await ItemAsync(part.Code), part));
        }

        var balances = (await Get<IStockBalances>().GetAsync(parts.Select(p => p.Id).ToList(), location, ct)).GroupBy(b => b.ItemId).ToDictionary(g => g.Key, g => g.Sum(b => b.OnHand));
        var lines = new List<(WorkshopPart Part, decimal Qty, decimal Price)>();
        foreach (var (id, part) in parts)
        {
            var onHand = balances.GetValueOrDefault(id);
            var (point, target) = OficinaData.CounterStock(part);
            if (onHand < point)
            {
                lines.Add((part, Math.Ceiling(target - Math.Max(0m, onHand)), part.Cost));
            }
        }

        if (lines.Count > 0)
        {
            await CreateOrderAsync(OficinaData.Suppliers[0], null, "Reposição do balcão de peças (abaixo do ponto de pedido).", lines);
        }
    }

    /// <summary>A manhã da vitrine no balcão: o Pix e os cartões que venceram baixados, e o caixa aberto com as primeiras vendas do dia (domingo o balcão fica fechado).</summary>
    private async Task OpenCounterTodayAsync()
    {
        if (day.Date.DayOfWeek == DayOfWeek.Sunday)
        {
            return;
        }

        try
        {
            await SettleCounterAsync();
            await OpenCounterNowAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            Note("balcão aberto na vitrine", Error.Conflict("open_today", ex.Message));
        }
    }

    /// <summary>O recebível do balcão que venceu até ontem (o Pix do último dia da história, D+0) é baixado na conta, como o financeiro faz todo fim de tarde.</summary>
    private async Task SettleCounterAsync()
    {
        As(OficinaData.Finance);
        var receivables = Get<ReceivableService>();
        var bank = await BankAccountAsync();
        var page = await receivables.ListAsync(new ReceivableListQuery(null, "aberto", null, null, day.Date.AddDays(-1), Origin: "vendas"), new PageRequest(1, PageRequest.MaxPageSize), ct);
        foreach (var receivable in page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && r.Balance > 0))
        {
            var settled = await receivables.SettleAsync(receivable.Id, new SettlementInput(bank, day.Date, receivable.Balance, 0m, 0m, 0m, null, receivable.Version), ct);
            if (settled.IsFailure)
            {
                Note("recebimento do balcão " + receivable.Number, settled.Error);
            }
        }
    }

    private async Task OpenCounterNowAsync()
    {
        var rng = day.Stream(await IndexAsync(), "balcao-hoje");
        var till = await TillAsync();
        var cashier = day.UserId(OficinaData.Cashier);
        Ok(await Get<PosPinService>().LoginAsync(till.Identity, new PosPinLoginInput(cashier, RetailDemo.OperatorPin), RetailCounter.DemoHost, null, ct), "entrada no caixa do balcão");
        var catalog = await RetailCounter.CatalogAsync(Get<PosCatalogSyncService>(), till, ct);
        var now = Get<TimeProvider>().GetUtcNow();
        var session = Guid.CreateVersion7();
        var events = new List<TillEvent> { RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.Open(till, session, now, cashier, OficinaData.CounterFloatCents), now) };
        for (var k = 0; k < 3; k++)
        {
            var lines = WalkInLines(catalog, rng);
            var tender = CounterTender(catalog, rng, lines.Sum(RetailTill.LineCents), false);
            var (_, payload) = RetailTill.Sale(till, session, now, cashier, lines, tender, null);
            events.Add(RetailTill.Seal(till, PosEventIngestion.SaleKind, payload, now));
        }

        await RetailTill.FlushAsync(Get<PosEventIngestion>(), Get<SyncDivergenceService>(), till, events, _ => { }, ct);
    }
}
