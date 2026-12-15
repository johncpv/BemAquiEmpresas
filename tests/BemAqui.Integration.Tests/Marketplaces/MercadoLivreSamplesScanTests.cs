using System.Text.RegularExpressions;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01a CA 12 (e MKT-000 CA 10 a 12): a varredura de dado real. Os exemplos do Mercado Livre são só os saneados, listados no índice; nenhum arquivo fora
/// do índice; nenhum token no formato real do canal, e-mail ou CPF/CNPJ válido nos exemplos, no conector nem nos testes do canal.
/// </summary>
public partial class MercadoLivreSamplesScanTests
{
    private const string Index = "indice.md";

    /// <summary>Formato real do token do canal (F1): <c>APP_USR-{números}-{data}-{hex}-{vendedor}</c> e <c>TG-{hex}-{vendedor}</c>.</summary>
    [GeneratedRegex(@"APP_USR-\d{4,}-\d{6}-[0-9a-f]{16,}-\d+|TG-[0-9a-f]{16,}-\d+|\b\d{16}-\d{6}-[0-9a-f]{16,}")]
    private static partial Regex RealToken();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"\d{3}\.?\d{3}\.?\d{3}-?\d{2}|\d{2}\.?\d{3}\.?\d{3}/?\d{4}-?\d{2}")]
    private static partial Regex DocumentLike();

    [GeneratedRegex(@"^\|\s*([A-Za-z0-9._-]+\.json)\s*\|", RegexOptions.Multiline)]
    private static partial Regex IndexRow();

    private static IEnumerable<string> ScannedFiles()
    {
        var root = MercadoLivreSamples.RepositoryRoot();
        var folders = new[]
        {
            MercadoLivreSamples.Folder,
            Path.Combine(root, "src", "Modules", "Marketplaces", "BemAqui.Marketplaces.Infrastructure", "Connectors"),
        };
        var files = folders.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories)).ToList();
        files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "tests", "BemAqui.Integration.Tests", "Marketplaces"), "MercadoLivre*.cs"));
        return files.Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }

    [Fact]
    public void Pasta_de_exemplos_tem_so_os_arquivos_do_indice()
    {
        var listed = IndexRow().Matches(File.ReadAllText(Path.Combine(MercadoLivreSamples.Folder, Index))).Select(m => m.Groups[1].Value).ToList();
        var present = Directory.EnumerateFiles(MercadoLivreSamples.Folder).Select(Path.GetFileName).Where(n => n != Index).ToList();
        listed.Should().OnlyHaveUniqueItems();
        present.Should().BeEquivalentTo(listed, "arquivo de exemplo fora do índice não entra (MKT-000 CA 10)");
    }

    [Fact]
    public void Exemplos_conector_e_testes_do_canal_nao_tem_token_real_email_nem_documento_valido()
    {
        var problems = new List<string>();
        foreach (var file in ScannedFiles())
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            if (RealToken().IsMatch(text))
            {
                problems.Add(name + ": token no formato real do canal");
            }

            if (file.EndsWith(".json", StringComparison.Ordinal) && Email().IsMatch(text))
            {
                problems.Add(name + ": e-mail");
            }

            foreach (Match match in DocumentLike().Matches(text))
            {
                var digits = new string(match.Value.Where(char.IsAsciiDigit).ToArray());
                if (BrazilianDocuments.IsValidCpf(digits) || BrazilianDocuments.IsValidCnpj(digits))
                {
                    problems.Add(name + ": CPF ou CNPJ válido");
                }
            }
        }

        problems.Should().BeEmpty("os exemplos são saneados (MKT-000 CA 11 e 12): nada de credencial, token, e-mail ou documento real");
    }

    [Fact]
    public void Varredura_acusa_token_real_e_documento_valido()
    {
        RealToken().IsMatch("APP_USR-" + "1234567890123456-120626-" + "0123456789abcdef0123456789abcdef-123456789").Should().BeTrue();
        RealToken().IsMatch("TG-" + "0123456789abcdef01234567-123456789").Should().BeTrue();
        RealToken().IsMatch("APP_USR-EXEMPLO-ACESSO-TROCA-123456789").Should().BeFalse("o formato saneado não casa");
        BrazilianDocuments.IsValidCnpj("11222333" + "000181").Should().BeTrue("o validador acusa documento válido");
        BrazilianDocuments.IsValidCnpj("00000000000000").Should().BeFalse();
    }
}
