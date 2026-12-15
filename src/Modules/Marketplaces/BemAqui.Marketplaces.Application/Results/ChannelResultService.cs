using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Results;

/// <summary>
/// Resultado do canal (MKT-00n): quanto sobrou por conta, por produto e por pedido. <b>Só lê</b>: nenhum título, lançamento, preço nem tarifa é gravado (CA 20). A
/// receita, o custo e a margem vêm do Vendas (<see cref="ISaleMargins"/>, o mesmo código da retaguarda de vendas, A-8); este serviço só subtrai as tarifas do canal e o
/// imposto. Receita pela data de negócio da venda e devolução na data dela (A-9, como o <see cref="ISalesRevenue"/>). Custo, margem, tarifas, imposto e sobra só com
/// <c>sales.view_cost</c> (CA 19). Conta ou produto que não existe no tenant: 404 (CA 20). Nada do comprador.
/// </summary>
public sealed class ChannelResultService(
    IMarketplacesDb db,
    ISaleMargins margins,
    ISellableProducts products,
    IPermissionChecker permissions,
    IUserDirectory users,
    ConnectorResolver connectors,
    TenantContextHolder tenant,
    IOptions<ChannelResultOptions> options,
    TimeProvider clock)
{
    public const string FinanceModule = "finance";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private sealed record Account(Guid Id, string Channel, string Name, decimal? EstimatedTaxPercent);

    private sealed record Period(DateOnly From, DateOnly To)
    {
        public Period Previous()
        {
            var days = To.DayNumber - From.DayNumber;
            var to = From.AddDays(-1);
            return new Period(to.AddDays(-days), to);
        }
    }

    // ---- Leituras das telas.

    /// <summary>O cabeçalho da tela Resultado do canal: totais, o anterior, a composição, as semanas, os alertas e as contas.</summary>
    public async Task<Result<ChannelResultDto>> SummaryAsync(ChannelResultFilter filter, CancellationToken cancellationToken = default)
    {
        var checkedFilter = await CheckAsync(filter, cancellationToken);
        if (checkedFilter.IsFailure)
        {
            return checkedFilter.Error!;
        }

        var (period, accounts) = checkedFilter.Value;
        var canSee = await CanSeeCostAsync(cancellationToken);
        var current = await FiguresAsync(period, accounts, filter.AccountId, cancellationToken);
        var previous = await FiguresAsync(period.Previous(), accounts, filter.AccountId, cancellationToken);
        var totals = ChannelResultCalculator.Totals(current, canSee);
        var before = ChannelResultCalculator.Totals(previous, canSee);
        var weeks = current.GroupBy(f => Monday(f.Date)).OrderBy(g => g.Key)
            .Select(g => new ChannelResultWeek(g.Key, g.Sum(f => f.Revenue), canSee ? g.Where(f => f.Computable).Sum(f => f.LeftoverBest!.Value) : null)).ToList();
        var names = canSee ? await NamesAsync(current, cancellationToken) : new Dictionary<Guid, string>();
        var alerts = canSee ? Alerts(current, totals, before, names) : [];
        var rows = AccountRows(accounts.Where(a => filter.AccountId is null || a.Id == filter.AccountId), current, previous, canSee);
        return new ChannelResultDto(period.From, period.To, filter.AccountId, canSee, FinanceReleased(), totals, before, canSee ? ChannelResultCalculator.FeesByKind(current) : [],
            weeks, alerts, rows, options.Value.AlertLeftoverPercent);
    }

    /// <summary>A visão geral (CA 14): o mês corrente por conta, com o mesmo pedaço do mês anterior para comparar.</summary>
    public async Task<ChannelResultMonthDto> MonthAsync(CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var period = new Period(new DateOnly(today.Year, today.Month, 1), today);
        var lastMonthStart = period.From.AddMonths(-1);
        var previous = new Period(lastMonthStart, new DateOnly(lastMonthStart.Year, lastMonthStart.Month, Math.Min(today.Day, DateTime.DaysInMonth(lastMonthStart.Year, lastMonthStart.Month))));
        var accounts = await AccountsAsync(cancellationToken);
        var canSee = await CanSeeCostAsync(cancellationToken);
        var current = await FiguresAsync(period, accounts, null, cancellationToken);
        var before = await FiguresAsync(previous, accounts, null, cancellationToken);
        return new ChannelResultMonthDto(period.From, period.To, canSee, FinanceReleased(), AccountRows(accounts, current, before, canSee));
    }

    /// <summary>Por conta (CA 15): os totais de cada conta e a comparação com o período anterior.</summary>
    public async Task<Result<IReadOnlyList<ChannelResultAccountRow>>> AccountsAsync(ChannelResultFilter filter, CancellationToken cancellationToken = default)
    {
        var checkedFilter = await CheckAsync(filter, cancellationToken);
        if (checkedFilter.IsFailure)
        {
            return checkedFilter.Error!;
        }

        var (period, accounts) = checkedFilter.Value;
        var canSee = await CanSeeCostAsync(cancellationToken);
        var current = await FiguresAsync(period, accounts, filter.AccountId, cancellationToken);
        var previous = await FiguresAsync(period.Previous(), accounts, filter.AccountId, cancellationToken);
        return Result<IReadOnlyList<ChannelResultAccountRow>>.Success(AccountRows(accounts.Where(a => filter.AccountId is null || a.Id == filter.AccountId), current, previous, canSee));
    }

    /// <summary>Por pedido (CA 15), paginado; <c>Only</c>: <c>below-minimum</c>, <c>no-cost</c> ou <c>payout-pending</c>.</summary>
    public async Task<Result<ChannelResultOrdersPage>> OrdersAsync(ChannelResultFilter filter, PageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var loaded = await OrderRowsAsync(filter, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (rows, canSee) = loaded.Value;
        var page = request.Normalize();
        return new ChannelResultOrdersPage(rows.Skip(page.Skip).Take(page.PageSize).ToList(), page.Page, page.PageSize, rows.Count, canSee);
    }

    /// <summary>Por produto (CA 15), paginado e ordenado pela sobra; <c>Only = low</c>: só os abaixo do limite do alerta.</summary>
    public async Task<Result<ChannelResultProductsPage>> ProductsAsync(ChannelResultFilter filter, PageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var checkedFilter = await CheckAsync(filter, cancellationToken);
        if (checkedFilter.IsFailure)
        {
            return checkedFilter.Error!;
        }

        var (period, accounts) = checkedFilter.Value;
        var canSee = await CanSeeCostAsync(cancellationToken);
        var figures = await FiguresAsync(period, accounts, filter.AccountId, cancellationToken);
        var names = await NamesAsync(figures, cancellationToken);
        var rows = ChannelResultCalculator.Products(figures, names, canSee);
        if (filter.ProductId is { } productId)
        {
            rows = rows.Where(r => r.ProductId == productId).ToList();
        }

        if (string.Equals(filter.Only, "low", StringComparison.Ordinal) && canSee)
        {
            rows = rows.Where(r => r.PctBest is { } pct && pct < options.Value.AlertLeftoverPercent).ToList();
        }

        rows = canSee
            ? [.. rows.OrderByDescending(r => r.LeftoverBest ?? decimal.MinValue).ThenBy(r => r.Name, StringComparer.CurrentCulture)]
            : [.. rows.OrderByDescending(r => r.Revenue).ThenBy(r => r.Name, StringComparer.CurrentCulture)];
        var page = request.Normalize();
        return new ChannelResultProductsPage(rows.Skip(page.Skip).Take(page.PageSize).ToList(), page.Page, page.PageSize, rows.Count, canSee);
    }

    /// <summary>"Quanto sobrou" do pedido do canal (CA 5 a 13). Pedido inexistente ou de outra empresa: 404.</summary>
    public async Task<Result<ChannelOrderResultDto>> OrderAsync(Guid channelOrderId, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.AsNoTracking().Include(o => o.Fees).AsSplitQuery().FirstOrDefaultAsync(o => o.Id == channelOrderId, cancellationToken);
        if (order is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
        }

        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == order.AccountId)
            .Select(a => new { a.EstimatedTaxPercent, a.EstimatedTaxPercentAt, a.EstimatedTaxPercentBy }).FirstAsync(cancellationToken);
        var canSee = await CanSeeCostAsync(cancellationToken);
        var found = order.SalesOrderId is { } salesOrderId ? await margins.ForSalesOrdersAsync([salesOrderId], cancellationToken) : [];
        var sale = found.Count > 0 ? found[0] : null;
        if (sale is null)
        {
            return new ChannelOrderResultDto(order.Id, order.AccountId, false, canSee, FinanceReleased(), null, [], null, null, null);
        }

        var belowMinimum = await db.ChannelOrderPendings.AsNoTracking().AnyAsync(p => p.ChannelOrderId == order.Id && p.Kind == ChannelOrderPendingKinds.SoldBelowMinimum,
            cancellationToken);
        // O pedido sozinho (revisão B7): da venda em diante, com as devoluções de todas as datas.
        var figure = ChannelResultCalculator.Build(order, sale, sale.BusinessDate, DateOnly.MaxValue, account.EstimatedTaxPercent, belowMinimum);
        string? by = null;
        if (canSee && account.EstimatedTaxPercentBy is { } userId)
        {
            by = await users.DisplayNameAsync(userId, cancellationToken);
        }

        return new ChannelOrderResultDto(order.Id, order.AccountId, true, canSee, FinanceReleased(), ChannelResultCalculator.Row(figure, canSee),
            canSee ? ChannelResultCalculator.FeesByKind([figure]) : [], canSee ? account.EstimatedTaxPercent : null, canSee ? account.EstimatedTaxPercentAt : null, by);
    }

    /// <summary>Exportação da visão Por pedido (CA 19 e 20): as mesmas colunas da tela, sem dado do comprador; custo e resultado saem sem <c>sales.view_cost</c>.</summary>
    public async Task<Result<ExportData<ChannelResultOrderRow>>> ExportAsync(ChannelResultFilter filter, int max, CancellationToken cancellationToken = default)
    {
        var loaded = await OrderRowsAsync(filter, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (rows, _) = loaded.Value;
        var period = ResolvePeriod(filter);
        IReadOnlyList<ExportFilter> filters = [new("Período", $"{period.From.ToString("dd/MM/yyyy", PtBr)} a {period.To.ToString("dd/MM/yyyy", PtBr)}"), new("Conta", filter.AccountId?.ToString())];
        return new ExportData<ChannelResultOrderRow>(ExportSpec, filters, new ExportRows<ChannelResultOrderRow>(rows.Count, rows.Count > max ? [] : rows));
    }

    private static readonly ExportSensitivity Cost = new("sales.view_cost") { Omit = true };

    /// <summary>Colunas do arquivo: o número do pedido no canal (texto neutralizado pelo exportador), data, receita e, com <c>sales.view_cost</c>, o resultado.</summary>
    public static readonly ExportSpec<ChannelResultOrderRow> ExportSpec = new ExportSpec<ChannelResultOrderRow>("ChannelResult", "resultado-do-canal", "Resultado do canal")
        .Text("Pedido", r => r.Number)
        .Date("Data da venda", r => r.Date)
        .Money("Receita", r => r.Revenue)
        .Quantity("Unidades", r => r.Units)
        .Money("Custo", r => r.Cost, Cost)
        .Money("Tarifas do canal (previsto)", r => r.FeesExpected, Cost)
        .Money("Tarifas do canal (realizado)", r => r.FeesFinal, Cost)
        .Money("Imposto", r => r.Tax, Cost)
        .Money("Sobrou (previsto)", r => r.LeftoverExpected, Cost)
        .Money("Sobrou (realizado)", r => r.LeftoverFinal, Cost)
        .Percent("Sobrou % (previsto)", r => r.PctExpected, Cost)
        .Text("Estado", r => r.Stage == "Final" ? "Realizado" : "Previsto");

    // ---- Apoio.

    private async Task<Result<(List<ChannelResultOrderRow> Rows, bool CanSee)>> OrderRowsAsync(ChannelResultFilter filter, CancellationToken cancellationToken)
    {
        var checkedFilter = await CheckAsync(filter, cancellationToken);
        if (checkedFilter.IsFailure)
        {
            return checkedFilter.Error!;
        }

        var (period, accounts) = checkedFilter.Value;
        var canSee = await CanSeeCostAsync(cancellationToken);
        IEnumerable<OrderFigure> figures = await FiguresAsync(period, accounts, filter.AccountId, cancellationToken);
        if (filter.ProductId is { } productId)
        {
            figures = figures.Where(f => f.Sale.Lines.Any(l => l.ProductId == productId));
        }

        figures = filter.Only switch
        {
            "below-minimum" when canSee => figures.Where(f => f.BelowMinimum),
            "no-cost" when canSee => figures.Where(f => !f.HasCost),
            "payout-pending" => figures.Where(f => f.PayoutPending),
            _ => figures,
        };
        var rows = figures.OrderByDescending(f => f.Date).ThenByDescending(f => f.Order.OrderedAt).ThenBy(f => f.Order.Id).Select(f => ChannelResultCalculator.Row(f, canSee)).ToList();
        return (rows, canSee);
    }

    private Period ResolvePeriod(ChannelResultFilter filter)
    {
        var today = BusinessTime.Today(clock);
        var from = filter.From ?? new DateOnly(today.Year, today.Month, 1);
        return new Period(from, filter.To ?? (filter.From is null ? today : from.AddMonths(1).AddDays(-1)));
    }

    private async Task<Result<(Period Period, List<Account> Accounts)>> CheckAsync(ChannelResultFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var period = ResolvePeriod(filter);
        var max = options.Value.MaxPeriodDays;
        if (period.To < period.From || period.To.DayNumber - period.From.DayNumber >= max)
        {
            var message = $"Escolha um período de até {max} dias, com a data final igual ou depois da inicial.";
            return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["from"] = [message] });
        }

        var accounts = await AccountsAsync(cancellationToken);
        if (filter.AccountId is { } accountId && accounts.All(a => a.Id != accountId))
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        if (filter.ProductId is { } productId && await products.FindAsync(productId, cancellationToken) is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Produto não encontrado.");
        }

        return (period, accounts);
    }

    private async Task<List<Account>> AccountsAsync(CancellationToken cancellationToken) =>
        (await db.ChannelAccounts.AsNoTracking().OrderBy(a => a.CreatedAt).Select(a => new { a.Id, a.Channel, a.Label, a.Nickname, a.EstimatedTaxPercent }).ToListAsync(cancellationToken))
        .Select(a => new Account(a.Id, a.Channel, string.IsNullOrWhiteSpace(a.Label) ? a.Nickname : a.Label, a.EstimatedTaxPercent)).ToList();

    /// <summary>
    /// Os pedidos do canal cujas vendas o Vendas devolve para o período (data de negócio da venda, ou devolução concluída no período). Pedido que não virou venda, ou cuja
    /// venda foi cancelada, não entra (CA 16).
    /// </summary>
    private async Task<List<OrderFigure>> FiguresAsync(Period period, IReadOnlyCollection<Account> accounts, Guid? accountId, CancellationToken cancellationToken)
    {
        var sales = (await margins.ForPeriodAsync(SaleChannel.Marketplace, period.From, period.To, cancellationToken)).Where(s => s.SalesOrderId is not null).ToList();
        if (sales.Count == 0)
        {
            return [];
        }

        var bySalesOrder = sales.GroupBy(s => s.SalesOrderId!.Value).ToDictionary(g => g.Key, g => g.First());
        var ids = bySalesOrder.Keys.ToList();
        var query = db.ChannelOrders.AsNoTracking().Include(o => o.Fees).Where(o => o.SalesOrderId != null && ids.Contains(o.SalesOrderId.Value));
        if (accountId is { } account)
        {
            query = query.Where(o => o.AccountId == account);
        }

        var orders = await query.AsSplitQuery().ToListAsync(cancellationToken);
        var orderIds = orders.Select(o => o.Id).ToList();
        var belowMinimum = (await db.ChannelOrderPendings.AsNoTracking()
            .Where(p => orderIds.Contains(p.ChannelOrderId) && p.Kind == ChannelOrderPendingKinds.SoldBelowMinimum).Select(p => p.ChannelOrderId).Distinct()
            .ToListAsync(cancellationToken)).ToHashSet();
        var percent = accounts.ToDictionary(a => a.Id, a => a.EstimatedTaxPercent);
        return orders.Select(o => ChannelResultCalculator.Build(o, bySalesOrder[o.SalesOrderId!.Value], period.From, period.To, percent.GetValueOrDefault(o.AccountId),
            belowMinimum.Contains(o.Id))).ToList();
    }

    private List<ChannelResultAccountRow> AccountRows(IEnumerable<Account> accounts, List<OrderFigure> current, List<OrderFigure> previous, bool canSee) =>
        accounts.Select(a => new ChannelResultAccountRow(a.Id, a.Channel, connectors.NameOf(a.Channel), a.Name,
            ChannelResultCalculator.Totals(current.Where(f => f.Order.AccountId == a.Id).ToList(), canSee),
            ChannelResultCalculator.Totals(previous.Where(f => f.Order.AccountId == a.Id).ToList(), canSee))).ToList();

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<OrderFigure> figures, CancellationToken cancellationToken)
    {
        var ids = figures.SelectMany(f => f.Sale.Lines.Select(l => l.ProductId)).Distinct().ToList();
        return ids.Count == 0 ? [] : (await products.FindManyAsync(ids, cancellationToken)).ToDictionary(p => p.ProductId, p => p.Description);
    }

    /// <summary>Até três alertas, em ordem de valor (CA 21). Cada um abre a visão filtrada; o sistema sugere, não muda preço.</summary>
    private List<ChannelResultAlert> Alerts(List<OrderFigure> current, ChannelResultTotals totals, ChannelResultTotals previous, Dictionary<Guid, string> names)
    {
        var limit = options.Value.AlertLeftoverPercent;
        var alerts = new List<ChannelResultAlert>();
        var low = ChannelResultCalculator.Products(current, names, true).Where(p => p.PctBest is { } pct && pct < limit).ToList();
        if (low.Count > 0)
        {
            var text = low.Count == 1
                ? string.Create(PtBr, $"1 produto vende com sobra abaixo de {limit:0.#}% neste canal")
                : string.Create(PtBr, $"{low.Count} produtos vendem com sobra abaixo de {limit:0.#}% neste canal");
            alerts.Add(new ChannelResultAlert("low_leftover", text, "products-low", low.Sum(p => p.Revenue)));
        }

        if (totals.ComposedRevenue is > 0m && previous.ComposedRevenue is > 0m && totals.FeesBest is { } fees && previous.FeesBest is { } before)
        {
            var now = Math.Round(fees / totals.ComposedRevenue.Value * 100m, 1, MidpointRounding.AwayFromZero);
            var then = Math.Round(before / previous.ComposedRevenue.Value * 100m, 1, MidpointRounding.AwayFromZero);
            if (now - then >= options.Value.AlertFeeRisePoints)
            {
                alerts.Add(new ChannelResultAlert("fees_rose", string.Create(PtBr, $"As tarifas do canal subiram de {then:0.0}% para {now:0.0}% da venda"), "accounts",
                    Math.Round((now - then) / 100m * totals.ComposedRevenue.Value, 2)));
            }
        }

        var below = current.Where(f => f.BelowMinimum).ToList();
        if (below.Count > 0)
        {
            alerts.Add(new ChannelResultAlert("below_minimum", below.Count == 1 ? "Vendido abaixo do mínimo: 1 pedido" : $"Vendido abaixo do mínimo: {below.Count} pedidos",
                "orders-below-minimum", below.Sum(f => f.Revenue)));
        }

        return alerts.OrderByDescending(a => a.Value).Take(3).ToList();
    }

    private static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private bool FinanceReleased() => tenant.Resolved?.IsReleased(FinanceModule) == true;

    private async Task<bool> CanSeeCostAsync(CancellationToken cancellationToken) => await permissions.HasPermissionAsync("sales", "view_cost", cancellationToken);
}
