using BemAqui.BuildingBlocks.Integration;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>INT-09a: regras puras do fechamento de competência (formato, totais, adiantamentos, contratos, ordem das competências), sem banco.</summary>
public class PartnerClosingRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 5);
    private static readonly DateOnly November = new(2026, 11, 1);

    private static PartnerClosingBody Valid(Func<PartnerClosingBody, PartnerClosingBody>? change = null)
    {
        var body = new PartnerClosingBody("fechamento:2026-11:1", "2026-11",
            [
                new PartnerClosingLineBody("ctr-1", "receita", 1000m, "saas"),
                new PartnerClosingLineBody("ctr-1", "deducao_imposto", 60m),
                new PartnerClosingLineBody("ctr-2", "custo_repasse", 300m),
                new PartnerClosingLineBody("ctr-2", "taxa", 40m, Memo: "Taxa do meio de pagamento"),
                new PartnerClosingLineBody("ctr-2", "ajuste", -10.5m, AdjustsCompetence: "2026-10"),
            ],
            new PartnerClosingTotalsBody(new Dictionary<string, decimal> { ["receita"] = 1000m, ["deducao_imposto"] = 60m, ["custo_repasse"] = 300m, ["taxa"] = 40m, ["ajuste"] = -10.5m },
                2, 5, 589.5m,
                new PartnerAdvancesBody(100m, 50m, 30m, 120m, [new PartnerContractAdvancesBody("ctr-1", 100m, 50m, 30m, 120m)])),
            new PartnerCashCheckBody(900m, 300m, 40m));
        return change is null ? body : change(body);
    }

    [Fact]
    public void Fechamento_valido_passa_e_os_totais_batem()
    {
        PartnerClosingRules.Validate(Valid(), Today).Should().BeNull();
        PartnerClosingRules.CheckTotals(Valid()).Should().BeEmpty();
        var (general, byContract) = PartnerClosingRules.CheckAdvances(Valid().Totals!.CustomerAdvances);
        (general.Count, byContract.Count).Should().Be((0, 0));
    }

    [Theory]
    [InlineData("2026-12")] // em andamento
    [InlineData("2027-01")] // futura
    [InlineData("2026-13")]
    [InlineData("26-11")]
    [InlineData(null)]
    public void Competencia_em_andamento_futura_ou_fora_do_formato_responde_validation(string? competence) =>
        PartnerClosingRules.Validate(Valid(b => b with { Competence = competence }), Today)!.Fields!.Should().ContainKey("competence", "CA 3");

    [Fact]
    public void Ajuste_exige_competencia_anterior_e_aceita_negativo_os_outros_tipos_nao()
    {
        PartnerClosingRules.Validate(Valid(b => b with { Lines = [new PartnerClosingLineBody("c", "ajuste", -5m)] }), Today)!.Fields!.Should().ContainKey("lines[0].adjustsCompetence", "CA 5");
        PartnerClosingRules.Validate(Valid(b => b with { Lines = [new PartnerClosingLineBody("c", "ajuste", -5m, AdjustsCompetence: "2026-11")] }), Today)!.Fields!
            .Should().ContainKey("lines[0].adjustsCompetence", "a competência corrigida é anterior à do fechamento");
        PartnerClosingRules.Validate(Valid(b => b with { Lines = [new PartnerClosingLineBody("c", "receita", -5m)] }), Today)!.Fields!.Should().ContainKey("lines[0].amount");
        PartnerClosingRules.Validate(Valid(b => b with { Lines = [new PartnerClosingLineBody("c", "receita", 5m, AdjustsCompetence: "2026-10")] }), Today)!.Fields!
            .Should().ContainKey("lines[0].adjustsCompetence");
        PartnerClosingRules.Validate(Valid(b => b with { Lines = [new PartnerClosingLineBody("c", "receita", 5.001m)] }), Today)!.Fields!.Should().ContainKey("lines[0].amount", "2 casas");
    }

    [Theory]
    [InlineData("12345678909")] // CPF válido
    [InlineData("11.222.333/0001-81")]
    [InlineData("com espaço")]
    public void ContractExternalId_com_CPF_ou_fora_do_formato_e_recusado(string id) =>
        PartnerClosingRules.Validate(Valid(b => b with { Lines = [new PartnerClosingLineBody(id, "receita", 5m)] }), Today).Should().NotBeNull();

    [Theory]
    [InlineData("Pago por maria@email.com")]
    [InlineData("CPF 123.456.789-09")]
    [InlineData("Fone (11) 98765-4321")]
    [InlineData("Pix 123e4567-e89b-12d3-a456-426614174000")]
    public void Memo_com_dado_pessoal_responde_personal_data_not_allowed(string memo) =>
        PartnerClosingRules.Validate(Valid(b => b with { Lines = [new PartnerClosingLineBody("c", "taxa", 5m, Memo: memo)] }), Today)!.Code.Should().Be("personal_data_not_allowed");

    [Theory]
    [InlineData("Taxa da plataforma nov/26")]
    [InlineData("Lote 2026-11")]
    public void Memo_sem_dado_pessoal_passa(string memo) => PartnerFreeText.HasPersonalData(memo).Should().BeFalse();

    [Fact]
    public void Soma_diferente_dos_totais_vira_totals_mismatch_com_informado_e_calculado()
    {
        var body = Valid(b => b with { Totals = b.Totals! with { ByType = new Dictionary<string, decimal>(b.Totals.ByType!) { ["receita"] = 999m }, Contracts = 3 } });
        var reasons = PartnerClosingRules.CheckTotals(body);
        reasons.Should().Contain(r => r.Code == "totals_mismatch" && r.Field == "totals.byType.receita" && r.Informed == 999m && r.Computed == 1000m, "CA 2");
        reasons.Should().Contain(r => r.Field == "totals.contracts");
    }

    [Fact]
    public void Adiantamento_que_nao_fecha_recusa_o_contrato_e_a_soma_dos_contratos_diferente_do_total_e_motivo_geral()
    {
        var advances = new PartnerAdvancesBody(100m, 50m, 30m, 120m, [new PartnerContractAdvancesBody("ctr-1", 100m, 50m, 30m, 119m)]);
        var (general, byContract) = PartnerClosingRules.CheckAdvances(advances);
        byContract.Should().ContainKey("ctr-1").WhoseValue.Single().Code.Should().Be("advances_mismatch", "CA 5b");
        general.Should().Contain(r => r.Field == "totals.customerAdvances.closing");
    }

    [Fact]
    public void Contrato_desconhecido_cancelado_ou_encerrado_antes_da_competencia_e_recusado_e_o_encerrado_durante_ela_passa()
    {
        PartnerClosingRules.ContractProblem(null, November)!.Code.Should().Be("contract_not_found");
        PartnerClosingRules.ContractProblem(Link(ContractState.Cancelled), November)!.Code.Should().Be("contract_not_active");
        PartnerClosingRules.ContractProblem(Link(ContractState.Completed, new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero)), November)!.Code.Should().Be("contract_not_active");
        PartnerClosingRules.ContractProblem(Link(ContractState.Completed, new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero)), November).Should().BeNull("último mês da relação");
        PartnerClosingRules.ContractProblem(Link(ContractState.Active), November).Should().BeNull();
    }

    private static PartnerContractRef Link(ContractState state, DateTimeOffset? completedAt = null) =>
        new(Guid.NewGuid(), null, "CTR-1", Guid.NewGuid(), state, new DateOnly(2025, 1, 1), null, completedAt);

    [Fact]
    public void Ordem_das_competencias_primeiro_livre_anterior_aceita_ja_fechada_e_pendente()
    {
        PartnerClosingRules.PeriodState(November, []).Should().BeNull("o primeiro fechamento do aplicativo pode ser de qualquer mês encerrado");
        PartnerClosingRules.PeriodState(November, [(November.AddMonths(-1), PartnerClosingStatus.Accepted)]).Should().BeNull();
        PartnerClosingRules.PeriodState(November, [(November.AddMonths(-1), PartnerClosingStatus.AwaitingAcceptance)])!.Code.Should().Be("previous_period_open", "CA 3");
        PartnerClosingRules.PeriodState(November, [(November.AddMonths(-2), PartnerClosingStatus.Accepted)])!.Code.Should().Be("previous_period_open");
        PartnerClosingRules.PeriodState(November, [(November, PartnerClosingStatus.Accepted)])!.Code.Should().Be("period_closed", "CA 4");
        PartnerClosingRules.PeriodState(November.AddMonths(-3), [(November, PartnerClosingStatus.Accepted)])!.Code.Should().Be("period_closed");
        PartnerClosingRules.PeriodState(November, [(November.AddMonths(-1), PartnerClosingStatus.Accepted), (November, PartnerClosingStatus.AwaitingAcceptance)])!.Code.Should().Be("closing_pending");
        PartnerClosingRules.PeriodState(November, [(November.AddMonths(-1), PartnerClosingStatus.Accepted), (November, PartnerClosingStatus.Rejected)]).Should()
            .BeNull("recusado por pessoa: o aplicativo manda outro com externalId novo");
    }

    [Fact]
    public void Hash_do_corpo_ignora_a_ordem_das_chaves_da_soma_por_tipo_e_muda_com_o_valor()
    {
        var reordered = Valid(b => b with { Totals = b.Totals! with { ByType = new Dictionary<string, decimal>(b.Totals.ByType!.Reverse()) } });
        PartnerClosingRules.BodyHash(reordered).Should().Be(PartnerClosingRules.BodyHash(Valid()));
        PartnerClosingRules.BodyHash(Valid(b => b with { Competence = "2026-10" })).Should().NotBe(PartnerClosingRules.BodyHash(Valid()));
    }

    [Fact]
    public void Hash_do_corpo_nao_depende_da_escala_do_decimal()
    {
        // Revisão B3: 10.0 e 10.00 são o mesmo valor.
        var scaled = Valid(b => b with
        {
            Lines = [.. b.Lines!.Select(l => l with { Amount = l.Amount!.Value * 1.00m })],
            Totals = b.Totals! with { Result = b.Totals.Result!.Value * 1.0m, ByType = b.Totals.ByType!.ToDictionary(p => p.Key, p => p.Value * 1.000m) },
        });
        PartnerClosingRules.BodyHash(scaled).Should().Be(PartnerClosingRules.BodyHash(Valid()));
        PartnerClosingRules.BodyHash(Valid(b => b with { Totals = b.Totals! with { Result = 589.51m } })).Should().NotBe(PartnerClosingRules.BodyHash(Valid()));
    }

    [Fact]
    public void Adiantamentos_sem_quebra_por_contrato_responde_validation()
    {
        PartnerClosingRules.Validate(Valid(b => b with { Totals = b.Totals! with { CustomerAdvances = new PartnerAdvancesBody(0m, 10m, 0m, 10m) } }), Today)!.Fields!
            .Should().ContainKey("totals.customerAdvances.byContract", "CA 5b: no total e por contrato");
    }

    [Fact]
    public void Trava_do_fechamento_so_cobre_contratos_que_existem_para_o_aplicativo()
    {
        var appId = Guid.NewGuid();
        var known = new Dictionary<string, PartnerContractRef>(StringComparer.Ordinal) { ["ctr-1"] = Link(ContractState.Active) };
        PartnerClosingService.LockKeys(appId, known).Should().Equal([PartnerContractLocks.KeyOf(appId, "ctr-1")], "externalId inventado não ocupa trava");
        PartnerClosingService.LockKeys(appId, new Dictionary<string, PartnerContractRef>()).Should().BeEmpty();
    }

    [Fact]
    public void Codigos_de_erro_da_API_nao_se_repetem() =>
        IntegrationErrorCodes.All.GroupBy(c => c, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).Should().BeEmpty("revisão B2");

    [Fact]
    public void Caixa_diferente_dos_lotes_e_aviso_em_transito_e_sem_lotes_e_indisponivel()
    {
        var withBatches = new PartnerPeriodClosing { CashReceived = 900m, CashPassedThrough = 300m, CashFees = 40m, BatchReceived = 850m, BatchPassedThrough = 300m, BatchFees = 40m };
        PartnerClosingService.Warnings(withBatches).Should().ContainSingle().Which.Should().Match<PartnerClosingWarning>(w => w.Code == "cash_in_transit" && w.Amount == 50m, "CA 6");
        PartnerClosingService.Warnings(withBatches).Single().Message.Should().StartWith("Em trânsito: R$");
        PartnerClosingService.Warnings(new PartnerPeriodClosing { CashReceived = 900m }).Single().Code.Should().Be("cash_check_unavailable");
        PartnerClosingService.Checks(withBatches).Single(c => c.Code == "cash").State.Should().Be(PartnerClosingCheckState.Warning);
    }
}
