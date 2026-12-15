using System.Text.RegularExpressions;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// ADR 0063 §4 (revisão de segurança do #483, B7): o "2FA de novo" passa sempre pela política única. Ninguém lê a prova do token fora do filtro
/// (<c>HasRecentProof</c> só dentro do <c>RecentTwoFactorEndpoints</c>) e ninguém registra um <c>IStepUpTwoFactor</c> que não seja o da política
/// (<c>PolicyStepUpTwoFactor</c>) ou o de falha fechada (<c>DenyStepUpTwoFactor</c>).
/// </summary>
public partial class TwoFactorPolicyRulesTests
{
    private static readonly string[] AllowedStepUps = ["PolicyStepUpTwoFactor", "DenyStepUpTwoFactor"];

    [Fact]
    public void Prova_recente_do_token_so_e_lida_pelo_filtro_da_politica()
    {
        Sources()
            .Where(s => s.Source.Contains("HasRecentProof(", StringComparison.Ordinal) && !s.File.EndsWith("RecentTwoFactorEndpoints.cs", StringComparison.Ordinal))
            .Select(s => s.File)
            .Should().BeEmpty("a prova recente só vale pelo RecentTwoFactorEndpoints.IsSatisfied, que aplica a política");
    }

    [Fact]
    public void Todo_registro_de_IStepUpTwoFactor_e_da_politica_ou_de_falha_fechada()
    {
        var registrations = Sources()
            .SelectMany(s =>
            {
                // A linha do registro e a seguinte: a fábrica costuma quebrar a linha logo depois do tipo.
                var lines = s.Source.Split('\n');
                return lines.Select((line, i) => (s.File, Line: i + 1, Text: line + (i + 1 < lines.Length ? lines[i + 1] : string.Empty)));
            })
            .Where(l => Registration().IsMatch(l.Text))
            .ToList();

        registrations.Should().NotBeEmpty();
        registrations.Where(l => !AllowedStepUps.Any(a => l.Text.Contains(a, StringComparison.Ordinal)))
            .Select(l => $"{l.File}:{l.Line}")
            .Should().BeEmpty("o IStepUpTwoFactor do processo é o da política (PolicyStepUpTwoFactor) ou o que recusa tudo");
    }

    [GeneratedRegex(@"Add\w*<[\w.]*IStepUpTwoFactor\b")]
    private static partial Regex Registration();

    private static IEnumerable<(string File, string Source)> Sources()
    {
        var src = Path.Combine(Solution.RootDirectory, "src");
        return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(src, f).Replace('\\', '/'), File.ReadAllText(f)));
    }
}
