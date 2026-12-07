using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01g, regras sem banco: competência AAAA-MM, variação e limite, a última quantidade por item, linhas e valor (2 casas), degraus por competência, espera da
/// competência pendente, cortesia do valor zero e o piso da assinatura com início no passado.
/// </summary>
public class SubscriptionUsageRulesTests
{
    private static DateOnly D(int y, int m, int d = 1) => new(y, m, d);

    private static SubscriptionItem Item(decimal price, decimal quantity, int position) =>
        new() { Description = "Item " + position, UnitPrice = price, Quantity = quantity, Position = position, ItemId = Guid.CreateVersion7() };

    [Theory]
    [InlineData("2027-01", 2027, 1)]
    [InlineData("2026-12", 2026, 12)]
    public void Competencia_e_o_mes_calendario(string text, int y, int m) => SubscriptionUsageRules.ParseCompetence(text).Should().Be(D(y, m));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2027-1")]
    [InlineData("2027-13")]
    [InlineData("2027-01-01")]
    [InlineData("01/2027")]
    public void Competencia_fora_do_formato_e_nula(string? text) => SubscriptionUsageRules.ParseCompetence(text).Should().BeNull();

    [Theory]
    [InlineData(100, 130, 30, false)]
    [InlineData(100, 130.01, 30, true)]
    [InlineData(100, 69.99, 30, true)]
    [InlineData(100, 70, 30, false)]
    [InlineData(100, 100, 0, false)]
    [InlineData(100, 100.01, 0, true)]
    [InlineData(0, 10, 30, true)]
    [InlineData(0, 0, 30, false)]
    public void Variacao_acima_do_limite_pede_confirmacao(double previous, double current, int limit, bool expected) =>
        SubscriptionUsageRules.NeedsConfirmation((decimal)previous, (decimal)current, limit).Should().Be(expected);

    [Fact]
    public void Variacao_em_percentual_e_nula_sem_anterior()
    {
        SubscriptionUsageRules.VariationPct(200m, 250m).Should().Be(25m);
        SubscriptionUsageRules.VariationPct(0m, 250m).Should().BeNull();
    }

    [Fact]
    public void Sem_uso_vale_a_ultima_quantidade_por_item_e_a_pendente_nao_conta()
    {
        var admin = Item(49.90m, 2, 1);
        var operador = Item(19.90m, 5, 2);
        List<SubscriptionItem> items = [admin, operador];
        List<UsagePeriod> usages =
        [
            new(D(2027, 1), UsageStatus.Reported, new Dictionary<Guid, decimal> { [admin.Id] = 3, [operador.Id] = 5 }),
            new(D(2027, 3), UsageStatus.PendingConfirmation, new Dictionary<Guid, decimal> { [admin.Id] = 10, [operador.Id] = 5 }),
        ];

        SubscriptionUsageRules.QuantitiesAt(items, usages, D(2026, 12)).Should().Equal(new Dictionary<Guid, decimal> { [admin.Id] = 2, [operador.Id] = 5 }, "antes de qualquer uso, a contratada");
        SubscriptionUsageRules.QuantitiesAt(items, usages, D(2027, 2))[admin.Id].Should().Be(3, "sem uso em fevereiro, a de janeiro");
        SubscriptionUsageRules.QuantitiesAt(items, usages, D(2027, 3))[admin.Id].Should().Be(3, "a pendente não conta");
        SubscriptionUsageRules.QuantitiesAt(items, usages, D(2027, 1), exceptCompetence: D(2027, 1))[admin.Id].Should().Be(2, "o valor anterior ignora o próprio mês");
    }

    [Fact]
    public void Linhas_uma_por_item_com_duas_casas_e_o_valor_e_a_soma()
    {
        var a = Item(33.333m, 3, 1);
        var b = Item(19.90m, 5, 2);
        var (lines, amount) = SubscriptionUsageRules.LinesOf([b, a], new Dictionary<Guid, decimal> { [a.Id] = 3 });
        lines.Select(l => l.Description).Should().Equal("Item 1", "Item 2");
        lines[0].Amount.Should().Be(100m);
        lines[1].Amount.Should().Be(99.50m);
        amount.Should().Be(199.50m);
    }

