using BemAqui.Purchasing.Application;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Purchasing;

/// <summary>CFG-05a CA 6: os textos do aviso ao comprador (unidade, sem banco).</summary>
public class MakeNoticeTests
{
    [Fact]
    public void Linha_que_saiu_diz_o_item_a_solicitacao_e_quem_mudou()
    {
        MakeNotice.Text(["CAB-1 Cabo"], "SC-2026-0007", true, "Ana").Should().Be("O item CAB-1 Cabo passou a Fabricado e saiu da solicitação SC-2026-0007. (alterado por Ana)");
        MakeNotice.Text(["A", "B"], "SC-2026-0007", true, null).Should().Be("Os itens A, B passaram a Fabricado e saíram da solicitação SC-2026-0007.");
    }

    [Fact]
    public void Linha_que_continua_pede_a_decisao_do_comprador()
    {
        MakeNotice.Text(["CAB-1 Cabo"], "SC-2026-0007", false, null).Should().Be("O item CAB-1 Cabo passou a Fabricado e continua na solicitação SC-2026-0007: decida se compra ou cancela a linha.");
        MakeNotice.Text(["A", "B"], "SC-1", false, "Ana").Should().Contain("continuam na solicitação SC-1").And.Contain("decida se compra ou cancela as linhas");
    }
}
