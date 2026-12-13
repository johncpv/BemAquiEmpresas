using System.Text.RegularExpressions;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// MKT-00m2 CA 5 e plano de testes: a baixa e a despesa do repasse só acontecem numa confirmação feita por pessoa. Nenhum job, consumidor de evento, executor da fila
/// nem manipulador referencia <c>IChannelExpenses</c>, <c>IChannelSettlements</c> ou o serviço de confirmação do repasse (o contrato também recusa em tempo de execução).
/// </summary>
public partial class ChannelPayoutConfirmRulesTests
{
    [GeneratedRegex(@"\b(IChannelExpenses|IChannelSettlements|ChannelExpenseService|ChannelPayoutConfirmation|SettleChannelAsync)\b")]
    private static partial Regex Forbidden();

    [GeneratedRegex(@"(Job|Jobs|Consumer|Executor|Handler|Runner|Worker)\.cs$")]
    private static partial Regex Background();

    internal static IReadOnlyList<string> Violations(IEnumerable<(string File, string Source)> sources) =>
        sources.Where(s => Background().IsMatch(s.File) && Forbidden().IsMatch(s.Source)).Select(s => s.File).ToList();

    [Fact]
    public void Nenhum_job_nem_consumidor_lanca_despesa_ou_baixa_do_repasse()
    {
        var src = Path.Combine(Solution.RootDirectory, "src");
        var sources = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Solution.RootDirectory, f).Replace('\\', '/'), File.ReadAllText(f)));
        Violations(sources).Should().BeEmpty("a despesa e a baixa do repasse só nascem da confirmação de uma pessoa (MKT-00m2 CA 5)");
    }

    [Fact]
    public void Regra_acusa_job_e_consumidor_que_usam_o_contrato()
    {
        Violations(
        [
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Application/Payouts/PayoutConfirmJob.cs", "class J(IChannelSettlements s) {}"),
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Application/Payouts/PayoutImportedConsumer.cs", "class C(IChannelExpenses e) {}"),
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Application/Payouts/ChannelPayoutConfirmation.cs", "class S(IChannelSettlements s) {}"),
        ]).Should().HaveCount(2);
    }
}
