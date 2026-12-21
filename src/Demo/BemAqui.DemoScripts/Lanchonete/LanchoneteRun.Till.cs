using System.Globalization;
using BemAqui.DemoScripts.Retail;
using BemAqui.Pos.Application;

namespace BemAqui.DemoScripts.Lanchonete;

internal sealed partial class LanchoneteRun
{
    private static readonly string[] Brands = ["Visa", "Mastercard", "Elo", "Visa", "Mastercard"];

    /// <summary>Sangria da noite: às 21h, o dinheiro acima do fundo de troco vai para o cofre (só a caixa tem sangria; no domingo, o atendente não faz).</summary>
    private const int DropMinute = 21 * 60;

    private sealed record Coupon(int Minute, int Second, List<TillLine> Lines, TillTender Tender, Guid? Customer, TillLine? Voided);

    /// <summary>
    /// As vendas do dia (terça a domingo) pelo caixa 01, subidas como o aparelho sobe: abertura com o fundo, cupons pela sazonalidade (35% no almoço, 45% à noite), a
    /// sangria das 21h, o cancelamento de um item nos dias marcados (12 na história) e o fechamento às cegas, com a quebra dos dias marcados.
    /// </summary>
    private async Task SalesDayAsync(int at)
    {
        if (at <= 0 || day.Date.DayOfWeek == DayOfWeek.Monday)
        {
            // O primeiro dia só implanta (o catálogo do caixa desce do outbox no fim do dia); segunda a lanchonete fecha.
            return;
        }

        // A sessão por PIN vale 12 horas e a loja fica aberta das 10h50 às 23h10: o operador entra na abertura e de novo na troca de turno das 17h.
        var till = await TillAsync();
        var email = OperatorOf();
        day.At(10, 45);
        var operatorId = await LoginAsync(till, email);
        var catalog = await RetailCounter.CatalogAsync(Get<PosCatalogSyncService>(), till, ct);
        var rng = day.Stream(at, "caixa");
        var coupons = Plan(catalog, rng, await FiadoAsync(), LanchoneteData.CloseMinute, at % 7 == 3);
        var events = DayEvents(till, operatorId, coupons, catalog, email == LanchoneteData.Cashier, LanchoneteData.CashBreaks.GetValueOrDefault(at));
        // O corte é na cadeia (seq seguidos): o primeiro evento selado a partir das 17h e todos os depois dele vão no segundo turno.
        var shift = RetailCounter.AtMinute(day.Date, LanchoneteData.ShiftMinute);
        var chain = events.OrderBy(e => e.Input.Seq).ToList();
        var cut = chain.FindIndex(e => e.At >= shift);
        cut = cut < 0 ? chain.Count : cut;
        await RetailTill.FlushAsync(Get<PosEventIngestion>(), Get<SyncDivergenceService>(), till, chain[..cut], t => RetailCounter.AdvanceTo(day, t), ct);
        day.At(LanchoneteData.ShiftMinute / 60, LanchoneteData.ShiftMinute % 60);
        await LoginAsync(till, email);
        await RetailTill.FlushAsync(Get<PosEventIngestion>(), Get<SyncDivergenceService>(), till, chain[cut..], t => RetailCounter.AdvanceTo(day, t), ct);
    }

    private async Task<Guid[]> FiadoAsync()
    {
        var ids = new Guid[LanchoneteData.FiadoCustomers];
        for (var i = 0; i < ids.Length; i++)
        {
            ids[i] = await PartyAsync(LanchoneteData.Customers[i]);
        }

        return ids;
    }