    [Fact]
    public void Degraus_por_competencia_e_a_pendente_fica_em_espera_ela_e_as_seguintes()
    {
        var admin = Item(10m, 10, 1);
        List<UsagePeriod> usages =
        [
            new(D(2027, 1), UsageStatus.Reported, new Dictionary<Guid, decimal> { [admin.Id] = 12 }),
            new(D(2027, 3), UsageStatus.PendingConfirmation, new Dictionary<Guid, decimal> { [admin.Id] = 30 }),
        ];
        var pricing = SubscriptionUsageRules.Pricing([admin], usages);
        pricing.BaseAmount.Should().Be(100m);
        var billable = new BillableSubscription(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "Licenças", pricing.BaseAmount, 10, D(2026, 12), 0, false,
            PriceSteps: pricing.Steps, BaseLines: pricing.BaseLines, HeldCompetences: pricing.Held);

        billable.ByUsage.Should().BeTrue();
        billable.AmountFor(D(2026, 12)).Should().Be(100m);
        billable.AmountFor(D(2027, 1)).Should().Be(120m);
        billable.AmountFor(D(2027, 2)).Should().Be(120m, "sem uso, a última");
        billable.LinesFor(D(2027, 2))!.Single().Quantity.Should().Be(12);
        billable.IsHeld(D(2027, 2)).Should().BeFalse();
        billable.IsHeld(D(2027, 3)).Should().BeTrue("variação acima do limite espera a confirmação");
        billable.IsHeld(D(2027, 4)).Should().BeTrue("nenhum mês depois de um pendente sai antes dele");
    }

    [Fact]
    public void Assinatura_que_nao_e_por_uso_fica_igual()
    {
        var billable = new BillableSubscription(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "Suporte mensal", 500m, 10, D(2026, 12), 0, false);
        billable.ByUsage.Should().BeFalse();
        billable.LinesFor(D(2027, 1)).Should().BeNull("o título continua sem linhas");
        billable.IsHeld(D(2027, 1)).Should().BeFalse();
        var charge = SubscriptionSchedule.ChargeFor(0m, 10, D(2026, 12), 0, false, D(2027, 1));
        SubscriptionInvoiceService.UsageCharge(billable, charge).Kind.Should().Be(SubscriptionInvoiceKind.Regular, "a regra da cortesia vale só na assinatura por uso");
    }

    [Fact]
    public void Mes_com_valor_zero_na_assinatura_por_uso_vira_cortesia()
    {
        var item = Item(10m, 0, 1);
        var pricing = SubscriptionUsageRules.Pricing([item], []);
        var billable = new BillableSubscription(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "Licenças", 0m, 10, D(2026, 12), 0, false,
            BaseLines: pricing.BaseLines);
        var charge = SubscriptionSchedule.ChargeFor(0m, 10, D(2026, 12), 0, false, D(2027, 1));
        SubscriptionInvoiceService.UsageCharge(billable, charge).Kind.Should().Be(SubscriptionInvoiceKind.Waived);
    }

    [Theory]
    [InlineData(2026, 12, 7, 2026, 12, 7, 10, 2026, 12)]
    [InlineData(2026, 12, 7, 2026, 12, 7, 9, 2027, 1)]
    [InlineData(2026, 12, 20, 2026, 12, 7, 10, null, null)]
    [InlineData(2026, 11, 1, 2026, 12, 7, 10, 2026, 12)]
    [InlineData(2026, 11, 1, 2026, 12, 7, 9, 2027, 1)]
    [InlineData(2026, 11, 1, 2026, 12, 25, 10, 2027, 1)]
    public void Inicio_no_passado_cobra_a_partir_da_primeira_competencia_com_vencimento_a_3_dias(int sy, int sm, int sd, int ty, int tm, int td, int dueDay, int? fy, int? fm) =>
        SubscriptionUsageRules.BackdatedFloor(D(sy, sm, sd), D(ty, tm, td), dueDay, 3).Should().Be(fy is { } y ? D(y, fm!.Value) : null);
}
