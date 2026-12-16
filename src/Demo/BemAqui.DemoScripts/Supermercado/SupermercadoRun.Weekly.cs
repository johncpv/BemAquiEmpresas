using BemAqui.Catalog.Application;
using BemAqui.DemoScripts.Retail;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Domain;

namespace BemAqui.DemoScripts.Supermercado;

internal sealed partial class SupermercadoRun
{
    private const int PromoItems = 20;
    private const double LossRate = 0.021;

    /// <summary>Perdas lançadas no tenant (custo), no processo: só para o relatório do teste; o dado de verdade está nos ajustes de estoque.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, decimal> LossCost = new();

    /// <summary>Os 20 itens da promoção da semana (a semana corre de segunda a domingo): os de maior giro, sorteados pela semana.</summary>
    private static List<SmProduct> PromoOf(int week)
    {
        var top = SupermercadoData.Products.Where(p => !p.TracksLot && !p.Perishable).OrderByDescending(p => p.DailyDemand).Take(300).ToList();
        var random = new Random(7919 * (week + 3));
        return [.. top.OrderBy(_ => random.Next()).Take(PromoItems)];
    }

    /// <summary>
    /// Fim do dia: no domingo, a promoção da semana que entra (20 itens por 12% a menos; a tabela do caixa só desce pelo outbox do fim do dia, por isso a véspera) e a
    /// anterior sai; no sábado, o ajuste de perdas do hortifrúti e do açougue (2,1% do giro das seções), aprovado pelo dono.
    /// </summary>
    private async Task PromotionAndLossesAsync(int at)
    {
        if (at <= 0)
        {
            return;
        }

        day.At(21, 30);
        if (day.Date.DayOfWeek == DayOfWeek.Sunday)
        {
            await RotatePromotionAsync(at);
        }

        if (day.Date.DayOfWeek == DayOfWeek.Saturday)
        {
            await LossesAsync();
        }
    }

    private async Task RotatePromotionAsync(int at)
    {
        As(RetailDemo.Manager);
        var lists = Get<PriceListService>();
        var list = (await lists.ListAsync(ct)).FirstOrDefault(l => l.IsDefault) ?? throw new InvalidOperationException("Roteiro do supermercado: sem tabela de preço padrão.");
        var week = (await FirstDayAsync()).DayNumber + at;
        var map = await PdvProductsAsync();
        foreach (var p in PromoOf((week / 7) - 1).Where(p => map.ContainsKey(p.Name)))
        {
            var back = await lists.SetItemAsync(list.Id, map[p.Name], new PriceListItemInput(p.Price), ct);
            if (back.IsFailure)
            {
                Note("volta do preço de " + p.Code, back.Error);
            }
        }

        foreach (var p in PromoOf(week / 7).Where(p => map.ContainsKey(p.Name)))
        {
            var promo = Math.Max(0.99m, Math.Round(p.Price * 0.88m, 1) - 0.01m);
            var set = await lists.SetItemAsync(list.Id, map[p.Name], new PriceListItemInput(promo), ct);
            if (set.IsFailure)
            {
                Note("preço promocional de " + p.Code, set.Error);
            }
        }
    }

    private async Task<Dictionary<string, Guid>> PdvProductsAsync()
    {
        var products = Get<ProductService>();
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var page = 1;
        while (true)
        {
            var list = await products.ListAsync(new ProductListQuery(null, null, false, false), new BemAqui.BuildingBlocks.Paging.PageRequest(page, BemAqui.BuildingBlocks.Paging.PageRequest.MaxPageSize), ct);
            foreach (var p in list.Items)
            {
                result.TryAdd(p.SaleName, p.Id);
            }

            if (list.Items.Count < BemAqui.BuildingBlocks.Paging.PageRequest.MaxPageSize)
            {
                break;
            }

            page++;
        }

        return result;
    }

    private async Task LossesAsync()
    {
        var store = await StoreAsync();
        var map = await ItemsAsync();
        var lines = new List<StockAdjustmentLineInput>();
        decimal cost = 0;
        foreach (var p in SupermercadoData.Products.Where(p => p.Category is "Hortifrúti" or "Açougue" && !p.TracksLot))
        {
            var qty = Math.Round((decimal)(p.DailyDemand * 7 * LossRate), p.Weighable ? 1 : 0, MidpointRounding.AwayFromZero);
            if (qty <= 0)
            {
                continue;
            }

            lines.Add(new StockAdjustmentLineInput(map[p.Code].Id, null, -qty, null));
            cost += qty * p.Cost;
        }

        if (lines.Count == 0)
        {
            return;
        }

        As(RetailDemo.Stock);
        var adjustments = Get<StockAdjustmentService>();
        var created = await adjustments.CreateAsync(new StockAdjustmentInput(store.StockLocationId, StockAdjustmentMode.Delta, StockAdjustmentReason.Loss, "Perda da semana: quebra e vencimento do hortifrúti e do açougue.", lines), ct);
        if (created.IsFailure)
        {
            Note("ajuste de perdas da semana", created.Error);
            return;
        }

        As(RetailDemo.Owner);
        var approved = await adjustments.ApproveAsync(created.Value.Id, new StockAdjustmentDecisionInput("Perda da semana conferida.", created.Value.Version), ct);
        if (approved.IsFailure)
        {
            Note("aprovação do ajuste de perdas", approved.Error);
            return;
        }

        LossCost.AddOrUpdate(day.TenantId, cost, (_, old) => old + cost);
    }
}
