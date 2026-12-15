using BemAqui.Finance.Application.Documents;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// MKT-00l0, unidade: a tabela <see cref="ReceivableOriginTraits"/> responde, para cada origem e cada característica, o mesmo que o código de antes (CA 1); o
/// rótulo do PDF é o de antes, letra por letra (CA 3); toda origem tem linha, sem padrão (CA 4 e 7); todo nome cabe na coluna (CA 8).
/// </summary>
public class ReceivableOriginTraitsUnitTests
{
    /// <summary>O código de antes da MKT-00l0, copiado das listas espalhadas (Contexto da história, linhas 1 a 13, mais a origem PartnerApp da INT-08a).</summary>
    private static class Before
    {
        // 1 e 2. Receivable.IsFromSales e SaleReceivableWriter: Origin is Sale or CardSettlement.
        public static bool SalesWriter(DocumentOrigin o) => o is DocumentOrigin.Sale or DocumentOrigin.CardSettlement;

        // 3. TitleRevenueRecognition.Included: fora Opening, Sale, CardSettlement, SalesOrder, Subscription e PartnerApp.
        public static bool RevenueByTitle(DocumentOrigin o) => o != DocumentOrigin.Opening && o != DocumentOrigin.Sale && o != DocumentOrigin.CardSettlement
            && o != DocumentOrigin.SalesOrder && o != DocumentOrigin.Subscription && o != DocumentOrigin.PartnerApp;

        // 4. DreRules.IncludesReceivable e DreService.Changes: fora Opening.
        public static bool InDre(DocumentOrigin o) => o != DocumentOrigin.Opening;

        // 5. CollectionRules.OriginCovered e CollectionPlanner: Manual, Contract, Subscription e PartnerApp.
        public static bool Collects(DocumentOrigin o) => o is DocumentOrigin.Manual or DocumentOrigin.Contract or DocumentOrigin.Subscription or DocumentOrigin.PartnerApp;

        // 6. AgingService (atraso, por projeto, aviso de vencidos): fora CardSettlement.
        public static bool CountsAsOverdue(DocumentOrigin o) => o != DocumentOrigin.CardSettlement;

        // 7. ReceivableService.CancelAsync: IsFromSales → receivable_from_sales; SalesOrder → receivable_from_sales_order; Contract só com o contrato cancelado.
        public static (ManualCancelRule Rule, string? Code) Cancel(DocumentOrigin o)
        {
            if (SalesWriter(o))
            {
                return (ManualCancelRule.Refused, "receivable_from_sales");
            }

            if (o == DocumentOrigin.SalesOrder)
            {
                return (ManualCancelRule.Refused, "receivable_from_sales_order");
            }

            return o == DocumentOrigin.Contract ? (ManualCancelRule.WhenSourceCancelled, null) : (ManualCancelRule.Allowed, null);
        }

        // 8. ReceivableService.UpdateAsync: PartnerApp só a descrição; Contract não muda o valor.
        public static ManualEditRule Edit(DocumentOrigin o) =>
            o == DocumentOrigin.PartnerApp ? ManualEditRule.ByPartnerApp : o == DocumentOrigin.Contract ? ManualEditRule.AmountByContract : ManualEditRule.Free;

        // 8a. ReceivableService.ChangeDueDateAsync: PartnerApp recusado.
        public static bool DueDateChange(DocumentOrigin o) => o != DocumentOrigin.PartnerApp;

        // 9. ReceivableService.Filter: "vendas" = Sale, CardSettlement, SalesOrder; "cartoes" = CardSettlement; visão padrão sem CardSettlement.
        public static bool SalesFilter(DocumentOrigin o) => o == DocumentOrigin.Sale || o == DocumentOrigin.CardSettlement || o == DocumentOrigin.SalesOrder;

        public static bool CardsFilter(DocumentOrigin o) => o == DocumentOrigin.CardSettlement;

        public static bool DefaultView(DocumentOrigin o) => o != DocumentOrigin.CardSettlement;

        // 10. ReconciliationService.Cards: só CardSettlement.
        public static bool DepositSettlesMany(DocumentOrigin o) => o == DocumentOrigin.CardSettlement;

        // 11. PaymentStatsService: fora Opening.
        public static bool InPunctuality(DocumentOrigin o) => o != DocumentOrigin.Opening;

        // 12. TitlePdf.OriginLabel.
        public static string Label(DocumentOrigin o) => o switch
        {
            DocumentOrigin.Manual => "Manual",
            DocumentOrigin.Opening => "Implantação",
            DocumentOrigin.Contract => "Contrato",
            DocumentOrigin.Recurring => "Recorrente",
            DocumentOrigin.Installer => "Instalação",
            DocumentOrigin.Purchase => "Pedido de compra",
            DocumentOrigin.Payroll => "Folha",
            DocumentOrigin.Maintenance => "Manutenção",
            DocumentOrigin.GoodsReceipt => "Recebimento de compra",
            DocumentOrigin.PayrollForecast => "Folha prevista",
            DocumentOrigin.IncomingInvoice => "Nota de entrada",
            DocumentOrigin.Subscription => "Assinatura",
            DocumentOrigin.PartnerApp => "Aplicativo",
            var other => other.ToString(),
        };

