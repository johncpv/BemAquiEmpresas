using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00g1, regras puras: a fórmula do estoque publicado, a reserva só em unidades, a dependência entre as chaves e o agrupamento da prévia.</summary>
public class PublishedStockRulesTests
{
    [Theory]
    [InlineData(10, 2, 1, 8)]
    [InlineData(1, 2, 1, 0)]
    [InlineData(20, 0, 6, 3)]
    [InlineData(5, 0, 6, 0)]
    [InlineData(-3, 0, 1, 0)]
    [InlineData(10.5, 0, 1, 10)]
    public void Formula_nunca_negativa_e_para_baixo(decimal available, decimal safety, int units, decimal expected) =>
        PublishedStockMath.Target(available, safety, units).Should().Be(expected);

    [Fact]
    public void Kit_pelo_menor_componente_com_a_reserva_sobre_os_kits()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var kit = KitStock.Available([new KitComponentInfo(a, 1m, true), new KitComponentInfo(b, 2m, true)], id => id == a ? 5m : 7m);
        (kit.Available, kit.LimitingItemId).Should().Be((3m, b));
        PublishedStockMath.Target(kit.Available, 1m, 1).Should().Be(2m);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, true)]
    [InlineData(2.5, false)]
    [InlineData(-1, false)]
    [InlineData(2_000_000, false)]
    public void Reserva_so_em_unidades_inteiras(decimal units, bool valid) => PublishedStockMath.IsValidSafety(units).Should().Be(valid);

    [Fact]
    public void Enviar_estoque_exige_importar_pedidos_e_desligar_importar_desliga_as_duas()
    {
        var account = ChannelAccount.Connect("lst", "S1", "Loja", null, DateTimeOffset.UtcNow).Value;
        account.SetStockParameters(Guid.NewGuid(), 0m).IsSuccess.Should().BeTrue();
        account.TurnOnPublishStock(Guid.NewGuid(), DateTimeOffset.UtcNow, OtherSystemAnswers.No).Error!.Code.Should().Be("orders_import_required");

        account.SetImportOrders(true, Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        account.TurnOnPublishStock(Guid.NewGuid(), DateTimeOffset.UtcNow, "Talvez").IsFailure.Should().BeTrue("a resposta sobre o outro sistema é obrigatória");
        account.TurnOnPublishStock(Guid.NewGuid(), DateTimeOffset.UtcNow, OtherSystemAnswers.YesDisabled).IsSuccess.Should().BeTrue();
        account.SetStockParameters(null, 0m).IsFailure.Should().BeTrue("com a chave ligada, a conta precisa de local");

        account.SetImportOrders(false, Guid.NewGuid(), DateTimeOffset.UtcNow).Value.Should().BeTrue();
        (account.ImportOrdersEnabled, account.PublishStockEnabled).Should().Be((false, false));
    }

    [Fact]
    public void Aguardando_aprovacao_guarda_a_decisao_sem_ligar()
    {
        var account = ChannelAccount.Connect("lst", "S2", "Loja", null, DateTimeOffset.UtcNow).Value;
        account.SetImportOrders(true, Guid.NewGuid(), DateTimeOffset.UtcNow);
        account.SetStockParameters(Guid.NewGuid(), 1m);
        account.RequestPublishStockApproval(Guid.NewGuid(), DateTimeOffset.UtcNow, OtherSystemAnswers.Unknown).IsSuccess.Should().BeTrue();
        (account.PublishStockEnabled, account.IsStockApprovalPending, account.OtherSystemUpdatesStock).Should().Be((false, true, "Unknown"));
        account.TurnOnPublishStock(Guid.NewGuid(), DateTimeOffset.UtcNow, account.OtherSystemUpdatesStock).IsSuccess.Should().BeTrue();
        account.IsStockApprovalPending.Should().BeFalse();
    }

    [Theory]
    [InlineData(5, 0, StockPreviewGroups.ToZero)]
    [InlineData(0, 0, StockPreviewGroups.Same)]
    [InlineData(10, 4, StockPreviewGroups.DropHalf)]
    [InlineData(10, 5, StockPreviewGroups.Drop)]
    [InlineData(10, 6, StockPreviewGroups.Drop)]
    [InlineData(2, 8, StockPreviewGroups.Rise)]
    [InlineData(8, 8, StockPreviewGroups.Same)]
    public void Agrupamento_da_previa_pelos_limites(decimal channel, decimal target, string group) =>
        StockPreviewGroups.Classify(channel, target).Should().Be(group);

    [Theory]
    [InlineData(null)]
    [InlineData(-1.0)]
    [InlineData(2.5)]
    [InlineData(5_000_000.0)]
    public void Leitura_malformada_e_nao_lido(double? channel) =>
        StockPreviewGroups.Classify(channel is null ? null : (decimal)channel.Value, 4m).Should().Be(StockPreviewGroups.Unread);

    [Fact]
    public void Identificador_da_previa_muda_com_o_alvo_a_leitura_e_a_conta()
    {
        var account = Guid.NewGuid();
        var lines = new[] { ("a", StockPreviewGroups.Same, (decimal?)8m, (decimal?)8m) };
        var token = StockPreviewGroups.Token(account, "s", lines);
        StockPreviewGroups.Token(account, "s", lines).Should().Be(token);
        StockPreviewGroups.Token(account, "s", [("a", StockPreviewGroups.Rise, (decimal?)9m, (decimal?)8m)]).Should().NotBe(token);
        StockPreviewGroups.Token(account, "s", [("a", StockPreviewGroups.Same, (decimal?)8m, (decimal?)7m)]).Should().NotBe(token);
        StockPreviewGroups.Token(Guid.NewGuid(), "s", lines).Should().NotBe(token, "a prévia de uma conta nunca confirma a de outra");
    }
}
