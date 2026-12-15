using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>INT-09b: regras puras do aceite do fechamento (efeito das linhas, lançamentos, contratos inativos, aceite automático, motivo, saldo de abertura), sem banco.</summary>
public class PartnerClosingAcceptanceRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly Guid ContractA = Guid.NewGuid();
    private static readonly Guid ContractB = Guid.NewGuid();
    private static readonly Guid Revenue = Guid.NewGuid();
    private static readonly Guid Center = Guid.NewGuid();

    private static PartnerPeriodClosing Closing(decimal? cashReceived = null, decimal? opening = null, bool ledgerChecked = false, decimal? batchReceived = null,
        decimal adjustments = 0m) => new()
    {
        AppId = Guid.NewGuid(), ClientId = "app", AppName = "Aplicativo", ExternalId = "f-1", Competence = November, BodyHash = "x", ReceivedAt = Now, UpdatedAt = Now,
        CashReceived = cashReceived, BatchReceived = batchReceived, CashPassedThrough = cashReceived is null ? null : 0m, BatchPassedThrough = batchReceived is null ? null : 0m,
        CashFees = cashReceived is null ? null : 0m, BatchFees = batchReceived is null ? null : 0m, AdvancesOpening = opening, AdvancesLedgerChecked = ledgerChecked,
        Adjustments = adjustments, Result = 100m,
    };

    private static PartnerPeriodClosingLine Line(Guid contract, string type, decimal amount, DateOnly? adjusts = null) => new()
    {
        ContractId = contract, ContractExternalId = contract == ContractA ? "ctr-a" : "ctr-b", LineType = type, Amount = amount, AccountId = Revenue, CostCenterId = Center,
        AdjustsCompetence = adjusts,
    };

    private static PartnerPeriodClosingContract Row(Guid contract, decimal? consumed = null) => new()
    {
        ContractId = contract, ContractExternalId = contract == ContractA ? "ctr-a" : "ctr-b", ContractNumber = contract == ContractA ? "CTR-0001" : "CTR-0002",
        AdvancesConsumed = consumed,
    };

    [Theory]
    [InlineData("receita", 100, 100)]
    [InlineData("ajuste", -20, -20)]
    [InlineData("ajuste", 15, 15)]
    [InlineData("deducao_imposto", 6, -6)]
    [InlineData("custo_repasse", 30, -30)]
    [InlineData("taxa", 4.5, -4.5)]
    public void Efeito_da_linha_no_resultado(string type, double amount, double expected) =>
        PartnerClosingAcceptanceRules.Effect(type, (decimal)amount).Should().Be((decimal)expected);

    [Fact]
    public void Lancamentos_somam_por_contrato_tipo_e_competencia_corrigida_sem_zeros_e_com_o_consumo_do_adiantamento()
    {
        var closing = Closing();
        PartnerPeriodClosingLine[] lines =
        [
            Line(ContractA, "receita", 600.10m), Line(ContractA, "receita", 399.90m), Line(ContractA, "taxa", 50m),
            Line(ContractB, "ajuste", -20m, new DateOnly(2026, 10, 1)), Line(ContractB, "ajuste", 5m),
            Line(ContractB, "custo_repasse", 10m), Line(ContractB, "custo_repasse", -10m),
        ];
        var advanceCenter = Guid.NewGuid();

        var entries = PartnerClosingAcceptanceRules.Entries(closing, lines, [Row(ContractA, consumed: 30m), Row(ContractB, consumed: 0m)],
            new Dictionary<Guid, Guid?> { [ContractA] = advanceCenter }, Now);

        var result = entries.Where(e => e.Kind == PartnerClosingEntryKind.Result).ToList();
        result.Select(e => (e.ContractExternalId, e.LineType, e.Amount, e.LineCount)).Should().BeEquivalentTo(new[]
        {
            ("ctr-a", "receita", 1000m, 2), ("ctr-a", "taxa", -50m, 1), ("ctr-b", "ajuste", -20m, 1), ("ctr-b", "ajuste", 5m, 1),
        }, "o custo que soma zero não vira lançamento");
        result.Should().OnlyContain(e => e.Competence == November && e.ClosingId == closing.Id && e.AccountId == Revenue && e.CostCenterId == Center);
        result.Single(e => e.Amount == -20m).AdjustsCompetence.Should().Be(new DateOnly(2026, 10, 1), "o ajuste guarda a competência de origem");
        result.Single(e => e.LineType == "receita").ContractNumber.Should().Be("CTR-0001");
        result.Sum(e => e.Amount).Should().Be(935m);

        var consumption = entries.Should().ContainSingle(e => e.Kind == PartnerClosingEntryKind.AdvanceConsumption).Subject;
        (consumption.ContractId, consumption.Amount, consumption.AccountId, consumption.CostCenterId).Should().Be((ContractA, -30m, (Guid?)null, (Guid?)advanceCenter));
    }

    [Fact]
    public void Contrato_cancelado_concluido_ou_que_sumiu_e_inativo()
    {
        var rows = new[] { Row(ContractA), Row(ContractB), new PartnerPeriodClosingContract { ContractId = Guid.NewGuid(), ContractExternalId = "ctr-c", ContractNumber = "CTR-3" },
            new PartnerPeriodClosingContract { ContractId = Guid.NewGuid(), ContractExternalId = "ctr-d", ContractNumber = "CTR-4" } };
        PartnerContractRef Ref(Guid id, ContractState state) => new(id, null, "N", null, state, November, null, null);
        var links = new Dictionary<string, PartnerContractRef>(StringComparer.Ordinal)
        {
            ["ctr-a"] = Ref(ContractA, ContractState.Active), ["ctr-b"] = Ref(ContractB, ContractState.Cancelled), ["ctr-c"] = Ref(Guid.NewGuid(), ContractState.Active),
        };
        PartnerClosingAcceptanceRules.InactiveContracts(rows, links, November).Select(c => (c.ContractExternalId, c.Status)).Should().Equal(
            ("ctr-b", "cancelled"), ("ctr-c", "removed"), ("ctr-d", "removed"));

        PartnerContractRef Done(DateTimeOffset at) => new(ContractB, null, "N", null, ContractState.Completed, November, null, at);
        links["ctr-b"] = Done(new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero));
        PartnerClosingAcceptanceRules.InactiveContracts([Row(ContractB)], links, November).Single().Status.Should().Be("completed", "concluído antes da competência");
        links["ctr-b"] = Done(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
        PartnerClosingAcceptanceRules.InactiveContracts([Row(ContractB)], links, November).Should().BeEmpty("revisão B3: concluído durante a competência ainda vale para ela");
        links["ctr-b"] = Done(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        PartnerClosingAcceptanceRules.InactiveContracts([Row(ContractB)], links, November).Should().BeEmpty("concluído depois da competência");
        PartnerClosingAcceptanceRules.InactiveContracts([Row(ContractA)], links, November).Should().BeEmpty();
    }

    [Fact]
    public void Aceite_automatico_so_com_conferencia_efetiva_sem_aviso_sem_ajuste_e_com_todos_os_contratos_ativos()
    {
        var conferido = Closing(cashReceived: 900m, batchReceived: 900m);
        PartnerClosingAcceptanceRules.CanAutoAccept(true, conferido, 0, false).Should().BeTrue();
        PartnerClosingAcceptanceRules.CanAutoAccept(false, conferido, 0, false).Should().BeFalse();
        PartnerClosingAcceptanceRules.CanAutoAccept(true, conferido, 1, false).Should().BeFalse("contrato inativo exige uma pessoa");
        PartnerClosingAcceptanceRules.CanAutoAccept(true, Closing(), 0, false).Should().BeFalse("revisão M1: sem cashCheck não há conferência; omitir não aceita sozinho");
        PartnerClosingAcceptanceRules.CanAutoAccept(true, Closing(cashReceived: 900m), 0, false).Should().BeFalse("conferência de caixa sem lote");
        PartnerClosingAcceptanceRules.CanAutoAccept(true, Closing(cashReceived: 900m, batchReceived: 850m), 0, false).Should().BeFalse("caixa em trânsito é aviso");
        PartnerClosingAcceptanceRules.CanAutoAccept(true, conferido, 0, true).Should().BeFalse("linha de ajuste exige uma pessoa");
        PartnerClosingAcceptanceRules.CanAutoAccept(true, Closing(cashReceived: 900m, batchReceived: 900m, adjustments: -5m), 0, false).Should().BeFalse();
        PartnerClosingAcceptanceRules.CanAutoAccept(true, Closing(cashReceived: 900m, batchReceived: 900m, opening: 0m), 0, false).Should().BeFalse("adiantamentos sem conferir com os lotes");
        PartnerClosingAcceptanceRules.CanAutoAccept(true, Closing(cashReceived: 900m, batchReceived: 900m, opening: 0m, ledgerChecked: true), 0, false).Should().BeTrue();
        var decided = Closing(cashReceived: 900m, batchReceived: 900m);
        decided.Accept(null, true, false, Now);
        PartnerClosingAcceptanceRules.CanAutoAccept(true, decided, 0, false).Should().BeFalse();
    }

    [Fact]
    public void Aceite_e_recusa_so_de_aguardando_aceite()
    {
        var closing = Closing();
        var by = Guid.NewGuid();
        closing.Reject(by, "Diverge", Now);
        (closing.Status, closing.DecidedBy, closing.RejectionReason, closing.DecidedAt).Should().Be((PartnerClosingStatus.Rejected, (Guid?)by, "Diverge", (DateTimeOffset?)Now));
        closing.Invoking(c => c.Accept(by, false, false, Now)).Should().Throw<InvalidOperationException>();
        closing.Invoking(c => c.Reject(by, "De novo", Now)).Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("   ", true)]
    [InlineData("Receita de março diverge do extrato", false)]
    public void Motivo_da_recusa_e_obrigatorio(string? reason, bool invalid) =>
        (PartnerClosingAcceptanceRules.ValidateReason(reason) is not null).Should().Be(invalid);

    [Fact]
    public void Motivo_longo_ou_com_dado_pessoal_e_recusado()
    {
        PartnerClosingAcceptanceRules.ValidateReason(new string('a', 501))!.Message.Should().Contain("500");
        PartnerClosingAcceptanceRules.ValidateReason(new string('a', 500)).Should().BeNull();
        PartnerClosingAcceptanceRules.ValidateReason("Fale com fulano@email.com")!.Code.Should().Be("personal_data_not_allowed");
    }

    [Fact]
    public void Saldo_de_abertura_falha_fechada_na_primeira_vez_e_some_depois_do_primeiro_aceite()
    {
        PartnerClosingAcceptanceRules.OpeningProblem(0m, null, 0m, false).Should().BeNull("carteira que começa zerada");
        PartnerClosingAcceptanceRules.OpeningProblem(150m, null, 150m, false).Should().BeNull("o saldo veio todo dos lotes");
        PartnerClosingAcceptanceRules.OpeningProblem(100m, null, 0m, false)!.Code.Should().Be(PartnerClosingAcceptanceRules.OpeningMissingCode);
        PartnerClosingAcceptanceRules.OpeningProblem(100m, 100m, 0m, false).Should().BeNull();
        PartnerClosingAcceptanceRules.OpeningProblem(250m, 100m, 150m, false).Should().BeNull();
        var mismatch = PartnerClosingAcceptanceRules.OpeningProblem(90m, 100m, 0m, false)!;
        (mismatch.Code, mismatch.Field).Should().Be((PartnerClosingRules.AdvancesMismatchCode, "opening"));
        PartnerClosingAcceptanceRules.OpeningProblem(999m, null, 0m, true).Should().BeNull("depois do primeiro aceite vale a conferência do saldo final");
    }

    [Fact]
    public void Aviso_do_fechamento_aponta_para_o_recurso_pelo_externalId_escapado()
    {
        var accepted = OutboundWebhookCatalog.All.Single(t => t.Type == "period_closing.accepted");
        OutboundWebhookCatalog.All.Should().Contain(t => t.Type == "period_closing.rejected");
        accepted.ResourceIdField.Should().Be("external_id");
        OutboundWebhookCatalog.ResourceFor(accepted, Guid.NewGuid(), new Dictionary<string, object?> { ["external_id"] = "fech 2026/11" })
            .Should().Be("/api/v1/integration/period-closings/fech%202026%2F11");
    }
}
