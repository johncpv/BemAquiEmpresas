using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00m1, unidade: saneamento do relatório (CA 5 e 6), casamento pedido a pedido com a tolerância (CA 9), situação (CA 15) e a semana (CA 13).</summary>
public class ChannelPayoutRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly PayoutLimits Limits = new(10, 120, Today);
    private static readonly DateOnly Day = Today.AddDays(-1);

    private static PayoutReportRaw Report(params PayoutLineRaw[] lines) => new("S1", "BRL", Day, Day, lines);

    private static PayoutLineRaw Release(string reference = "R1", decimal gross = 300m, decimal fee = 60m, decimal net = 240m, string? order = "2000001") =>
        new(reference, PayoutReleaseKinds.OrderRelease, "Commission", order, gross, fee, net, Day);

    [Fact]
    public void Relatorio_valido_assina_os_valores_e_recalcula_os_totais()
    {
        var (report, rejection) = PayoutInput.Sanitize(Report(Release(),
            new PayoutLineRaw("F1", PayoutReleaseKinds.Fee, "Unknown", "2000001", 0m, 5m, 5m, Day),
            new PayoutLineRaw("E1", PayoutReleaseKinds.Refund, null, "2000001", 0m, 0m, 50m, Day),
            new PayoutLineRaw("A1", PayoutReleaseKinds.Adjustment, null, null, 0m, 0m, -1.25m, Day),
            new PayoutLineRaw("W1", PayoutReleaseKinds.Withdrawal, null, null, 0m, 0m, 100m, Day)) with { DeclaredNet = 83.75m }, "S1", Limits);

        rejection.Should().BeNull();
        report!.Lines.Select(l => l.Net).Should().Equal(240m, -5m, -50m, -1.25m, -100m);
        report.Lines[1].FeeKind.Should().Be(ChannelFeeKinds.Other, "tarifa de tipo desconhecido vira Outras tarifas");
        (report.TotalIn, report.TotalOut, report.TotalNet).Should().Be((240m, 156.25m, 83.75m));
    }

    [Theory]
    [InlineData("other_seller")]
    [InlineData("currency")]
    [InlineData("future")]
    [InlineData("too_old")]
    [InlineData("too_many")]
    [InlineData("negative")]
    [InlineData("net_differs")]
    [InlineData("bad_ref")]
    [InlineData("duplicated")]
    [InlineData("withdrawal_with_order")]
    [InlineData("release_without_order")]
    [InlineData("declared_total")]
    [InlineData("fraction")]
    [InlineData("outside_period")]
    public void Relatorio_fora_das_regras_e_recusado_inteiro(string caso)
    {
        var raw = caso switch
        {
            "other_seller" => Report(Release()) with { SellerId = "S2" },
            "currency" => Report(Release()) with { Currency = "USD" },
            "future" => Report(Release()) with { To = Today.AddDays(1) },
            "too_old" => Report(Release()) with { From = Today.AddDays(-121) },
            "too_many" => Report([.. Enumerable.Range(0, 11).Select(i => Release("R" + i))]),
            "negative" => Report(Release(gross: -1m, fee: 0m, net: -1m)),
            "net_differs" => Report(Release(net: 239m)),
            "bad_ref" => Report(Release("=CMD()")),
            "duplicated" => Report(Release(), Release()),
            "withdrawal_with_order" => Report(new PayoutLineRaw("W1", PayoutReleaseKinds.Withdrawal, null, "2000001", 0m, 0m, 10m, Day)),
            "release_without_order" => Report(Release(order: null)),
            "declared_total" => Report(Release()) with { DeclaredNet = 241m },
            "fraction" => Report(Release(gross: 300.001m, net: 240.001m)),
            _ => Report(Release() with { ReleasedOn = Day.AddDays(-1) }),
        };

        var (report, rejection) = PayoutInput.Sanitize(raw, "S1", Limits);

        report.Should().BeNull();
        rejection.Should().NotBeNull();
    }

    [Fact]
    public void Casamento_decide_por_pedido_e_a_tolerancia_so_muda_o_grupo()
    {
        var order = Guid.NewGuid();
        var title = Guid.NewGuid();
        PayoutMatcher.Decide(null, 240m, 0m).Should().Be(PayoutMatch.NoOrder);
        PayoutMatcher.Decide(new PayoutOrderTarget(order, null, null, false), 240m, 0m).Should().Be(PayoutMatch.Pending);
        PayoutMatcher.Decide(new PayoutOrderTarget(order, title, 240m, true), 240m, 0m).Should().Be(PayoutMatch.AlreadySettled);
        PayoutMatcher.Decide(new PayoutOrderTarget(order, title, 240m, false), 240m, 0m).Should().Be(PayoutMatch.Matched);
        PayoutMatcher.Decide(new PayoutOrderTarget(order, title, 240m, false), 239.50m, 0m).Should().Be(PayoutMatch.AmountDiffers);
        PayoutMatcher.Decide(new PayoutOrderTarget(order, title, 240m, false), 239.50m, 0.50m).Should().Be(PayoutMatch.WithinTolerance);
        PayoutMatcher.Decide(new PayoutOrderTarget(order, title, 240m, false), 239.49m, 0.50m).Should().Be(PayoutMatch.AmountDiffers);
        PayoutMatcher.DifferenceText(-0.5m).Should().StartWith("Diferença -").And.EndWith("0,50");
        PayoutMatcher.DifferenceText(1m).Should().StartWith("Diferença +").And.EndWith("1,00");
    }

    [Fact]
    public void Situacao_do_repasse_segue_as_decisoes()
    {
        PayoutMatcher.Situation(true, [(PayoutReleaseKinds.OrderRelease, PayoutMatch.AmountDiffers)]).Should().Be(PayoutSituation.Confirmed);
        PayoutMatcher.Situation(false, [(PayoutReleaseKinds.OrderRelease, PayoutMatch.Pending), (PayoutReleaseKinds.OrderRelease, PayoutMatch.AmountDiffers)])
            .Should().Be(PayoutSituation.ToCheck);
        PayoutMatcher.Situation(false, [(PayoutReleaseKinds.OrderRelease, PayoutMatch.WithinTolerance), (PayoutReleaseKinds.Withdrawal, PayoutMatch.NoOrder)])
            .Should().Be(PayoutSituation.NoDifference);
        PayoutMatcher.Situation(false, [(PayoutReleaseKinds.Adjustment, PayoutMatch.NoOrder)]).Should().Be(PayoutSituation.WithDifference);
        PayoutMatcher.Situation(false, [(PayoutReleaseKinds.OrderRelease, PayoutMatch.AmountDiffers)]).Should().Be(PayoutSituation.WithDifference);
    }

    [Theory]
    [InlineData("2026-12-07", "2026-12-07")]
    [InlineData("2026-12-13", "2026-12-07")]
    [InlineData("2026-12-14", "2026-12-14")]
    [InlineData("2027-01-01", "2026-12-28")]
    public void Semana_vai_de_segunda_a_domingo(string day, string monday) =>
        PayoutMatcher.WeekStart(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture))
            .Should().Be(DateOnly.Parse(monday, System.Globalization.CultureInfo.InvariantCulture));
}
