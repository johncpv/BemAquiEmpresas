using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Sandbox;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// INT-12a CA 17 e 22: toda saída de rede de <c>src/</c> está numa lista do <see cref="SandboxEffects"/> (barrada, com limite, de plataforma ou isenta), e a
/// situação do aplicativo só é comparada na fonte única (<c>PartnerAppRules.AcceptedStatuses</c>) ou no módulo Platform.
/// </summary>
public partial class SandboxEgressRulesTests
{
    [GeneratedRegex(@"AddHttpClient\(\s*([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")]
    private static partial Regex NamedClient();

    [GeneratedRegex(@"AddHttpClient\(\s*""([^""]+)""")]
    private static partial Regex LiteralClient();

    [GeneratedRegex(@"AddHttpClient<([A-Za-z0-9_]+)>")]
    private static partial Regex TypedClient();

    [GeneratedRegex(@"new\s+(SocketsHttpHandler|HttpClientHandler|HttpMessageInvoker|HttpClient|SmtpClient|MySqlConnection|TcpClient|Socket)\s*[({]")]
    private static partial Regex RawEgress();

    [GeneratedRegex(@"(class|record)\s+([A-Za-z0-9_]+)")]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@"(==|!=)\s*AppStatus\.Homologated\b|\bAppStatus\.Homologated\s*(==|!=)|\bis\s+(not\s+)?AppStatus\.Homologated\b|\bcase\s+AppStatus\.Homologated\b|(?<![A-Za-z])AppStatus\.Homologated\s*=>")]
    private static partial Regex StatusComparison();

    private static IEnumerable<(string Path, string Text)> Sources() =>
        Directory.EnumerateDirectories(Path.Combine(Solution.RootDirectory, "src")).Where(d => Path.GetFileName(d) != "Web") // o front (e o node_modules) fica fora
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "Web" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Solution.RootDirectory, f).Replace('\\', '/'), File.ReadAllText(f)));

    [Fact]
    public void Todo_cliente_HTTP_registrado_esta_numa_lista_do_ambiente_de_teste()
    {
        var sources = Sources().ToList();
        var problems = new List<string>();
        foreach (var (path, text) in sources)
        {
            foreach (Match match in NamedClient().Matches(text))
            {
                var name = ConstantValue(sources, match.Groups[1].Value, match.Groups[2].Value);
                if (name is null || !SandboxEffects.HttpClients.ContainsKey(name))
                {
                    problems.Add(path + ": AddHttpClient(" + match.Groups[1].Value + "." + match.Groups[2].Value + " = " + (name ?? "?") + ") fora do SandboxEffects.HttpClients");
                }
            }

            problems.AddRange(LiteralClient().Matches(text).Select(m => m.Groups[1].Value).Where(n => !SandboxEffects.HttpClients.ContainsKey(n))
                .Select(n => path + ": AddHttpClient(\"" + n + "\") fora do SandboxEffects.HttpClients"));
            problems.AddRange(TypedClient().Matches(text).Select(m => m.Groups[1].Value).Where(n => !SandboxEffects.HttpClients.ContainsKey(n))
                .Select(n => path + ": AddHttpClient<" + n + "> fora do SandboxEffects.HttpClients"));
        }

        problems.Should().BeEmpty("saída nova precisa de decisão do ambiente de teste (barrada, com limite, plataforma ou isenta), INT-12a CA 17");
    }

    [Fact]
    public void Saida_montada_a_mao_esta_na_lista_feita_a_mao()
    {
        var problems = new List<string>();
        foreach (var (path, text) in Sources())
        {
            foreach (var line in text.Split('\n').Where(l => RawEgress().IsMatch(l)))
            {
                // Handler primário de um cliente registrado (a varredura acima já cobre o nome do cliente) e socket Unix local (IPC, não sai da máquina).
                if (line.Contains("ConfigurePrimaryHttpMessageHandler", StringComparison.Ordinal) || line.Contains("AddressFamily.Unix", StringComparison.Ordinal))
                {
                    continue;
                }

                var types = TypeDeclaration().Matches(text).Select(m => m.Groups[2].Value).ToHashSet(StringComparer.Ordinal);
                if (!types.Overlaps(SandboxEffects.NonHttp.Keys))
                {
                    problems.Add(path + ": " + line.Trim());
                }
            }
        }

        problems.Should().BeEmpty("saída que não passa pelo IHttpClientFactory fica listada à mão no SandboxEffects.NonHttp, com o motivo (INT-12a CA 17)");
    }

    [Fact]
    public void Toda_saida_listada_tem_decisao_e_motivo()
    {
        SandboxEffects.All.Should().OnlyHaveUniqueItems(e => e.Name);
        SandboxEffects.All.Should().OnlyContain(e => e.DecisionPoint.Length > 0 && e.Reason.Length > 0);
        // DEMO-02 CA 11: toda saída declara também o comportamento na demonstração (a coluna é obrigatória no construtor; aqui, com ponto e motivo).
        SandboxEffects.All.Should().OnlyContain(e => e.DemoDecisionPoint.Length > 0 && e.DemoReason.Length > 0);
        SandboxEffects.All.Where(e => e.Kind == SandboxEgressKind.Barred && e.Name != SandboxEffects.IncomingFiscal)
            .Should().OnlyContain(e => e.DemoKind == SandboxEgressKind.Barred, "o que é barrado na empresa de teste continua barrado na demonstração, salvo a importação de XML (ADR 0063 §2)");
        SandboxEffects.HttpClients.Values.Concat(SandboxEffects.NonHttp.Values.Select(v => v.Split(':')[0].Split(" / ")[0]))
            .Should().OnlyContain(name => SandboxEffects.All.Any(e => e.Name == name));
    }

    [Fact]
    public void Situacao_do_aplicativo_so_e_comparada_na_fonte_unica()
    {
        var problems = Sources()
            .Where(s => s.Path != "src/BuildingBlocks/BemAqui.BuildingBlocks/Integration/PartnerApps.cs" && !s.Path.StartsWith("src/Modules/Platform/", StringComparison.Ordinal))
            .SelectMany(s => s.Text.Split('\n').Where(l => StatusComparison().IsMatch(l)).Select(l => s.Path + ": " + l.Trim()))
            .ToList();

        problems.Should().BeEmpty("a situação que vale vem de PartnerAppRules.AcceptedStatuses(tenant) (INT-12a CA 21 e 22)");
    }

    private static string? ConstantValue(IEnumerable<(string Path, string Text)> sources, string type, string field)
    {
        var pattern = new Regex(@"const\s+string\s+" + Regex.Escape(field) + @"\s*=\s*""([^""]+)""");
        return sources.Where(s => Regex.IsMatch(s.Text, @"(class|record)\s+" + Regex.Escape(type) + @"\b"))
            .Select(s => pattern.Match(s.Text)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
    }
}