    /// <summary>Os cupons do dia até <paramref name="until"/> (minutos), na ordem do tempo; com <paramref name="voidOne"/>, o primeiro cupom depois do meio-dia cancela um item.</summary>
    private List<Coupon> Plan(RetailCatalog catalog, DemoRandom rng, Guid[] fiado, int until, bool voidOne)
    {
        var factor = RetailDemo.Seasonality(day.Date, false);
        var count = (int)Math.Round(LanchoneteData.SalesPerDay * factor * (0.96 + (rng.Between(0, 80) / 1000.0)), 0);
        var coupons = new List<Coupon>();
        for (var i = 0; i < count; i++)
        {
            var r = rng.Between(0, 99);
            var minute = r < 35 ? rng.Between(690, 839) : r < 80 ? rng.Between(1140, 1319) : rng.Between(LanchoneteData.OpenMinute, LanchoneteData.CloseMinute - 30);
            var lines = Lines(catalog, rng);
            var total = lines.Sum(RetailTill.LineCents);
            var (tender, customer) = Tender(catalog, rng, total, fiado);
            coupons.Add(new Coupon(minute, rng.Between(0, 59), lines, tender, customer, null));
        }

        var ordered = coupons.Where(c => c.Minute < until).OrderBy(c => c.Minute).ThenBy(c => c.Second).ToList();
        if (voidOne && ordered.FindIndex(c => c.Minute >= 12 * 60) is var k and >= 0)
        {
            var drink = LanchoneteData.Products.First(p => p.Kind == LcKind.Drink);
            ordered[k] = ordered[k] with { Voided = Line(catalog, drink, 1, null) };
        }

        return ordered;
    }

    private static List<TillLine> Lines(RetailCatalog catalog, DemoRandom rng)
    {
        var picked = new Dictionary<string, (LcProduct Product, int Qty, string? Note)>(StringComparer.Ordinal);
        void Add(LcProduct p, string? note)
        {
            picked[p.Code] = picked.TryGetValue(p.Code, out var x) ? (p, x.Qty + 1, x.Note ?? note) : (p, 1, note);
        }

        var people = rng.Chance(LanchoneteData.TwoPeople) ? 2 : 1;
        for (var person = 0; person < people; person++)
        {
            var roll = rng.Between(0, 9_999) / 10_000.0;
            var kind = LcKind.Drink;
            foreach (var (k, share) in LanchoneteData.MainShare)
            {
                if (roll < share)
                {
                    kind = k;
                    break;
                }

                roll -= share;
            }

            var main = PickOf(kind, rng);
            Add(main, main.Parts.Any(x => x.Supply == "IN015") && rng.Chance(0.25) ? "sem cebola" : main.Kind is LcKind.Burger or LcKind.Combo && rng.Chance(0.08) ? "sem tomate" : null);
            if (kind is LcKind.Burger or LcKind.Portion or LcKind.Acai && rng.Chance(LanchoneteData.DrinkWithMain))
            {
                Add(PickOf(LcKind.Drink, rng), null);
            }
        }

        return [.. picked.Values.Select(x => Line(catalog, x.Product, x.Qty, x.Note))];
    }

    private static LcProduct PickOf(LcKind kind, DemoRandom rng)
    {
        var group = LanchoneteData.Products.Where(p => p.Kind == kind).ToList();
        var target = rng.Between(0, 999_999) / 1_000_000.0 * group.Sum(p => p.Weight);
        foreach (var p in group)
        {
            if (target < p.Weight)
            {
                return p;
            }

            target -= p.Weight;
        }

        return group[^1];
    }

    private static TillLine Line(RetailCatalog catalog, LcProduct product, int qty, string? note) =>
        catalog.Items.TryGetValue(product.Name, out var pdv)
            ? new TillLine(pdv.ProductId, product.Name, "UN", false, qty, pdv.PriceCents, pdv.Version, null, note)
            : throw new InvalidOperationException("Roteiro da lanchonete: o produto não desceu para o caixa: " + product.Code);

    /// <summary>Forma de pagamento: crédito 65%, débito 22%, Pix 8%, dinheiro 4% e fiado 1% (só os 4 clientes do fiado).</summary>
    private static (TillTender Tender, Guid? Customer) Tender(RetailCatalog catalog, DemoRandom rng, long total, Guid[] fiado)
    {
        TillTender Of(string type, long? received = null, string? brand = null, int? installments = null, string? nsu = null)
        {
            var (id, name) = catalog.Methods[type];
            return new TillTender(id, name, type, total, received, brand, installments, nsu);
        }

        string Nsu() => rng.Between(100_000, 999_999).ToString(CultureInfo.InvariantCulture);
        var roll = rng.Between(0, 99);
        return roll switch
        {
            < 65 => (Of("Credit", null, rng.Pick(Brands), 1, Nsu()), null),
            < 87 => (Of("Debit", null, rng.Pick(Brands), null, Nsu()), null),
            < 95 => (Of("Pix"), null),
            < 99 => (Of("Cash", (total + 999) / 1000 * 1000), null),
            _ => (Of("OnAccount"), fiado[rng.Between(0, fiado.Length - 1)]),
        };
    }

