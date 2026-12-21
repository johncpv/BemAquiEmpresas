using System.Globalization;
using System.Text;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Time;
using BemAqui.DemoScripts.Retail;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.HR.Application;
using BemAqui.Inventory.Application;
using BemAqui.Parties.Application;
using BemAqui.Pos.Application;
using BemAqui.Sales.Contracts;

namespace BemAqui.DemoScripts.Supermercado;

/// <summary>
/// Os números do roteiro nos últimos 30 dias até o fim do último dia (CA 9): o que o dono vê (faturamento, ticket, margem, perdas, fiado) e as contagens dos
/// cadastros. Só leitura, pelos mesmos casos de uso das telas; o teste confere com a tolerância declarada.
/// </summary>
public sealed record SupermercadoMetrics(
    DateOnly Day, int Items, int Parties, int Employees, int Coupons30, decimal Revenue30, decimal Cost30, decimal MarginPct30, decimal Ticket30, decimal Losses30,
    decimal BillsMonth, decimal FiadoOpen, decimal FiadoOver30, int FiadoCustomersOpen)
{
    /// <summary>Resultado do mês: margem das vendas, menos as perdas e as despesas fixas do mês (a taxa da maquininha fica de fora desta conta).</summary>
    public decimal Result30 => Revenue30 - Cost30 - Losses30 - BillsMonth;

    public string Describe()
    {
        var b = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        b.Append(c, $"dia {Day:yyyy-MM-dd}: itens {Items}, terceiros {Parties}, funcionários {Employees}; 30 dias: cupons {Coupons30}, faturamento {Revenue30:0.00}, ");
        b.Append(c, $"custo {Cost30:0.00}, margem {MarginPct30:0.0}%, ticket {Ticket30:0.00}, perdas {Losses30:0.00}, despesas {BillsMonth:0.00}, resultado {Result30:0.00}; ");
        b.Append(c, $"fiado em aberto {FiadoOpen:0.00} ({FiadoCustomersOpen} clientes), há mais de 30 dias {FiadoOver30:0.00}");
        return b.ToString();
    }
}

internal sealed partial class SupermercadoRun
{
    /// <summary>Os números no fim do último dia da história (só nele: a consulta de margem de 30 dias é pesada); nulo nos demais.</summary>
    internal async Task<SupermercadoMetrics?> MetricsAsync()
    {
        var yesterday = BusinessTime.Today(Get<TimeProvider>()).AddDays(-1);
        if (day.Date < yesterday)
        {
            return null;
        }

        As(RetailDemo.Owner);
        var one = new PageRequest(1, 1);
        var items = (await Get<ItemService>().ListAsync(new ItemListQuery(null, null, null, false), one, ct)).Total;
        var parties = (await Get<PartyService>().ListAsync(new PartyListQuery(null, null, false), one, ct)).Total;
        var employees = (await Get<EmployeeService>().ListAsync(new EmployeeListQuery(null, null, null), one, ct)).Total;

        var sales = await Get<ISaleMargins>().ForPeriodAsync(SaleChannel.Pos, day.Date.AddDays(-29), day.Date, ct);
        var revenue = sales.Sum(s => s.Revenue);
        var cost = sales.Sum(s => s.Cost ?? 0m);
        var margin = revenue == 0 ? 0 : (revenue - cost) / revenue * 100m;
        var ticket = sales.Count == 0 ? 0 : revenue / sales.Count;

        var receivables = Get<ReceivableService>();
        decimal open = 0, over30 = 0;
        var customers = 0;
        for (var i = 0; i < SupermercadoData.FiadoCustomers; i++)
        {
            var page = await receivables.ListAsync(new ReceivableListQuery(null, null, await PartyAsync(SupermercadoData.Customers[i]), null, null), new PageRequest(1, PageRequest.MaxPageSize), ct);
            var rows = page.Page.Items.Where(r => r.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && r.Balance > 0).ToList();
            customers += rows.Count > 0 ? 1 : 0;
            open += rows.Sum(r => r.Balance);
            over30 += rows.Where(r => day.Date.DayNumber - r.IssueDate.DayNumber > 30).Sum(r => r.Balance);
        }

        return new SupermercadoMetrics(day.Date, items, parties, employees, sales.Count, revenue, cost, Math.Round(margin, 1), Math.Round(ticket, 2),
            LossCost.TryGetValue(day.TenantId, out var losses) ? Math.Round(losses / Math.Max(1, (decimal)(await IndexAsync()) / 30m), 2) : 0m,
            SupermercadoData.MonthlyBills.Sum(b => b.Amount), open, over30, customers);
    }

    /// <summary>
    /// A manhã da vitrine: os caixas 02 e 03 abertos, com as primeiras vendas, e a cadeia de eventos do caixa no aparelho de agora (o modelo restaurado ou outro
    /// processo registra o aparelho de novo). O caixa 01 fica fechado (o último turno, de ontem, fechado e contado): é o caixa que o visitante registra no
    /// aparelho dele e abre do zero. Aberto pelo aparelho do roteiro, o turno ficava preso ao aparelho anterior e o caixa novo não abria (21/12/2026).
    /// </summary>
    /// <summary>Quantos caixas, a partir do 01, ficam fechados na manhã da vitrine para o visitante abrir.</summary>
    internal const int VisitorTills = 1;

    private async Task OpenTillsNowAsync()
    {
        var tills = await TillsAsync();
        var operators = await LoginOperatorsAsync(tills);
        await LoadFiadoPartiesAsync();
        var catalog = await PdvCatalogAsync(tills[0]);
        var ingestion = Get<PosEventIngestion>();
        var now = Get<TimeProvider>().GetUtcNow();
        for (var r = VisitorTills; r < tills.Count; r++)
        {
            var session = Guid.CreateVersion7();
            var events = new List<TillEvent> { RetailTill.Seal(tills[r], PosEventIngestion.CashKind, RetailTill.Open(tills[r], session, now, operators[r], FloatCents), now) };
            for (var k = 0; k < 4 - r; k++)
            {
                var lines = BuildLines(catalog, day.Random.Between(3, 12));
                var (tender, customer) = BuildTender(catalog, lines.Sum(RetailTill.LineCents));
                var (_, payload) = RetailTill.Sale(tills[r], session, now, operators[r], lines, tender, customer);
                events.Add(RetailTill.Seal(tills[r], PosEventIngestion.SaleKind, payload, now));
            }

            await RetailTill.FlushAsync(ingestion, Get<SyncDivergenceService>(), tills[r], events, _ => { }, ct);
        }
    }
}
