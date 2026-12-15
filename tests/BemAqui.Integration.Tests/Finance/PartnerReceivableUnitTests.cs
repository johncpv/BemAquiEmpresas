using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>INT-08a, unidade: conferência do corpo do título (CA 1, 1b e 3), campos que não mudam pela API, hash do reenvio e a situação da cobrança (CA 1c, 2 e 3).</summary>
public class PartnerReceivableUnitTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static PartnerReceivableBody Body(decimal amount = 1000m, IReadOnlyList<PartnerReceivablePartBody>? composition = null, string? collection = "erp",
        DateOnly? issue = null, DateOnly? due = null, string? description = null, string? competence = null, string? contract = "ctr-1") =>
        new("cli-1", contract, "saas", description, competence, issue ?? Today.AddDays(-2), due ?? Today.AddDays(10), amount, composition, collection);

    private static string? CodeOf(PartnerReceivableBody body, string externalId = "fat-1") => PartnerReceivableValidation.Validate(externalId, body, Today)?.Code;

    [Fact]
    public void Corpo_valido_passa_e_sem_composicao_tudo_e_receita_propria()
    {
        CodeOf(Body()).Should().BeNull();
        PartnerReceivableValidation.Parts(Body(250m)).Should().Equal((PartnerReceivablePart.OwnRevenue, 250m));
        PartnerReceivableValidation.CompetenceOf(Body(issue: new DateOnly(2026, 11, 20))).Should().Be(new DateOnly(2026, 11, 1), "sem competência, o mês da emissão");
        PartnerReceivableValidation.CompetenceOf(Body(competence: "2026-10")).Should().Be(new DateOnly(2026, 10, 1));
    }

    [Fact]
    public void Composicao_precisa_somar_o_valor_com_naturezas_conhecidas_e_distintas()
    {
        PartnerReceivablePartBody Part(string nature, decimal amount) => new(nature, amount);
        CodeOf(Body(1000m, [Part("receita_propria", 300m), Part("repasse_terceiros", 700m)])).Should().BeNull();
        CodeOf(Body(1000m, [Part("receita_propria", 300m), Part("repasse_terceiros", 600m)])).Should().Be(PartnerReceivableValidation.TotalsMismatchCode, "CA 1b");
        CodeOf(Body(1000m, [Part("receita_propria", 500m), Part("receita_propria", 500m)])).Should().Be("validation");
        CodeOf(Body(1000m, [Part("comissao", 1000m)])).Should().Be("validation");
        CodeOf(Body(1000m, [Part("receita_propria", 1000.001m)])).Should().Be("validation");
        CodeOf(Body(1000m, [])).Should().Be("validation");

        var parts = PartnerReceivableValidation.Parts(Body(1000m, [Part("repasse_terceiros", 700m), Part("receita_propria", 300m)]));
        parts.Should().Equal((PartnerReceivablePart.OwnRevenue, 300m), (PartnerReceivablePart.PassThrough, 700m));
    }

    [Fact]
    public void Datas_valor_cobranca_e_texto_livre_sao_conferidos()
    {
        CodeOf(Body(issue: Today.AddDays(1))).Should().Be("validation", "emissão no futuro");
        CodeOf(Body(issue: Today, due: Today.AddDays(-1))).Should().Be("validation", "vencimento antes da emissão");
        CodeOf(Body(due: Today.AddYears(1).AddDays(1))).Should().Be("validation");
        CodeOf(Body(0m)).Should().Be("validation");
        CodeOf(Body(10.555m)).Should().Be("validation");
        CodeOf(Body(collection: null)).Should().Be("validation", "D1: collection obrigatório");
        CodeOf(Body(collection: "gateway")).Should().Be("validation");
        CodeOf(Body(competence: "2026-13")).Should().Be("validation");
        CodeOf(Body(description: new string('a', 81))).Should().Be("validation");
        CodeOf(Body(description: "Fatura do CPF 123.456.789-09")).Should().NotBeNull("sem dado pessoal no texto livre");
        CodeOf(Body(), "id com espaço").Should().NotBeNull();
        PartnerReceivableValidation.Reason(null).Should().NotBeNull();
        PartnerReceivableValidation.Reason(new string('x', 201)).Should().NotBeNull();
        PartnerReceivableValidation.Reason("Fatura emitida em duplicidade").Should().BeNull();
    }

    [Fact]
    public void Emissao_ate_12_meses_para_tras_e_competencia_perto_da_emissao_e_ate_o_mes_corrente()
    {
        // Revisão de segurança (M3).
        CodeOf(Body(issue: Today.AddMonths(-12), due: Today)).Should().BeNull("12 meses para trás ainda vale");
        CodeOf(Body(issue: Today.AddMonths(-12).AddDays(-1), due: Today)).Should().Be("validation", "mais de 12 meses para trás");
        CodeOf(Body(issue: Today.AddDays(1))).Should().Be("validation", "emissão no futuro");

        CodeOf(Body(issue: new DateOnly(2026, 12, 1), competence: "2026-12")).Should().BeNull();
        CodeOf(Body(issue: new DateOnly(2026, 12, 1), competence: "2026-11")).Should().BeNull("1 mês antes da emissão");
        CodeOf(Body(issue: new DateOnly(2026, 11, 30), competence: "2026-12")).Should().BeNull("1 mês depois da emissão, no mês corrente");
        CodeOf(Body(issue: new DateOnly(2026, 12, 1), competence: "2027-01")).Should().Be("validation", "competência depois do mês corrente");
        CodeOf(Body(issue: new DateOnly(2026, 12, 1), competence: "2026-10")).Should().Be("validation", "2 meses antes da emissão");
        CodeOf(Body(issue: new DateOnly(2026, 9, 15), due: Today, competence: "2026-11")).Should().Be("validation", "2 meses depois da emissão");
        PartnerReceivableValidation.Validate("fat-1", Body(issue: new DateOnly(2026, 12, 1), competence: "2027-01"), Today)!.Message.Should().Contain("mês corrente");
    }

    [Fact]
    public void Alerta_de_cancelamentos_e_reducoes_do_dia()
    {
        // Revisão de segurança (M2): 10 no dia ou 20% dos títulos abertos (com os mudados hoje na base).
        BemAqui.Finance.Application.PartnerHealth.PartnerHealthRules.TooManyChanges(0, 0).Should().BeFalse();
        BemAqui.Finance.Application.PartnerHealth.PartnerHealthRules.TooManyChanges(10, 1000).Should().BeTrue();
        BemAqui.Finance.Application.PartnerHealth.PartnerHealthRules.TooManyChanges(9, 1000).Should().BeFalse();
        BemAqui.Finance.Application.PartnerHealth.PartnerHealthRules.TooManyChanges(5, 20).Should().BeTrue("5 de 25 = 20%");
        BemAqui.Finance.Application.PartnerHealth.PartnerHealthRules.TooManyChanges(4, 30).Should().BeFalse();
    }

    [Fact]
    public void So_vencimento_valor_composicao_e_descricao_mudam_pela_API()
    {
        var current = new PartnerReceivable
        {
            PartyExternalId = "cli-1", ContractExternalId = "ctr-1", Category = "saas", Competence = new DateOnly(2026, 12, 1), Collection = "erp",
        };
        var issue = Today.AddDays(-2);
        PartnerReceivableValidation.LockedChanges(current, issue, Body(2000m, due: Today.AddDays(30), description: "Outra"), "saas").Should().BeEmpty();
        PartnerReceivableValidation.LockedChanges(current, issue, Body(contract: "ctr-2", collection: "none"), "saas").Should().BeEquivalentTo("contractExternalId", "collection");
        PartnerReceivableValidation.LockedChanges(current, issue, Body(competence: "2026-11"), "outra").Should().BeEquivalentTo("competence", "category");
        PartnerReceivableValidation.LockedChanges(current, issue.AddDays(-1), Body(), "saas").Should().BeEquivalentTo("issueDate");
    }

    [Fact]
    public void Hash_ignora_a_ordem_da_composicao_e_o_pedido_do_boleto_muda_com_a_revisao()
    {
        PartnerReceivablePartBody Part(string nature, decimal amount) => new(nature, amount);
        var a = PartnerReceivableValidation.BodyHash("fat-1", Body(1000m, [Part("receita_propria", 300m), Part("repasse_terceiros", 700m)]));
        var b = PartnerReceivableValidation.BodyHash("fat-1", Body(1000m, [Part("repasse_terceiros", 700m), Part("receita_propria", 300m)]));
        a.Should().Be(b);
        PartnerReceivableValidation.BodyHash("fat-1", Body(1001m)).Should().NotBe(PartnerReceivableValidation.BodyHash("fat-1", Body(1000m)));
        PartnerReceivableValidation.BodyHash("fat-1", Body(competence: "2026-12")).Should().Be(PartnerReceivableValidation.BodyHash("fat-1", Body()), "competência efetiva igual");

        var id = Guid.NewGuid();
        PartnerReceivableValidation.SlipRequestId(id, 1).Should().Be(PartnerReceivableValidation.SlipRequestId(id, 1));
        PartnerReceivableValidation.SlipRequestId(id, 2).Should().NotBe(PartnerReceivableValidation.SlipRequestId(id, 1));
    }

    [Fact]
    public void Situacao_da_cobranca_vista_pelo_aplicativo()
    {
        var open = new Receivable { Status = ReceivableStatus.Open, Amount = 100m };
        var erp = new PartnerReceivable { Collection = PartnerReceivable.CollectionErp };
        PartnerReceivableRules.CollectionOf(erp, open, BillingSlipStatus.Issued).Should().Be(("issued", (string?)null));
        PartnerReceivableRules.CollectionOf(new PartnerReceivable { Collection = PartnerReceivable.CollectionNone }, open, null).Status.Should().Be(PartnerReceivableRules.NotCollected);

        var pending = new PartnerReceivable { Collection = PartnerReceivable.CollectionErp, CollectionPending = PartnerReceivableService.PendingNoBank };
        var (status, message) = PartnerReceivableRules.CollectionOf(pending, open, null);
        status.Should().Be(PartnerReceivableRules.PendingSetup, "CA 2");
        message.Should().StartWith("Pendente de configuração");

        var reissuing = new PartnerReceivable { Collection = PartnerReceivable.CollectionErp, ReissuePending = true };
        PartnerReceivableRules.CollectionOf(reissuing, open, BillingSlipStatus.Issued).Status.Should().Be(PartnerReceivableRules.Reissuing, "CA 3");

        // Revisão de segurança (M1): reemissão recusada com o boleto antigo ainda ativo: pendência, nunca "issued"; boleto da versão atual: "issued".
        var refused = new PartnerReceivable { Collection = PartnerReceivable.CollectionErp, CollectionPending = PartnerReceivableService.PendingRefused };
        PartnerReceivableRules.CollectionOf(refused, open, BillingSlipStatus.Issued, slipOutdated: true).Status.Should().Be(PartnerReceivableRules.PendingSetup);
        PartnerReceivableRules.CollectionOf(refused, open, BillingSlipStatus.Issued, slipOutdated: false).Status.Should().Be("issued");
        var dated = new Receivable { Status = ReceivableStatus.Open, Amount = 100m, DueDate = Today };
        PartnerReceivableRules.SlipOutdated(dated, null).Should().BeFalse();
        PartnerReceivableRules.SlipOutdated(dated, new BillingSlip { Amount = 100m, ReceivableDueDate = Today }).Should().BeFalse();
        PartnerReceivableRules.SlipOutdated(dated, new BillingSlip { Amount = 80m, ReceivableDueDate = Today }).Should().BeTrue();
        PartnerReceivableRules.SlipOutdated(dated, new BillingSlip { Amount = 100m, ReceivableDueDate = Today.AddDays(-5) }).Should().BeTrue();

        var cancelled = new Receivable { Status = ReceivableStatus.Cancelled, Amount = 100m };
        PartnerReceivableRules.CollectionOf(erp, cancelled, BillingSlipStatus.Cancelled).Status.Should().Be("cancelled");
        PartnerReceivableRules.StatusCode(ReceivableStatus.PartiallyPaid).Should().Be("partially_paid");
        PartnerReceivableRules.SlipStatus(BillingSlipStatus.PaidPendingReview).Should().Be("paid");
    }

    [Fact]
    public void Titulo_ja_liquidado_confere_data_valor_igual_chave_e_forma()
    {
        var issue = Today.AddDays(-2);
        PartnerReceivableBody Paid(decimal amount = 1000m, DateOnly? paidOn = null, string? key = "bank_main", string? method = "pix") =>
            Body(1000m, issue: issue) with { Settlement = new PartnerReceivableSettlementBody(paidOn ?? Today, amount, key, method) };

        CodeOf(Paid()).Should().BeNull();
        CodeOf(Paid(method: null)).Should().BeNull("a forma é opcional");
        CodeOf(Paid(999.99m)).Should().Be(PartnerReceivableValidation.SettlementAmountMismatchCode, "INT-08b CA 2: baixa parcial fica fora");
        CodeOf(Paid(1000.01m)).Should().Be(PartnerReceivableValidation.SettlementAmountMismatchCode);
        CodeOf(Paid(paidOn: Today.AddDays(1))).Should().Be("validation", "data paga nunca no futuro");
        CodeOf(Paid(paidOn: issue.AddDays(-1))).Should().Be("validation", "data paga antes da emissão");
        CodeOf(Paid(key: "Conta Principal")).Should().Be("validation");
        CodeOf(Paid(key: null)).Should().Be("validation");
        CodeOf(Paid(method: "cheque")).Should().Be("validation");
        CodeOf(Paid(10.555m)).Should().Be("validation");

        // O hash do título sem settlement não muda (títulos da INT-08a seguem "unchanged"); com settlement, muda e depende da data paga.
        var plain = Body(1000m, issue: issue);
        PartnerReceivableValidation.BodyHash("fat-1", Paid()).Should().NotBe(PartnerReceivableValidation.BodyHash("fat-1", plain));
        PartnerReceivableValidation.BodyHash("fat-1", Paid()).Should().NotBe(PartnerReceivableValidation.BodyHash("fat-1", Paid(paidOn: Today.AddDays(-1))));
    }
}
