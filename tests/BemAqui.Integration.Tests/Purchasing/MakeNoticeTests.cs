using BemAqui.Purchasing.Application;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Purchasing;

/// <summary>CFG-05a CA 6: os textos do aviso ao comprador e a chave de deduplicação (unidade, sem banco).</summary>
public class MakeNoticeTests
{
    [Fact]
    public void Linha_que_saiu_diz_o_item_a_solicitacao_e_quem_mudou()
    {
        MakeNotice.Text(["CAB-1 Cabo"], "SC-2026-0007", true, "Ana").Should().Be("O item CAB-1 Cabo passou a Fabricado e saiu da solicitação SC-2026-0007. (alterado por Ana)");
        MakeNotice.Text(["A", "B"], "SC-2026-0007", true, null).Should().Be("Os itens A e B passaram a Fabricado e saíram da solicitação SC-2026-0007.");
    }

    [Fact]
    public void Linha_que_continua_pede_a_decisao_do_comprador()
    {
        MakeNotice.Text(["CAB-1 Cabo"], "SC-2026-0007", false, null).Should().Be("O item CAB-1 Cabo passou a Fabricado e continua na solicitação SC-2026-0007: decida se compra ou cancela a linha.");
        MakeNotice.Text(["A", "B"], "SC-1", false, "Ana").Should().Contain("continuam na solicitação SC-1").And.Contain("decida se compra ou cancela as linhas");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Lista_longa_e_encurtada_e_a_solicitacao_e_o_autor_nunca_somem(bool left)
    {
        var names = Enumerable.Range(1, 40).Select(i => $"ITEM-{i:000} Chapa de aço carbono com nome bem comprido {i}").ToList();
        var text = MakeNotice.Text(names, "SC-2026-0099", left, "Fulano de Tal da Silva");
        text.Length.Should().BeLessThanOrEqualTo(MakeNotice.MaxTitle);
        text.Should().Contain("SC-2026-0099").And.Contain("alterado por Fulano").And.Contain("e mais");
    }

    [Fact]
    public void Chave_de_deduplicacao_e_curta_e_muda_com_o_evento_e_o_estado()
    {
        var request = Guid.NewGuid();
        var change = Guid.NewGuid();
        var key = ShortageRecomposer.MakeKey(request, true, change);
        key.Length.Should().BeLessThan(60);
        key.Should().Be(ShortageRecomposer.MakeKey(request, true, change));
        key.Should().NotBe(ShortageRecomposer.MakeKey(request, true, Guid.NewGuid()), "voltar a Fabricado é outra mudança e avisa de novo");
        key.Should().NotBe(ShortageRecomposer.MakeKey(request, false, change));
    }
}