        // 13. FinanceExports.ReceivableRow ("É de implantação?") e o cancelamento sem limite com a implantação aberta: Opening.
        public static bool OpeningBalance(DocumentOrigin o) => o == DocumentOrigin.Opening;
    }

    /// <summary>As origens anteriores à MKT-00l (equivalência com o código de antes); a linha do pedido do canal tem o teste próprio.</summary>
    public static TheoryData<DocumentOrigin> Origins() => new(Enum.GetValues<DocumentOrigin>().Where(o => o != DocumentOrigin.MarketplaceOrder));

    /// <summary>
    /// MKT-00l CA 15: a linha do pedido do canal. Fora da régua, do atraso, do aviso de vencidos e da pontualidade (o canal não é cliente inadimplente); a receita
    /// entra pela venda, não pelo título; cancelar e editar valor ou vencimento à mão: <c>receivable_from_channel</c>; em "Vendas" e fora da visão padrão.
    /// </summary>
    [Fact]
    public void Linha_do_pedido_do_canal()
    {
        var row = ReceivableOriginTraits.For(DocumentOrigin.MarketplaceOrder);
        (row.Collects, row.CountsAsOverdue, row.RevenueByTitle, row.InDre, row.InPunctuality).Should().Be((false, false, false, false, false), "a receita do pedido entra só pela venda (revisão B3)");
        (row.ManualCancel.Rule, row.ManualCancel.Code, row.ManualCancel.Message).Should()
            .Be((ManualCancelRule.Refused, "receivable_from_channel", "Este título vem de um pedido do canal: ele muda pelo pedido."));
        (row.ManualEdit, row.ManualDueDateChange, row.SalesWriter, row.DepositSettlesMany, row.OpeningBalance).Should()
            .Be((ManualEditRule.ByChannel, false, false, false, false));
        row.ListFilters.Should().Be(new OriginListFilters(Sales: true, Cards: false, OutOfDefaultView: true));
        row.Label.Should().Be("Pedido do canal");
        TitlePdf.OriginLabel(DocumentOrigin.MarketplaceOrder).Should().Be("Pedido do canal");
        DreRules.IncludesReceivable(BemAqui.Finance.Contracts.ReceivableStatus.Open, DocumentOrigin.MarketplaceOrder).Should().BeFalse();
        CollectionRules.OriginCovered(DocumentOrigin.MarketplaceOrder).Should().BeFalse();
    }

    private static ReceivableOriginTrait Row(DocumentOrigin o) => ReceivableOriginTraits.For(o);

    [Theory]
    [MemberData(nameof(Origins))]
    public void Gravador_de_venda_como_antes(DocumentOrigin o) => Row(o).SalesWriter.Should().Be(Before.SalesWriter(o));

    [Theory]
    [MemberData(nameof(Origins))]
    public void Receita_pelo_titulo_como_antes(DocumentOrigin o) => Row(o).RevenueByTitle.Should().Be(Before.RevenueByTitle(o));

    [Theory]
    [MemberData(nameof(Origins))]
    public void Dre_como_antes(DocumentOrigin o)
    {
        Row(o).InDre.Should().Be(Before.InDre(o));
        DreRules.IncludesReceivable(BemAqui.Finance.Contracts.ReceivableStatus.Open, o).Should().Be(Before.InDre(o));
    }

    [Theory]
    [MemberData(nameof(Origins))]
    public void Regua_como_antes(DocumentOrigin o)
    {
        Row(o).Collects.Should().Be(Before.Collects(o));
        CollectionRules.OriginCovered(o).Should().Be(Before.Collects(o));
    }

    [Theory]
    [MemberData(nameof(Origins))]
    public void Atraso_como_antes(DocumentOrigin o) => Row(o).CountsAsOverdue.Should().Be(Before.CountsAsOverdue(o));

    [Theory]
    [MemberData(nameof(Origins))]
    public void Cancelar_a_mao_como_antes(DocumentOrigin o)
    {
        var (rule, code) = Before.Cancel(o);
        Row(o).ManualCancel.Rule.Should().Be(rule);
        Row(o).ManualCancel.Code.Should().Be(code);
    }

    [Theory]
    [MemberData(nameof(Origins))]
    public void Editar_a_mao_como_antes(DocumentOrigin o)
    {
        Row(o).ManualEdit.Should().Be(Before.Edit(o));
        Row(o).ManualDueDateChange.Should().Be(Before.DueDateChange(o));
    }

