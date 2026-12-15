using System.Diagnostics;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-14b, unidade: o motor de sugestão de grupo (CA 1, 3 e 5: soma exata, linhas de fora tiradas, diferença mostrada, um lançamento por dia e sentido, grupo parcial)
/// e a situação do lote com grupo parcial e "Conferido sem extrato" (CA 3, 4 e 6).
/// </summary>
public class SettlementGroupUnitTests
{
    private static readonly DateOnly Day = new(2026, 12, 4);

    private static GroupLine Line(decimal amount, int sequence, int day = 0) => new(Guid.CreateVersion7(), Day.AddDays(day), amount, sequence);

    private static List<GroupLine> Many(int count, decimal amount, int start = 0) => Enumerable.Range(start, count).Select(i => Line(amount, i)).ToList();

    [Fact]
    public void Trinta_e_oito_saidas_somando_o_repasse_viram_o_grupo_exato()
    {
        var lines = Many(38, -100m);
        var entry = new GroupEntry(Guid.CreateVersion7(), Day, -3800m, 38);

        var group = SettlementGroupSuggester.Suggest([entry], lines).Should().ContainSingle().Subject;

        group.Exact.Should().BeTrue();
        group.Selected.Should().HaveCount(38);
        group.Sum.Should().Be(-3800m);
        group.Difference.Should().Be(0m);
    }

    [Fact]
    public void Linha_que_nao_e_da_operacao_fica_fora_da_selecao_mas_entre_as_candidatas()
    {
        var lines = Many(38, -100m);
        var supplier = Line(-1234.56m, 99);
        lines.Add(supplier);

        var group = SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, -3800m, 38)], lines).Single();

        group.Exact.Should().BeTrue();
        group.Selected.Should().HaveCount(38).And.NotContain(supplier.Id);
        group.Candidates.Should().Contain(supplier.Id).And.HaveCount(39);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Tira_ate_tres_linhas_de_fora_para_a_soma_bater(int outsiders)
    {
        var lines = Many(10, -50m);
        var extra = Enumerable.Range(0, outsiders).Select(i => Line(-7.10m - i, 50 + i)).ToList();
        lines.AddRange(extra);

        var group = SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, -500m, 10)], lines).Single();

        group.Exact.Should().BeTrue();
        group.Selected.Should().NotIntersectWith(extra.Select(e => e.Id));
    }

    [Fact]
    public void Sem_soma_exata_o_unico_lancamento_do_dia_leva_todas_e_mostra_a_diferenca()
    {
        var lines = Many(37, -100m);

        var group = SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, -3800m, 38)], lines).Single();

        group.Exact.Should().BeFalse();
        group.Selected.Should().HaveCount(37);
        group.Sum.Should().Be(-3700m);
        group.Difference.Should().Be(-100m);
    }

    [Fact]
    public void Dois_lancamentos_no_mesmo_dia_e_sentido_dividem_as_linhas_sem_repetir()
    {
        var payouts = Many(5, -100m);
        var fees = Many(3, -2.5m, 10);
        var payout = new GroupEntry(Guid.CreateVersion7(), Day, -500m, 5);
        var fee = new GroupEntry(Guid.CreateVersion7(), Day, -7.5m, 3);

        var groups = SettlementGroupSuggester.Suggest([fee, payout], [.. payouts, .. fees]);

        groups.Should().HaveCount(2).And.OnlyContain(g => g.Exact);
        groups.Single(g => g.TransactionId == payout.TransactionId).Selected.Should().BeEquivalentTo(payouts.Select(p => p.Id));
        groups.Single(g => g.TransactionId == fee.TransactionId).Selected.Should().BeEquivalentTo(fees.Select(p => p.Id));
    }

    [Fact]
    public void Dois_lancamentos_sem_soma_exata_deixam_a_escolha_para_a_pessoa()
    {
        var lines = Many(4, -33m);
        var groups = SettlementGroupSuggester.Suggest(
            [new GroupEntry(Guid.CreateVersion7(), Day, -500m, 5), new GroupEntry(Guid.CreateVersion7(), Day, -70m, 3)], lines);

        groups.Should().HaveCount(2).And.OnlyContain(g => g.Selected.Count == 0 && g.Candidates.Count == 4 && !g.Exact);
    }

    [Fact]
    public void So_entram_linhas_do_mesmo_dia_e_sentido()
    {
        var sameDay = Many(2, -10m);
        var otherDay = Line(-10m, 5, 1);
        var inflow = Line(10m, 6);

        var group = SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, -20m, 2)], [.. sameDay, otherDay, inflow]).Single();

        group.Candidates.Should().BeEquivalentTo(sameDay.Select(l => l.Id));
    }

    [Fact]
    public void Grupo_parcial_sugere_so_o_que_falta()
    {
        // 38 repasses de R$ 100: 30 já ligados por um grupo parcial; faltam R$ 800 e chegaram as 8 linhas do resto.
        var rest = Many(8, -100m);

        var group = SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, -800m, 38)], rest).Single();

        group.Exact.Should().BeTrue();
        group.Selected.Should().HaveCount(8);
    }

    [Fact]
    public void Sem_linha_candidata_nao_ha_grupo()
    {
        SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, -800m, 8)], []).Should().BeEmpty();
        SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, 0m, 8)], Many(2, -1m)).Should().BeEmpty();
    }

    [Fact]
    public void Quinhentas_linhas_sem_soma_exata_respondem_rapido()
    {
        // CA 7 (parte pura): o pior caso do motor, que tenta tirar 1, 2 e 3 linhas sem achar.
        var lines = Enumerable.Range(0, 500).Select(i => Line(-(10m + (i * 0.37m)), i)).ToList();
        var watch = Stopwatch.StartNew();

        SettlementGroupSuggester.Suggest([new GroupEntry(Guid.CreateVersion7(), Day, -1m, 500)], lines);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData(3, 0, 0, false, SettlementBatchStatus.Received)]
    [InlineData(3, 0, 0, true, SettlementBatchStatus.CheckedWithoutStatement)]
    [InlineData(3, 0, 1, false, SettlementBatchStatus.PartiallyReconciled)]
    [InlineData(3, 1, 0, false, SettlementBatchStatus.PartiallyReconciled)]
    [InlineData(3, 1, 0, true, SettlementBatchStatus.PartiallyReconciled)]
    [InlineData(3, 3, 0, false, SettlementBatchStatus.Reconciled)]
    [InlineData(0, 0, 0, false, SettlementBatchStatus.Received)]
    public void Situacao_do_lote_com_grupo_parcial_e_conferencia_sem_extrato(int transactions, int reconciled, int partial, bool checkedWithout, SettlementBatchStatus expected) =>
        SettlementBatchRules.StatusOf(transactions, reconciled, partial, checkedWithout).Should().Be(expected);
}
