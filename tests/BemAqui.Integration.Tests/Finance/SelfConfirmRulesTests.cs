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

    private static SelfConfirmPair Pair(decimal amount = 500m, int lines = 1, int transactions = 1, bool high = true, bool unique = true, bool origin = false) =>
        new(lines, transactions, amount, high, unique, origin);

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
        refuse(Pair(amount: -200m)).Should().Be(SelfConfirmRules.OutflowMessage);
        refuse(Pair(amount: -200m, origin: true)).Should().BeNull();
        refuse(Pair(amount: -1000.01m, origin: true)).Should().StartWith("Acima de", "o máximo vale para saída também");
    }

    [Fact]
    public void Saida_so_com_OP_lancamento_sem_OP_ou_transferencia()
    {
        static FinancialTransaction Tx(Guid? payable = null, Guid? entry = null, Guid? transfer = null, Guid? reverses = null) =>
            new() { Amount = -10m, PayableId = payable, BankEntryId = entry, TransferId = transfer, ReversesTransactionId = reverses };

        SelfConfirmRules.OutflowOriginAllowed(Tx(payable: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OutflowOriginAllowed(Tx(entry: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OutflowOriginAllowed(Tx(transfer: Guid.NewGuid())).Should().BeTrue();
        SelfConfirmRules.OutflowOriginAllowed(Tx()).Should().BeFalse();
        SelfConfirmRules.OutflowOriginAllowed(Tx(payable: Guid.NewGuid(), reverses: Guid.NewGuid())).Should().BeFalse("estorno nunca");
    }
}