    [Theory]
    [MemberData(nameof(Origins))]
    public void Filtro_origem_como_antes(DocumentOrigin o)
    {
        Row(o).ListFilters.Sales.Should().Be(Before.SalesFilter(o));
        Row(o).ListFilters.Cards.Should().Be(Before.CardsFilter(o));
        (!Row(o).ListFilters.OutOfDefaultView).Should().Be(Before.DefaultView(o));
    }

    [Theory]
    [MemberData(nameof(Origins))]
    public void Deposito_baixa_varios_como_antes(DocumentOrigin o) => Row(o).DepositSettlesMany.Should().Be(Before.DepositSettlesMany(o));

    [Theory]
    [MemberData(nameof(Origins))]
    public void Pontualidade_como_antes(DocumentOrigin o) => Row(o).InPunctuality.Should().Be(Before.InPunctuality(o));

    [Theory]
    [MemberData(nameof(Origins))]
    public void Rotulo_do_pdf_como_antes(DocumentOrigin o)
    {
        Row(o).Label.Should().Be(Before.Label(o));
        TitlePdf.OriginLabel(o).Should().Be(Before.Label(o));
    }

    [Theory]
    [MemberData(nameof(Origins))]
    public void Implantacao_como_antes(DocumentOrigin o) => Row(o).OpeningBalance.Should().Be(Before.OpeningBalance(o));

    [Fact]
    public void Rotulo_de_venda_cartao_e_pedido_continua_o_nome_do_enum()
    {
        // CA 3: comportamento preservado (a correção do rótulo está em Pontos em aberto da história).
        TitlePdf.OriginLabel(DocumentOrigin.Sale).Should().Be("Sale");
        TitlePdf.OriginLabel(DocumentOrigin.CardSettlement).Should().Be("CardSettlement");
        TitlePdf.OriginLabel(DocumentOrigin.SalesOrder).Should().Be("SalesOrder");
    }

    [Fact]
    public void Toda_origem_tem_uma_linha_e_so_uma()
    {
        ReceivableOriginTraits.Gaps(Enum.GetNames<DocumentOrigin>()).Should().BeEmpty();
        ReceivableOriginTraits.All.Select(t => t.Origin).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(Enum.GetValues<DocumentOrigin>());
    }

    [Fact]
    public void Toda_linha_responde_a_todas_as_caracteristicas()
    {
        foreach (var row in ReceivableOriginTraits.All)
        {
            row.Label.Should().NotBeNullOrWhiteSpace(row.Origin.ToString());
            row.ManualCancel.Should().NotBeNull();
            row.ListFilters.Should().NotBeNull();
            Enum.IsDefined(row.ManualEdit).Should().BeTrue();
            if (row.ManualCancel.Rule == ManualCancelRule.Refused)
            {
                row.ManualCancel.Code.Should().NotBeNullOrWhiteSpace(row.Origin.ToString());
                row.ManualCancel.Message.Should().NotBeNullOrWhiteSpace(row.Origin.ToString());
            }
            else
            {
                row.ManualCancel.Code.Should().BeNull();
            }

            if (row.ListFilters.Cards || row.ListFilters.OutOfDefaultView)
            {
                row.ListFilters.Sales.Should().BeTrue("o que sai da visão padrão aparece em \"Vendas\" (CX-03)");
            }
        }
    }

    /// <summary>CA 7: enum de teste com um valor a mais, como seria acrescentar a origem sem preencher a linha.</summary>
    private enum OriginsWithNewValue
    {
        Manual,
        Contract,
        Novo,
    }

    [Fact]
    public void Origem_nova_sem_linha_reprova_com_a_mensagem()
    {
        ReceivableOriginTraits.Gaps(Enum.GetNames<OriginsWithNewValue>())
            .Should().Equal("A origem Novo não tem características: preencha a linha em `ReceivableOriginTraits`");
        var missing = () => ReceivableOriginTraits.For((DocumentOrigin)999);
        missing.Should().Throw<InvalidOperationException>().WithMessage("A origem 999 não tem características*");
    }

    [Fact]
    public void Todo_nome_de_origem_cabe_na_coluna()
    {
        ReceivableOriginTraits.OriginColumnLength.Should().Be(32);
        Enum.GetNames<DocumentOrigin>().Should().OnlyContain(n => n.Length <= ReceivableOriginTraits.OriginColumnLength);
    }

    [Fact]
    public void Mensagens_de_recusa_sao_as_de_antes()
    {
        Row(DocumentOrigin.Sale).ManualCancel.Message.Should().Be("Este recebível vem das vendas: para tirá-lo, cancele a venda.");
        Row(DocumentOrigin.CardSettlement).ManualCancel.Message.Should().Be("Este recebível vem das vendas: para tirá-lo, cancele a venda.");
        Row(DocumentOrigin.SalesOrder).ManualCancel.Message.Should().Be("Este título é a cobrança de um pedido de venda: cancele pelo pedido.");
    }
}
