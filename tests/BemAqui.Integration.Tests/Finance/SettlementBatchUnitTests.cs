using BemAqui.Finance.Application.PartnerSettlement;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>INT-14a, unidade: sinais por tipo, totais, janela de datas, campos por tipo, dado pessoal e a impressão digital da linha.</summary>
public class SettlementBatchUnitTests
{
    private static readonly DateOnly Today = new(2026, 12, 5);

    private static PartnerSettlementBatchBody Body(DateOnly? date = null, PartnerSettlementTotals? totals = null, params PartnerSettlementLineBody[] lines)
    {
        var expected = SettlementBatchRules.Totals(lines.Select(l => (l.Type!, l.Amount)).ToList());
        return new PartnerSettlementBatchBody("liq:gateway:2026-12-04", "gateway", date ?? Today.AddDays(-1), lines,
            totals ?? new PartnerSettlementTotals(expected.In, expected.Out, expected.Net, expected.Lines));
    }

    [Fact]
    public void Sinal_vem_do_tipo_e_o_ajuste_segue_o_valor()
    {
        SettlementBatchRules.Effect("recebimento", 10m).Should().Be(10m);
        SettlementBatchRules.Effect("adiantamento_cliente", 10m).Should().Be(10m);
        SettlementBatchRules.Effect("repasse_terceiros", 10m).Should().Be(-10m);
        SettlementBatchRules.Effect("taxa_gateway", 10m).Should().Be(-10m);
        SettlementBatchRules.Effect("transferencia", 10m).Should().Be(-10m);
        SettlementBatchRules.Effect("ajuste", -3m).Should().Be(-3m);
        SettlementBatchRules.Effect("ajuste", 3m).Should().Be(3m);

        var totals = SettlementBatchRules.Totals([("recebimento", 100m), ("taxa_gateway", 2.5m), ("ajuste", -1m), ("adiantamento_cliente", 50m)]);
        totals.Should().Be((150m, 3.5m, 146.5m, 4));
    }

    [Fact]
    public void Corpo_valido_passa()
    {
        SettlementBatchValidation.Validate(Body(lines:
        [
            new("recebimento", 100m, 12), new("adiantamento_cliente", 50m, ContractExternalId: "ctr-1"), new("repasse_terceiros", 30m, 38),
            new("taxa_gateway", 2.5m), new("transferencia", 60m, CounterAccountKey: "bank_main"), new("ajuste", -1m, Memo: "Correção do dia 03"),
        ]), Today).Should().BeNull();
    }

