using System.Text.RegularExpressions;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// MKT-00l0 CA 5, 6 e 12: no <c>Finance.Application</c> e no <c>Finance.Domain</c>, a regra que depende da origem do título a receber lê a tabela
/// <c>ReceivableOriginTraits</c>. Todo <c>DocumentOrigin.&lt;valor&gt;</c> fora dela precisa estar na lista de exceções abaixo, com o motivo e a contagem exata:
/// a exceção nova reprova até entrar na lista (revisão), e a que sumiu reprova até sair.
/// </summary>
public partial class ReceivableOriginRulesTests
{
    private const string Creates = "cria o título com a sua origem";

    private const string FindsByDocument = "acha os títulos de um documento pelo par origem e id (ou pela origem do documento), não decide regra";

    private const string PayableScope = "título a pagar: as características dele ficam fora da MKT-00l0 (entram se surgir origem nova de título a pagar)";

    /// <summary>A lista de exceções (CA 6): arquivo relativo a <c>src/Modules/Finance</c>, valor, quantas vezes aparece e por quê.</summary>
    private static readonly OriginException[] Exceptions =
    [
        new("BemAqui.Finance.Application/Billing/BillingSlipProcessor.cs", DocumentOrigin.SalesOrder, 1, "VND-02a: o boleto cancelado fecha o título do pedido já cancelado pelo pedido (efeito do documento, não característica)"),
        new("BemAqui.Finance.Application/Billing/OrderChargeService.cs", DocumentOrigin.SalesOrder, 4, Creates + "; " + FindsByDocument),
        new("BemAqui.Finance.Application/CashSessionFinanceConsumer.cs", DocumentOrigin.CardSettlement, 3, "fechamento do caixa: separa e zera os recebíveis de cartão do próprio caixa (" + Creates + ")"),
        new("BemAqui.Finance.Application/CashSessionReceivables.cs", DocumentOrigin.CardSettlement, 1, Creates),
        new("BemAqui.Finance.Application/CashSessionReceivables.cs", DocumentOrigin.Sale, 3, Creates),
        new("BemAqui.Finance.Application/ChannelReceivableWriter.cs", DocumentOrigin.MarketplaceOrder, 1, "MKT-00l: " + Creates + "; " + FindsByDocument),
        new("BemAqui.Finance.Application/ChannelPayoutReads.cs", DocumentOrigin.MarketplaceOrder, 1, "MKT-00m1: a leitura do repasse só devolve os títulos contra o canal pelos ids (" + FindsByDocument + ")"),
        new("BemAqui.Finance.Application/Collection/CollectionEligibility.cs", DocumentOrigin.PartnerApp, 1, FindsByDocument),
        new("BemAqui.Finance.Application/Collection/CollectionEligibility.cs", DocumentOrigin.Subscription, 1, FindsByDocument),
        new("BemAqui.Finance.Application/ContractAmendedConsumer.cs", DocumentOrigin.Contract, 1, FindsByDocument),
        new("BemAqui.Finance.Application/ContractCancelledConsumer.cs", DocumentOrigin.Contract, 1, FindsByDocument),
        new("BemAqui.Finance.Application/ContractSignedConsumer.cs", DocumentOrigin.Contract, 2, Creates + "; " + FindsByDocument),
        new("BemAqui.Finance.Application/DreService.Cells.cs", DocumentOrigin.Opening, 1, PayableScope),
        new("BemAqui.Finance.Application/DreService.Cells.cs", DocumentOrigin.Payroll, 3, PayableScope + "; folha sem hr.view_sensitive"),
        new("BemAqui.Finance.Application/DreService.Changes.cs", DocumentOrigin.Opening, 1, PayableScope),
        new("BemAqui.Finance.Application/DreService.Changes.cs", DocumentOrigin.Payroll, 2, PayableScope + "; folha sem hr.view_sensitive"),
        new("BemAqui.Finance.Application/DreService.cs", DocumentOrigin.Opening, 1, PayableScope),
        new("BemAqui.Finance.Application/InvoiceRevenueRecognition.cs", DocumentOrigin.Contract, 1, "sinal do contrato (gatilho Assinatura): regra do documento de origem"),
        new("BemAqui.Finance.Application/MilestoneReachedConsumer.cs", DocumentOrigin.Contract, 1, FindsByDocument),
        new("BemAqui.Finance.Application/MilestoneRevertedConsumer.cs", DocumentOrigin.Contract, 1, FindsByDocument),
        new("BemAqui.Finance.Application/OpeningService.Batches.cs", DocumentOrigin.Opening, 2, Creates),
        new("BemAqui.Finance.Application/OpeningService.cs", DocumentOrigin.Opening, 2, "a conferência da implantação lista os títulos da própria implantação (" + FindsByDocument + ")"),
        new("BemAqui.Finance.Application/PartnerReceivables/PartnerReceivableNotices.cs", DocumentOrigin.PartnerApp, 2, FindsByDocument),
        new("BemAqui.Finance.Application/PartnerReceivables/PartnerReceivableService.cs", DocumentOrigin.PartnerApp, 1, Creates),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.GoodsReceipt, 1, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.IncomingInvoice, 1, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.Installer, 2, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.Maintenance, 1, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.Manual, 2, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.Opening, 2, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.Payroll, 1, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.PayrollForecast, 1, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.Purchase, 1, PayableScope),
        new("BemAqui.Finance.Application/PayableService.Commands.cs", DocumentOrigin.Recurring, 2, PayableScope),
        new("BemAqui.Finance.Application/PayablesContract.cs", DocumentOrigin.Installer, 2, PayableScope),
        new("BemAqui.Finance.Application/PaymentOrderService.Payee.cs", DocumentOrigin.Payroll, 1, PayableScope),
        new("BemAqui.Finance.Application/PaymentOrderService.cs", DocumentOrigin.Installer, 1, PayableScope),
        new("BemAqui.Finance.Application/ProjectPayableCostsContract.cs", DocumentOrigin.GoodsReceipt, 3, PayableScope),
        new("BemAqui.Finance.Application/ProjectPayableCostsContract.cs", DocumentOrigin.Opening, 6, PayableScope),
        new("BemAqui.Finance.Application/ProjectPayableCostsContract.cs", DocumentOrigin.Purchase, 3, PayableScope),
        new("BemAqui.Finance.Application/ReceivableService.Commands.cs", DocumentOrigin.Manual, 1, Creates),
        new("BemAqui.Finance.Application/ReceivableService.cs", DocumentOrigin.PartnerApp, 1, "INT-18 CA 27: acha as operações pendentes dos títulos do aplicativo (" + FindsByDocument + ")"),
        new("BemAqui.Finance.Application/ReceivablesContract.cs", DocumentOrigin.Contract, 2, FindsByDocument),
        new("BemAqui.Finance.Application/RecurringExpenseService.cs", DocumentOrigin.Recurring, 1, Creates),
        new("BemAqui.Finance.Application/SaleReceivablesConsumer.cs", DocumentOrigin.CardSettlement, 1, Creates),
        new("BemAqui.Finance.Application/SaleReceivablesConsumer.cs", DocumentOrigin.Sale, 1, Creates),
        new("BemAqui.Finance.Application/Subscriptions/SubscriptionChargesService.cs", DocumentOrigin.Subscription, 1, Creates),
        new("BemAqui.Finance.Application/Subscriptions/SubscriptionInvoiceService.cs", DocumentOrigin.Subscription, 1, Creates),
        new("BemAqui.Finance.Application/Subscriptions/SubscriptionMigrationLedger.cs", DocumentOrigin.Contract, 1, "REC-01d: a migração do contrato para a assinatura olha os títulos do próprio contrato (regra da migração)"),
        new("BemAqui.Finance.Application/Subscriptions/SubscriptionMigrationLedger.cs", DocumentOrigin.Manual, 2, "REC-01d: a migração do contrato para a assinatura olha os títulos do próprio contrato (regra da migração)"),
        new("BemAqui.Finance.Application/Subscriptions/SubscriptionMigrationLedger.cs", DocumentOrigin.Opening, 2, "REC-01d: a migração do contrato para a assinatura olha os títulos do próprio contrato (regra da migração)"),
        new("BemAqui.Finance.Application/TitleRevenueRecognition.cs", DocumentOrigin.Contract, 3, "sinal do contrato (gatilho Assinatura) e próxima parcela: regra do documento de origem"),
        new("BemAqui.Finance.Application/TitleRevenueRecognition.cs", DocumentOrigin.Subscription, 1, "a mensalidade entra no mês da competência: " + FindsByDocument),
        new("BemAqui.Finance.Domain/Dre.cs", DocumentOrigin.Contract, 1, "sinal do contrato (gatilho Assinatura): regra do documento de origem"),
        new("BemAqui.Finance.Domain/Dre.cs", DocumentOrigin.Opening, 1, PayableScope),
        new("BemAqui.Finance.Domain/Payable.cs", DocumentOrigin.Manual, 1, "valor inicial da propriedade (" + Creates + ")"),
        new("BemAqui.Finance.Domain/Receivable.cs", DocumentOrigin.Manual, 1, "valor inicial da propriedade (" + Creates + ")"),
    ];

    private static readonly string FinanceRoot = Path.Combine(Solution.RootDirectory, "src", "Modules", "Finance");

    private static readonly string TraitsFile = "BemAqui.Finance.Domain/ReceivableOriginTraits.cs";

    [GeneratedRegex(@"DocumentOrigin\.([A-Z][A-Za-z]*)")]
    private static partial Regex OriginValue();

    private static IEnumerable<string> SourceFiles(params string[] projects)
    {
        var sep = Path.DirectorySeparatorChar;
        return projects.SelectMany(p => Directory.GetFiles(Path.Combine(FinanceRoot, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal) && !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal));
    }

    private static string Relative(string file) => Path.GetRelativePath(FinanceRoot, file).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>Contagem de <c>DocumentOrigin.&lt;valor&gt;</c> por arquivo e valor, sem as linhas de comentário (inclusive a documentação XML).</summary>
    private static Dictionary<(string File, string Value), int> Occurrences()
    {
        var names = Enum.GetNames<DocumentOrigin>().ToHashSet(StringComparer.Ordinal);
        var found = new Dictionary<(string, string), int>();
        foreach (var file in SourceFiles("BemAqui.Finance.Application", "BemAqui.Finance.Domain"))
        {
            var relative = Relative(file);
            if (relative == TraitsFile)
            {
                continue;
            }

            foreach (var line in File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)))
            {
                foreach (Match m in OriginValue().Matches(line))
                {
                    if (names.Contains(m.Groups[1].Value))
                    {
                        var key = (relative, m.Groups[1].Value);
                        found[key] = found.GetValueOrDefault(key) + 1;
                    }
                }
            }
        }

        return found;
    }

    [Fact]
    public void Regra_por_origem_le_a_tabela_e_o_resto_esta_na_lista_de_excecoes()
    {
        var found = Occurrences();
        var listed = Exceptions.ToDictionary(e => (e.File, e.Value.ToString()), e => e.Count);
        var news = found.Where(f => f.Value > listed.GetValueOrDefault(f.Key))
            .Select(f => $"{f.Key.File}: DocumentOrigin.{f.Key.Value} aparece {f.Value} vez(es), a lista aceita {listed.GetValueOrDefault(f.Key)}")
            .ToList();
        news.Should().BeEmpty("a regra que depende da origem lê ReceivableOriginTraits; o uso que não é característica entra na lista de exceções, com o motivo (MKT-00l0 CA 5 e 6)");
        var stale = listed.Where(l => found.GetValueOrDefault(l.Key) < l.Value)
            .Select(l => $"{l.Key.File}: DocumentOrigin.{l.Key.Item2} listado {l.Value} vez(es), encontrado {found.GetValueOrDefault(l.Key)}")
            .ToList();
        stale.Should().BeEmpty("a lista de exceções acompanha o código: reduza a contagem ou tire a linha");
    }

    [Fact]
    public void Lista_de_excecoes_tem_motivo_e_nao_repete_linha()
    {
        Exceptions.Should().OnlyContain(e => e.Reason.Length >= 10 && e.Count > 0);
        Exceptions.Select(e => (e.File, e.Value)).Should().OnlyHaveUniqueItems();
        Exceptions.Should().NotContain(e => e.File == TraitsFile);
    }

    [Fact]
    public void Financeiro_nao_cita_o_modulo_de_canais()
    {
        var cites = SourceFiles("BemAqui.Finance.Application", "BemAqui.Finance.Domain", "BemAqui.Finance.Contracts", "BemAqui.Finance.Infrastructure", "BemAqui.Finance.Endpoints")
            .Where(f => File.ReadAllText(f).Contains("BemAqui.Marketplaces", StringComparison.Ordinal))
            .Select(Relative)
            .ToList();
        cites.Should().BeEmpty("MKT-00l0 CA 12: a tabela de características é do Financeiro; a origem do canal entra na MKT-00l");
    }

    private sealed record OriginException(string File, DocumentOrigin Value, int Count, string Reason);
}
