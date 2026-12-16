using BemAqui.DemoScripts.Retail;
using BemAqui.Pos.Application;
using BemAqui.Pos.Domain;

namespace BemAqui.DemoScripts.Supermercado;

internal sealed partial class SupermercadoRun
{
    /// <summary>Abertura e fundo de troco do caixa; funcionamento da loja (minutos do dia, hora de São Paulo).</summary>
    private const int OpenMinute = 8 * 60;
    private const int CloseMinute = 19 * 60;
    private const long FloatCents = 20_000;
    private const long DropEveryCents = 80_000;

    /// <summary>Dias da história em que um caixa quebra (a cada 18 dias, 5 no período) e qual caixa (3 de 5 no 02).</summary>
    private static readonly int[] BreakRegisters = [2, 1, 2, 3, 2];

    private static readonly string[] Brands = ["Visa", "Mastercard", "Elo", "Visa", "Mastercard"];

    /// <summary>Sorteio ponderado dos produtos (sem os itens com lote, que o caixa ainda não baixa do estoque): o peso é a venda diária de cada produto.</summary>
    private static readonly (SmProduct[] Products, double[] Cumulative) Picker = BuildPicker();

    private static (SmProduct[], double[]) BuildPicker()
    {
        var list = SupermercadoData.Products.Where(p => !p.TracksLot).ToArray();
        var cumulative = new double[list.Length];
        var sum = 0.0;
        for (var i = 0; i < list.Length; i++)
        {
            sum += list[i].DailyDemand;
            cumulative[i] = sum;
        }

        return (list, cumulative);
    }

    private SmProduct PickProduct()
    {
        var target = day.Random.Between(0, 999_999) / 1_000_000.0 * Picker.Cumulative[^1];
        var at = Array.BinarySearch(Picker.Cumulative, target);
        return Picker.Products[at >= 0 ? at : ~at];
    }

    private sealed record Coupon(int Register, int Minute, int Second);

    private sealed record PdvItem(Guid ProductId, long PriceCents, long Version);

    private sealed record PdvCatalog(IReadOnlyDictionary<string, PdvItem> Items, IReadOnlyDictionary<string, (Guid Id, string Name)> Methods);

    private static bool CampaignWeek(int at) => at is >= 65 and <= 71;

    private async Task<PdvCatalog> PdvCatalogAsync(TillState till)
    {
        var snapshot = Ok(await Get<PosCatalogSyncService>().SnapshotAsync(till.Identity, ct), "catálogo do caixa");
        var items = new Dictionary<string, PdvItem>(StringComparer.Ordinal);
        foreach (var item in snapshot.Items.Where(i => i.PriceCents is not null))
        {
            items[item.Description] = new PdvItem(item.ProductId, item.PriceCents!.Value, item.PriceListVersion ?? 0);
        }

        var methods = snapshot.PaymentMethods.GroupBy(m => m.Type.ToString()).ToDictionary(g => g.Key, g => (g.First().Id, g.First().Name), StringComparer.Ordinal);
        return new PdvCatalog(items, methods);
    }

