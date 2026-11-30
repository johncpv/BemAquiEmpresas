using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// FIN-10b, unidade: quem importou o OFX confirma a conciliação dele só com o modo ligado, <c>finance.approve</c> e o par exato e único,
/// 1×1, até o valor máximo, e a saída só com origem autorizada (CA 4 a 7).
/// </summary>
public class SelfConfirmRulesTests
{
    private const decimal Cap = 1000m;

    private static SelfConfirmPair Pair(decimal amount = 500m, int lines = 1, int transactions = 1, bool high = true, bool unique = true, bool origin = true, bool mine = false, bool undone = false) =>
        new(lines, transactions, amount, high, unique, origin, mine, undone);

    [Theory]
    // modo, é do Proprietário, aprova, pode
    [InlineData(SelfApprovalMode.Never, true, true, false)]
    [InlineData(SelfApprovalMode.OwnerOnly, true, true, true)]
    [InlineData(SelfApprovalMode.OwnerOnly, true, false, false)] // Proprietário sem finance.approve
    [InlineData(SelfApprovalMode.OwnerOnly, false, true, false)]
    [InlineData(SelfApprovalMode.AnyApprover, false, true, true)]
    [InlineData(SelfApprovalMode.AnyApprover, false, false, false)]
    [InlineData((SelfApprovalMode)7, true, true, false)] // fora da faixa: falha fechada
    public void Modo_Proprietario_e_aprovacao(SelfApprovalMode mode, bool owner, bool approve, bool allowed) =>
        (SelfConfirmRules.Refusal(mode, owner, approve, Cap, Pair()) is null).Should().Be(allowed);

    [Fact]
    public void Nunca_mantem_a_mensagem_da_segregacao() =>
        SelfConfirmRules.Refusal(SelfApprovalMode.Never, true, true, Cap, Pair()).Should().Be(ReconciliationService.SegregationMessage);

    [Fact]
    public void Caminhos_que_criam_lancamento_ou_baixa_nunca_passam() =>
        SelfConfirmRules.Refusal(SelfApprovalMode.AnyApprover, true, true, Cap, null).Should().Be(SelfConfirmRules.CreateMessage);

    [Fact]
    public void Limites_do_par()
    {
        var refuse = (SelfConfirmPair p) => SelfConfirmRules.Refusal(SelfApprovalMode.AnyApprover, false, true, Cap, p);
        refuse(Pair(lines: 2)).Should().Be(SelfConfirmRules.OnePairMessage);
        refuse(Pair(transactions: 2)).Should().Be(SelfConfirmRules.OnePairMessage);
        refuse(Pair(amount: 1000.01m)).Should().StartWith("Acima de");
        refuse(Pair(amount: 1000m)).Should().BeNull("o valor máximo é inclusivo");
        refuse(Pair(high: false)).Should().Be(SelfConfirmRules.ExactMessage);
        refuse(Pair(unique: false)).Should().Be(SelfConfirmRules.ExactMessage);
        refuse(Pair(amount: -200m, origin: false)).Should().Be(SelfConfirmRules.OutflowMessage);
        refuse(Pair(amount: 200m, origin: false)).Should().Be(SelfConfirmRules.InflowMessage, "a entrada também exige origem conhecida (M2)");
        refuse(Pair(amount: -200m, origin: true)).Should().BeNull();
        refuse(Pair(amount: -1000.01m, origin: true)).Should().StartWith("Acima de", "o máximo vale para saída também");
    }

    [Fact]
    public void Saida_so_com_OP_lancamento_sem_OP_ou_transferencia()
    {
        static FinancialTransaction Tx(Guid? payable = null, Guid? entry = null, Guid? transfer = null, Guid? reverses = null, Guid? receivable = null) =>
            new() { Amount = -10m, PayableId = payable, BankEntryId = entry, TransferId = transfer, ReversesTransactionId = reverses, ReceivableId = receivable };

        SelfConfirmRules.OriginAllowed(Tx(payable: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OriginAllowed(Tx(entry: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OriginAllowed(Tx(transfer: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OriginAllowed(Tx()).Should().BeFalse();
        SelfConfirmRules.OriginAllowed(Tx(receivable: Guid.NewGuid())).Should().BeFalse("saída com título a receber não é origem de saída");
        SelfConfirmRules.OriginAllowed(Tx(payable: Guid.NewGuid(), reverses: Guid.NewGuid())).Should().BeFalse("estorno nunca");
    }

    [Fact]
    public void Entrada_so_com_titulo_boleto_ou_liquidacao_e_nunca_estorno()
    {
        static FinancialTransaction Tx(Guid? receivable = null, Guid? slip = null, Guid? settlement = null, Guid? reverses = null, Guid? entry = null) =>
            new() { Amount = 10m, ReceivableId = receivable, BillingSlipId = slip, SettlementId = settlement, ReversesTransactionId = reverses, BankEntryId = entry };

        SelfConfirmRules.OriginAllowed(Tx(receivable: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OriginAllowed(Tx(slip: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OriginAllowed(Tx(settlement: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OriginAllowed(Tx()).Should().BeFalse("entrada sem origem (M2)");
        SelfConfirmRules.OriginAllowed(Tx(entry: Guid.NewGuid())).Should().BeFalse("lançamento sem OP de entrada não é título, boleto nem liquidação");
        SelfConfirmRules.OriginAllowed(Tx(receivable: Guid.NewGuid(), reverses: Guid.NewGuid())).Should().BeFalse("estorno nunca (M2)");
    }

    [Fact]
    public void Segunda_pessoa_e_linha_ja_desfeita_recusam_com_motivo()
    {
        var refuse = (SelfConfirmPair p) => SelfConfirmRules.Refusal(SelfApprovalMode.OwnerOnly, true, true, Cap, p);
        refuse(Pair(mine: true)).Should().Be(SelfConfirmRules.SecondPersonMessage, "quem lançou, baixou ou pagou não confirma (A1)");
        refuse(Pair(undone: true)).Should().Be(SelfConfirmRules.UndoneMessage, "depois de desfeita, só outra pessoa (M1)");
        refuse(Pair()).Should().BeNull();
    }

    [Fact]
    public void Teto_do_dia_soma_o_ja_confirmado_e_o_par()
    {
        SelfConfirmRules.DailyRefusal(4000m, 1000m, 5000m).Should().BeNull("o teto do dia é inclusivo");
        SelfConfirmRules.DailyRefusal(4000m, -1000.01m, 5000m).Should().StartWith("Hoje você já confirmou R$", "a saída conta pelo valor absoluto");
        SelfConfirmRules.DailyRefusal(0m, 10m, 0m).Should().NotBeNull("teto zero desliga na prática");
        (SelfConfirmRules.MaxCap, SelfConfirmRules.MaxDailyCap).Should().Be((10_000m, 50_000m));
    }
}
