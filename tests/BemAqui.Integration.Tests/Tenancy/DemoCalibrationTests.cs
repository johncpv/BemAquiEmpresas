using BemAqui.DemoScripts.Industria;
using BemAqui.DemoScripts.Oficina;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// Calibragem das demos sem banco (19/12/2026): a forma da história não depende do dia em que a vitrine é refeita. Antes, o sorteio pela data e as contas fixas
/// em dia fixo do mês faziam o ticket da oficina ir de R$ 637 a R$ 755 e o vale do caixa da indústria de R$ −43 mil a R$ −104 mil conforme a data, e os testes de
/// carga falhavam em quase todos os dias. Aqui o plano roda para apresentações num dia útil, no fim de semana e no fim do mês (com fevereiro) e confere as faixas
/// do <see cref="DemoOficinaLoadTests"/> e do <see cref="DemoIndustriaLoadTests"/>.
/// </summary>
public sealed class DemoCalibrationTests
{
    /// <summary>Dias da apresentação (o dia seguinte ao último da história): quinta, sábado, domingo, fins de mês de 31, 28 e 30 dias e um dia 1.</summary>
    public static TheoryData<string> Presentations => ["2026-12-17", "2026-12-19", "2026-12-20", "2027-01-31", "2027-02-28", "2027-04-30", "2027-05-01"];

    [Theory]
    [MemberData(nameof(Presentations))]
    public void Plano_da_oficina_fica_nos_numeros_da_apresentacao(string presentation)
    {
        var last = DateOnly.Parse(presentation, System.Globalization.CultureInfo.InvariantCulture).AddDays(-1);
        var first = last.AddDays(-(OficinaData.HistoryDays - 1));
        var quotes = new List<(int At, PlannedQuote Plan, decimal Amount)>();
        for (var at = 0; at < OficinaData.HistoryDays; at++)
        {
            var count = OficinaPlan.QuotesOn(OficinaScript.ScriptVersion, at, first.AddDays(at).DayOfWeek);
            var number = OficinaPlan.QuotesBefore(OficinaScript.ScriptVersion, first, at);
            for (var i = 0; i < count; i++)
            {
                var plan = OficinaPlan.Quote(number + i);
                quotes.Add((at, plan, OficinaPlan.Amount(plan, at > 0 && OficinaPlan.OilAtCounter(plan))));
            }
        }

        // O título do serviço nasce na aprovação; nos 30 dias entram os serviços aprovados e a fatura mensal das frotas do dia 60.
        var window = quotes.Where(q => q.At >= OficinaData.HistoryDays - 30 && q.Plan.Outcome == PlannedOutcome.Approved).ToList();
        var revenue = window.Sum(q => q.Amount) + OficinaData.Fleets.Sum(f => f.Monthly);
        var ticket = window.Average(q => q.Amount);

        quotes.Count.Should().BeInRange(399, 441, "420 orçamentos, ±5%");
        ((decimal)quotes.Count(q => q.Plan.Outcome == PlannedOutcome.Approved) / quotes.Count).Should().BeInRange(0.70m, 0.86m, "78% aprovados");
        revenue.Should().BeInRange(91_200m + 500m, 100_800m - 500m, "R$ 96.000, ±5%, com folga para o que o plano não modela");
        ticket.Should().BeInRange(650m + 10m, 720m - 10m, "ticket de R$ 685");
    }

    [Theory]
    [MemberData(nameof(Presentations))]
    public void Contas_fixas_da_industria_ficam_fora_do_vale(string presentation)
    {
        var today = DateOnly.Parse(presentation, System.Globalization.CultureInfo.InvariantCulture);
        var mz2 = IndustriaData.Deals.Single(d => d.Key == "MZ-2");
        // O aço chega dois dias depois da compra e é pago em 30/60 dias: a segunda parcela abre o vale; a parcela combinada do MZ-2 o fecha.
        var valleyFrom = mz2.PurchaseDay + 2 + 60 - IndustriaData.HistoryDays;
        var valleyTo = mz2.SecondParcelDay!.Value - IndustriaData.HistoryDays;
        valleyFrom.Should().Be(43, "o vale começa na sétima semana à frente");
        valleyTo.Should().Be(52);

        foreach (var (_, description, _, offset, _) in IndustriaData.MonthlyBills)
        {
            var day = IndustriaData.BillDueDay(today, offset);
            var dues = Enumerable.Range(-5, 10).Select(m => new DateOnly(today.Year, today.Month, 1).AddMonths(m).AddDays(day - 1))
                .Select(d => d.DayNumber - today.DayNumber).ToList();
            dues.Count(d => d is >= -IndustriaData.HistoryDays and < 0).Should().Be(3, description + ": três meses pagos na história");
            dues.Count(d => d is >= 0 and < 43).Should().Be(2, description + ": duas antes do vale");
            dues.Should().NotContain(d => d >= valleyFrom && d < valleyTo + 7, description + ": nenhuma no vale nem logo depois da parcela do MZ-2");
        }
    }
}