    [Fact]
    public void Totais_diferentes_da_soma_recusam_com_o_esperado()
    {
        var error = SettlementBatchValidation.Validate(Body(totals: new PartnerSettlementTotals(100m, 0m, 100m, 2), lines: [new("recebimento", 100m), new("taxa_gateway", 1m)]), Today)!;

        error.Code.Should().Be("totals_mismatch");
        error.Data!["expected"].Should().Be(new PartnerSettlementTotals(100m, 1m, 99m, 2));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-46)]
    public void Data_futura_ou_fora_da_janela_recusa(int days)
    {
        SettlementBatchValidation.Validate(Body(Today.AddDays(days), lines: [new("recebimento", 1m)]), Today)!.Code.Should().Be("date_out_of_window");
    }

    [Fact]
    public void Data_de_hoje_e_do_limite_da_janela_passam()
    {
        SettlementBatchValidation.Validate(Body(Today, lines: [new("recebimento", 1m)]), Today).Should().BeNull();
        SettlementBatchValidation.Validate(Body(Today.AddDays(-45), lines: [new("recebimento", 1m)]), Today).Should().BeNull();
    }

    [Theory]
    [InlineData("recebimento", -1)]
    [InlineData("repasse_terceiros", 0)]
    [InlineData("ajuste", 0)]
    public void So_o_ajuste_aceita_negativo_e_nada_aceita_zero(string type, decimal amount)
    {
        SettlementBatchValidation.Validate(Body(lines: [new(type, amount)]), Today)!.Fields!.Keys.Should().Contain("lines[0].amount");
    }

    [Fact]
    public void Adiantamento_exige_contrato_e_repasse_aceita_sem()
    {
        SettlementBatchValidation.Validate(Body(lines: [new("adiantamento_cliente", 10m)]), Today)!.Fields!.Keys.Should().Contain("lines[0].contractExternalId");
        SettlementBatchValidation.Validate(Body(lines: [new("repasse_terceiros", 10m)]), Today).Should().BeNull();
    }

    [Fact]
    public void Campos_so_no_tipo_certo()
    {
        SettlementBatchValidation.Validate(Body(lines: [new("transferencia", 10m)]), Today)!.Fields!.Keys.Should().Contain("lines[0].counterAccountKey");
        SettlementBatchValidation.Validate(Body(lines: [new("transferencia", 10m, CounterAccountKey: "gateway")]), Today)!.Fields!.Keys.Should().Contain("lines[0].counterAccountKey");
        SettlementBatchValidation.Validate(Body(lines: [new("recebimento", 10m, CounterAccountKey: "bank_main")]), Today)!.Fields!.Keys.Should().Contain("lines[0].counterAccountKey");
        SettlementBatchValidation.Validate(Body(lines: [new("taxa_gateway", 10m, ReceivableExternalIds: ["fat-1"])]), Today)!.Fields!.Keys.Should().Contain("lines[0].receivableExternalIds");
        SettlementBatchValidation.Validate(Body(lines: [new("pix", 10m)]), Today)!.Fields!.Keys.Should().Contain("lines[0].type");
        SettlementBatchValidation.Validate(Body(lines: [new("recebimento", 10.123m)]), Today)!.Fields!.Keys.Should().Contain("lines[0].amount");
        SettlementBatchValidation.Validate(Body(lines: [new("recebimento", 10m, Category: "Marketplace")]), Today)!.Fields!.Keys.Should().Contain("lines[0].category");
    }

    [Fact]
    public void Memo_com_dado_pessoal_e_externalId_com_cpf_recusam()
    {
        SettlementBatchValidation.Validate(Body(lines: [new("repasse_terceiros", 10m, Memo: "Pix para fulano@exemplo.com")]), Today)!.Code.Should().Be("personal_data_not_allowed");
        SettlementBatchValidation.Validate(Body(lines: [new("repasse_terceiros", 10m, Memo: new string('a', 81))]), Today)!.Fields!.Keys.Should().Contain("lines[0].memo");
        SettlementBatchValidation.Validate(Body(lines: [new("adiantamento_cliente", 10m, ContractExternalId: "52998224725")]), Today)!.Fields!.Keys
            .Should().Contain("lines[0].contractExternalId");
        SettlementBatchValidation.Validate(Body(lines: [new("recebimento", 1m)]) with { ExternalId = "529.982.247-25" }, Today)!.Fields!.Keys.Should().Contain("externalId");
    }

    [Theory]
    [InlineData("11999998888")]
    [InlineData("cli:12345678909:2026")]
    [InlineData("fone:9999-8888")]
    public void Identificador_externo_com_telefone_ou_cpf_dentro_recusa(string id)
    {
        SettlementBatchValidation.ExternalId(id, "externalId").Should().NotBeNull();
        SettlementBatchValidation.Validate(Body(lines: [new("recebimento", 1m)]) with { ExternalId = id }, Today)!.Fields!.Keys.Should().Contain("externalId");
        SettlementBatchValidation.Validate(Body(lines: [new("adiantamento_cliente", 10m, ContractExternalId: id)]), Today)!.Fields!.Keys.Should().Contain("lines[0].contractExternalId");
    }

    [Theory]
    [InlineData("lote-2026-12-05")]
    [InlineData("liq:gateway:2026-12-05")]
    [InlineData("ctr-1")]
    [InlineData("0190a3c4-7d1e-7b2a-9f00-123456789abc")]
    public void Identificador_externo_comum_passa(string id) =>
        SettlementBatchValidation.ExternalId(id, "externalId").Should().BeNull();

    [Fact]
    public void Limite_de_linhas()
    {
        var many = Enumerable.Range(0, SettlementBatchValidation.MaxLines + 1).Select(_ => new PartnerSettlementLineBody("recebimento", 1m)).ToArray();
        SettlementBatchValidation.Validate(Body(lines: many), Today)!.Fields!.Keys.Should().Contain("lines");
        SettlementBatchValidation.Validate(Body(lines: []), Today)!.Fields!.Keys.Should().Contain("lines");
    }

    [Fact]
    public void Impressao_digital_muda_com_o_conteudo_e_ignora_a_ordem_dos_titulos()
    {
        var a = SettlementBatchRules.Fingerprint("recebimento", 10m, 3, null, "saas", null, null, ["b", "a"]);
        SettlementBatchRules.Fingerprint("recebimento", 10.00m, 3, null, "saas", null, null, ["a", "b"]).Should().Be(a);
        SettlementBatchRules.Fingerprint("recebimento", 10.01m, 3, null, "saas", null, null, ["a", "b"]).Should().NotBe(a);
        SettlementBatchRules.Fingerprint("recebimento", 10m, 4, null, "saas", null, null, ["a", "b"]).Should().NotBe(a);
    }

    [Fact]
    public void Situacao_pela_conciliacao()
    {
        SettlementBatchRules.StatusOf(3, 0).Should().Be(SettlementBatchStatus.Received);
        SettlementBatchRules.StatusOf(3, 1).Should().Be(SettlementBatchStatus.PartiallyReconciled);
        SettlementBatchRules.StatusOf(3, 3).Should().Be(SettlementBatchStatus.Reconciled);
        SettlementBatchService.StatusCode(SettlementBatchStatus.PartiallyReconciled).Should().Be("partially_reconciled");
    }

    [Fact]
    public void Descricao_do_lancamento_resumido()
    {
        SettlementBatchService.Describe("Parceiro", "repasse_terceiros", 38, "campanha").Should().Be("Liquidação Parceiro: Repasse a terceiros (38 mov.) · campanha");
        SettlementBatchService.Describe("Parceiro", "taxa_gateway", 1, null).Should().Be("Liquidação Parceiro: Taxa do gateway");
    }
}
