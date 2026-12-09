using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00g2, regras puras: quando a alta fica retida, os limites que nunca desligam e o que o recálculo não apaga da situação decidida pelo envio.</summary>
public class PublishBreakerRulesTests
{
    [Theory]
    [InlineData(10, 60, true)]
    [InlineData(10, 60.5, true)]
    [InlineData(10, 20, false)]
    [InlineData(10, 21, true)]
    [InlineData(10, 30, true)]
    [InlineData(2, 9, false)]
    [InlineData(0, 12, true)]
    [InlineData(100, 3, false)]
    [InlineData(100, 0, false)]
    public void Alta_acima_das_unidades_ou_da_proporcao_fica_retida(decimal from, decimal to, bool held) =>
        PublishBreaker.IsRiseHeld(from, to, 50, 2m, 10).Should().Be(held);

    [Theory]
    [InlineData(0, 2, 50)]
    [InlineData(1001, 2, 50)]
    [InlineData(50, 1, 50)]
    [InlineData(50, 10.5, 50)]
    [InlineData(50, 1.555, 50)]
    [InlineData(50, 2, 0)]
    [InlineData(50, 2, 501)]
    public void Limite_fora_da_faixa_e_recusado(int units, decimal factor, int batch)
    {
        var account = ChannelAccount.Connect("stk", "S1", "Loja", null, DateTimeOffset.UtcNow).Value;
        account.SetBreakerLimits(units, factor, batch, 1000, 10m, 500).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Recalculo_nao_apaga_retido_e_ir_para_fora_do_envio_limpa()
    {
        var now = DateTimeOffset.UtcNow;
        var state = PublishedState.For(Guid.NewGuid());
        state.SetStock(10m, PublishedStockStatus.Pending, null, now);
        state.Hold(StockCauses.Sweep, now);
        state.SetStock(12m, PublishedStockStatus.Pending, null, now);
        (state.StockStatus, state.StockTarget, state.StockHeldCause).Should().Be((PublishedStockStatus.Held, (decimal?)12m, StockCauses.Sweep));

        state.Approve(Guid.NewGuid(), now);
        (state.StockStatus, state.IsApproved).Should().Be((PublishedStockStatus.Pending, true));
        state.Published(12m, now);
        (state.StockStatus, state.IsApproved, state.StockHeldCause).Should().Be((PublishedStockStatus.InSync, false, (string?)null));
        state.SetStock(12m, PublishedStockStatus.Pending, null, now);
        state.StockStatus.Should().Be(PublishedStockStatus.InSync, "o alvo é o publicado: segue em dia");

        state.Hold(StockCauses.Event, now);
        state.SetStock(null, PublishedStockStatus.Skipped, PublishedStockSkipReason.Disabled, now);
        (state.StockStatus, state.StockHeldCause).Should().Be((PublishedStockStatus.Skipped, (string?)null));
    }
}