    /// <summary>Os eventos do caixa no dia: abertura, cupons, a sangria das 21h (com quem pode) e o fechamento às cegas com a diferença do dia (centavos).</summary>
    private List<TillEvent> DayEvents(TillState till, Guid operatorId, IReadOnlyList<Coupon> coupons, RetailCatalog catalog, bool canDrop, long breakCents)
    {
        var events = new List<TillEvent>();
        var session = Guid.CreateVersion7();
        var cashId = catalog.Methods["Cash"].Id;
        var openAt = RetailCounter.AtMinute(day.Date, LanchoneteData.OpenMinute - 10);
        events.Add(RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.Open(till, session, openAt, operatorId, LanchoneteData.FloatCents), openAt));
        var cash = LanchoneteData.FloatCents;
        var byMethod = new Dictionary<Guid, long>();
        var dropped = false;
        foreach (var c in coupons)
        {
            var saleAt = RetailCounter.AtMinute(day.Date, c.Minute, c.Second);
            if (canDrop && !dropped && c.Minute >= DropMinute)
            {
                dropped = true;
                var drop = (cash - LanchoneteData.FloatCents) / 5_000 * 5_000;
                if (drop > 0)
                {
                    events.Add(RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.CashOut(session, saleAt, operatorId, drop, "Sangria da noite para o cofre"), saleAt));
                    cash -= drop;
                }
            }

            var (_, payload) = RetailTill.Sale(till, session, saleAt, operatorId, c.Lines, c.Tender, c.Customer, voided: c.Voided);
            events.Add(RetailTill.Seal(till, PosEventIngestion.SaleKind, payload, saleAt));
            byMethod[c.Tender.MethodId] = byMethod.GetValueOrDefault(c.Tender.MethodId) + c.Tender.AmountCents;
            if (c.Tender.MethodId == cashId)
            {
                cash += c.Tender.AmountCents;
            }
        }

        var closeAt = RetailCounter.AtMinute(day.Date, LanchoneteData.CloseMinute + 10);
        events.Add(RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.CountStarted(session, closeAt, operatorId), closeAt));
        var countedAt = closeAt.AddMinutes(5);
        var counted = Math.Max(0, cash + breakCents);
        var counts = byMethod.Where(m => m.Key != cashId).Select(m => (m.Key, m.Value)).Append((cashId, counted)).ToList();
        events.Add(RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.Counted(session, countedAt, operatorId, Math.Min(LanchoneteData.FloatCents, counted), coupons.Count, counts), countedAt));
        return events;
    }

    /// <summary>A vitrine: o caixa de hoje aberto agora, com as vendas do plano de hoje que já passaram (no mínimo três, para o painel ter o "hoje").</summary>
    private async Task OpenTillNowAsync()
    {
        var till = await TillAsync();
        var operatorId = await LoginAsync(till, LanchoneteData.Cashier);
        var catalog = await RetailCounter.CatalogAsync(Get<PosCatalogSyncService>(), till, ct);
        var rng = day.Stream(await IndexAsync(), "caixa-hoje");
        var now = Get<TimeProvider>().GetUtcNow();
        var local = BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(now);
        var minute = (local.Hour * 60) + local.Minute;
        var fiado = await FiadoAsync();
        var plan = Plan(catalog, rng, fiado, minute, false);
        var session = Guid.CreateVersion7();
        var events = new List<TillEvent> { RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.Open(till, session, now, operatorId, LanchoneteData.FloatCents), now) };
        var sales = plan.Count >= 3 ? plan : [.. Enumerable.Range(0, 3).Select(_ =>
        {
            var lines = Lines(catalog, rng);
            return new Coupon(minute, 0, lines, Tender(catalog, rng, lines.Sum(RetailTill.LineCents), fiado).Tender, null, null);
        })];
        foreach (var c in sales)
        {
            var (_, payload) = RetailTill.Sale(till, session, now, operatorId, c.Lines, c.Tender, c.Customer);
            events.Add(RetailTill.Seal(till, PosEventIngestion.SaleKind, payload, now));
        }

        await RetailTill.FlushAsync(Get<PosEventIngestion>(), Get<SyncDivergenceService>(), till, events, _ => { }, ct);
    }
}
