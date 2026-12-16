using BemAqui.DemoScripts.Retail;
using BemAqui.DemoScripts.Supermercado;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// DEMO-07, unidade: a subida dos eventos do caixa do roteiro nunca pula a cadeia. Defeito da produção: a sangria (seq N+1) tinha o instante um minuto
/// depois do cupom, o cupom seguinte (seq N+2) caía dentro desse minuto e, como os lotes eram montados pela ordem do tempo, o 25º evento do lote era o N+2
/// sem o N+1: a ingestão punha o N+2 na quarentena "Sequência quebrada".
/// </summary>
public sealed class RetailTillUnitTests
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);

    private static TillState Till() => new(Guid.NewGuid(), "LJ01", Guid.NewGuid(), 1, Guid.NewGuid(), 1);

    private static TillEvent Seal(TillState till, DateTimeOffset at) => RetailTill.Seal(till, "pos.sale", new { at }, at);

    [Fact]
    public void Lote_nunca_sobe_o_cupom_depois_da_sangria_sem_a_sangria()
    {
        var till = Till();
        var events = new List<(TillEvent Event, bool Held, bool Last)>();
        for (var i = 0; i < 24; i++)
        {
            events.Add((Seal(till, Morning.AddSeconds(i)), false, false));
        }

        // seq 25: sangria um minuto depois do cupom 24 (o instante antigo); seq 26: o próximo cupom, 30 s depois do 24 (antes da sangria), seria o 25º do lote.
        events.Add((Seal(till, Morning.AddSeconds(23).AddMinutes(1)), false, false));
        events.Add((Seal(till, Morning.AddSeconds(53)), false, false));
        for (var i = 0; i < 30; i++)
        {
            events.Add((Seal(till, Morning.AddMinutes(2).AddSeconds(i)), false, i == 29));
        }

        var batches = RetailTill.Batches([events], 25);

        var sent = Till();
        foreach (var (_, batch) in batches)
        {
            var ordered = RetailTill.InChainOrder(sent, batch);
            sent.Sent = ordered[^1].Input.Seq;
        }

        sent.Sent.Should().Be(till.Seq);
    }

    [Fact]
    public void Lotes_de_tres_caixas_com_evento_retido_seguem_a_cadeia_de_cada_um()
    {
        var tills = new[] { Till(), Till(), Till() };
        var days = new List<IReadOnlyList<(TillEvent Event, bool Held, bool Last)>>();
        var random = new Random(7);
        for (var r = 0; r < tills.Length; r++)
        {
            var list = new List<(TillEvent, bool, bool)>();
            var at = Morning;
            for (var i = 0; i < 300; i++)
            {
                at = at.AddSeconds(random.Next(0, 90));
                // Instante fora de ordem de vez em quando (sangria um minuto à frente), e a janela sem rede no caixa 02.
                var stamp = i % 17 == 5 ? at.AddMinutes(1) : at;
                list.Add((Seal(tills[r], stamp), r == 1 && i is >= 100 and < 140, i == 299));
            }

            days.Add(list);
        }

        var sent = tills.Select(t => new TillState(t.StoreId, "LJ01", t.RegisterId, t.RegisterNumber, t.DeviceId, t.Epoch)).ToArray();
        foreach (var (register, batch) in RetailTill.Batches(days, 25))
        {
            sent[register].Sent = RetailTill.InChainOrder(sent[register], batch)[^1].Input.Seq;
        }

        sent.Select(s => s.Sent).Should().Equal(tills.Select(t => t.Seq));
    }

    [Fact]
    public void Lote_com_buraco_na_cadeia_para_no_roteiro_antes_da_ingestao()
    {
        var till = Till();
        var first = Seal(till, Morning);
        Seal(till, Morning.AddMinutes(1));
        var third = Seal(till, Morning.AddMinutes(2));

        var act = () => RetailTill.InChainOrder(Till(), [first, third]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*esperado seq 2, veio 3*");
    }

    [Fact]
    public void Sangria_fica_entre_o_cupom_e_o_proximo_cupom()
    {
        SupermercadoRun.DropAt(Morning, Morning.AddSeconds(20)).Should().Be(Morning.AddSeconds(20));
        SupermercadoRun.DropAt(Morning, Morning).Should().Be(Morning);
        SupermercadoRun.DropAt(Morning, Morning.AddMinutes(5)).Should().Be(Morning.AddMinutes(1));
        SupermercadoRun.DropAt(Morning, null).Should().Be(Morning.AddMinutes(1));
    }
}