    /// <summary>
    /// As vendas do dia pelos três caixas, subidas na ordem do tempo como o aparelho real sobe: abertura com o fundo, cupons, sangria a cada R$ 800 em dinheiro,
    /// janela sem rede no caixa 02 e o fechamento às cegas (contagem), com a quebra dos dias marcados.
    /// </summary>
    private async Task SalesDayAsync(int at)
    {
        if (at <= 0)
        {
            // O primeiro dia só implanta: o catálogo do caixa desce do outbox no fim do dia.
            return;
        }

        var tills = await TillsAsync();
        var operators = await LoginOperatorsAsync(tills);
        var catalog = await PdvCatalogAsync(tills[0]);
        await LoadFiadoPartiesAsync();
        var ingestion = Get<PosEventIngestion>();

        var rng = day.Random;
        var factor = RetailDemo.Seasonality(day.Date, CampaignWeek(at));
        var coupons = (int)Math.Round(SupermercadoData.SalesPerDay / 1.05 * factor * (0.97 + (rng.Between(0, 60) / 1000.0)), 0);
        var plan = Enumerable.Range(0, coupons).Select(_ =>
        {
            var r = rng.Between(0, 99);
            var register = r < 45 ? 0 : r < 80 ? 1 : 2;
            var kind = rng.Between(0, 99);
            var minute = kind < 30 ? rng.Between(OpenMinute, CloseMinute - 1) : kind < 65 ? rng.Between(690, 809) : rng.Between(1000, 1129);
            return new Coupon(Math.Min(register, tills.Count - 1), minute, rng.Between(0, 59));
        }).ToList();

        var offlineRegister = at % 9 == 4 && tills.Count > 1 ? 1 : -1;
        var (offlineFrom, offlineTo) = (850, 890);
        var breakIndex = (at + 1) % 18 == 0 ? ((at + 1) / 18) - 1 : -1;
        var events = new List<(int Register, TillEvent Event, bool Held, bool Last)>();
        for (var r = 0; r < tills.Count; r++)
        {
            var mine = plan.Where(c => c.Register == r).OrderBy(c => c.Minute).ThenBy(c => c.Second).ToList();
            var built = BuildRegisterDay(tills[r], operators[r], mine, catalog, r == offlineRegister ? (offlineFrom, offlineTo) : null, breakIndex >= 0 && BreakRegisters[breakIndex % BreakRegisters.Length] == r + 1, breakIndex);
            foreach (var e in built)
            {
                events.Add((r, e.Event, e.Held, e.Last));
            }
        }

        var pending = tills.Select(_ => new List<TillEvent>()).ToArray();
        async Task FlushAsync(int register)
        {
            if (pending[register].Count == 0)
            {
                return;
            }

            var batch = pending[register].ToList();
            pending[register].Clear();
            await RetailTill.FlushAsync(ingestion, Get<SyncDivergenceService>(), tills[register], batch, AdvanceTo, ct);
        }

        foreach (var (register, e, held, last) in events.OrderBy(x => x.Event.At).ThenBy(x => x.Register))
        {
            pending[register].Add(e);
            if (!held && (pending[register].Count >= 25 || last))
            {
                await FlushAsync(register);
            }
        }

        for (var r = 0; r < tills.Count; r++)
        {
            await FlushAsync(r);
        }
    }

    private List<(TillEvent Event, bool Held, bool Last)> BuildRegisterDay(
        TillState till, Guid operatorId, IReadOnlyList<Coupon> coupons, PdvCatalog catalog, (int From, int To)? offline, bool breaks, int breakIndex)
    {
        var rng = day.Random;
        var result = new List<(TillEvent, bool, bool)>();
        var session = Guid.CreateVersion7();
        var cashId = catalog.Methods["Cash"].Id;
        result.Add((RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.Open(till, session, AtMinute(OpenMinute - 5), operatorId, FloatCents), AtMinute(OpenMinute - 5)), false, false));

        long cashExpected = FloatCents, cashSinceDrop = 0;
        var byMethod = new Dictionary<Guid, long>();
        var salesCount = 0;
        foreach (var coupon in coupons)
        {
            var at = AtMinute(coupon.Minute, coupon.Second);
            var isOffline = offline is { } w && coupon.Minute >= w.From && coupon.Minute < w.To;
            var lines = BuildLines(catalog, rng.Between(3, 15));
            var total = lines.Sum(RetailTill.LineCents);
            var (tender, customer) = BuildTender(catalog, total);
            var (_, payload) = RetailTill.Sale(till, session, at, operatorId, lines, tender, customer, isOffline);
            result.Add((RetailTill.Seal(till, PosEventIngestion.SaleKind, payload, at), isOffline, false));
            salesCount++;
            byMethod[tender.MethodId] = byMethod.GetValueOrDefault(tender.MethodId) + tender.AmountCents;
            if (tender.MethodId == cashId)
            {
                cashExpected += tender.AmountCents;
                cashSinceDrop += tender.AmountCents;
                if (cashSinceDrop >= DropEveryCents && !isOffline)
                {
                    var drop = cashSinceDrop / 10_000 * 10_000;
                    var dropAt = at.AddMinutes(1);
                    result.Add((RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.CashOut(session, dropAt, operatorId, drop, "Sangria para o cofre"), dropAt), false, false));
                    cashExpected -= drop;
                    cashSinceDrop -= drop;
                }
            }
        }

        var closeAt = AtMinute(CloseMinute + 8 + (till.RegisterNumber * 3));
        result.Add((RetailTill.Seal(till, PosEventIngestion.CashKind, RetailTill.CountStarted(session, closeAt, operatorId), closeAt), false, false));
        var countedAt = closeAt.AddMinutes(4);
        var delta = breaks ? -(800L + (350L * Math.Max(breakIndex, 0))) : 0L;
        var countedCash = Math.Max(0, cashExpected + delta);
        var counts = byMethod.Where(m => m.Key != cashId).Select(m => (m.Key, m.Value)).Append((cashId, countedCash)).ToList();
        var counted = RetailTill.Counted(session, countedAt, operatorId, Math.Min(FloatCents, countedCash), salesCount, counts);
        result.Add((RetailTill.Seal(till, PosEventIngestion.CashKind, counted, countedAt), false, true));
        return result;
    }

    private List<TillLine> BuildLines(PdvCatalog catalog, int count)
    {
        var rng = day.Random;
        var picked = new Dictionary<string, TillLine>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var p = PickProduct();
            if (picked.ContainsKey(p.Name) || !catalog.Items.TryGetValue(p.Name, out var pdv))
            {
                continue;
            }

            double quantity;
            if (p.Weighable)
            {
                quantity = rng.Between(300, 1200) / 1000.0;
            }
            else
            {
                var q = rng.Between(1, 100);
                quantity = q <= 72 ? 1 : q <= 92 ? 2 : 3;
            }

            picked[p.Name] = new TillLine(pdv.ProductId, p.Name, p.Unit, p.Weighable, quantity, pdv.PriceCents, pdv.Version, p.Plu);
        }

        if (picked.Count == 0)
        {
            var p = SupermercadoData.Products.First(x => !x.TracksLot);
            var pdv = catalog.Items[p.Name];
            picked[p.Name] = new TillLine(pdv.ProductId, p.Name, p.Unit, p.Weighable, 1, pdv.PriceCents, pdv.Version, p.Plu);
        }

        return [.. picked.Values];
    }

    /// <summary>Forma de pagamento do cupom: dinheiro 24%, Pix 30%, débito 22%, crédito 20%, parcelado 3% e fiado 1% (só para os 30 clientes do fiado).</summary>
    private (TillTender Tender, Guid? Customer) BuildTender(PdvCatalog catalog, long total)
    {
        var rng = day.Random;
        var roll = rng.Between(0, 999);
        Guid? customer = null;
        TillTender Tender(string type, long? received = null, string? brand = null, int? installments = null, string? nsu = null)
        {
            var (id, name) = catalog.Methods[type];
            return new TillTender(id, name, type, total, received, brand, installments, nsu);
        }

        string Nsu() => rng.Between(100_000, 999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (roll < 240)
        {
            var received = rng.Between(0, 2) == 0 ? total : (total + 499) / 500 * 500;
            return (Tender("Cash", received), null);
        }

        if (roll < 540)
        {
            return (Tender("Pix"), null);
        }

        if (roll < 760)
        {
            return (Tender("Debit", null, rng.Pick(Brands), null, Nsu()), null);
        }

        if (roll < 960 || (roll < 990 && total < 6_000))
        {
            return (Tender("Credit", null, rng.Pick(Brands), 1, Nsu()), null);
        }

        if (roll < 990)
        {
            return (Tender("CreditInstallments", null, rng.Pick(Brands), 3, Nsu()), null);
        }

        var slow = rng.Between(0, 99) < 40;
        var pick = slow ? rng.Between(SupermercadoData.FiadoCustomers - SupermercadoData.SlowFiadoCustomers, SupermercadoData.FiadoCustomers - 1) : rng.Between(0, SupermercadoData.FiadoCustomers - SupermercadoData.SlowFiadoCustomers - 1);
        customer = fiadoParties?[pick];
        return (Tender("OnAccount"), customer);
    }

    private Guid[]? fiadoParties;

    private async Task LoadFiadoPartiesAsync()
    {
        fiadoParties = new Guid[SupermercadoData.FiadoCustomers];
        for (var i = 0; i < fiadoParties.Length; i++)
        {
            fiadoParties[i] = await PartyAsync(SupermercadoData.Customers[i]);
        }
    }
}
