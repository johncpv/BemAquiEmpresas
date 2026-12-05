using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// CFG-E1 (revisão E-1 e §9; o repositório é público): (CA 13) a lista versionada das rotas com 2FA recente do Configurador; (CA 8) varredura de dado de
/// cliente em <c>src/</c> e <c>tests/</c> do Configurador e de lista de materiais do piloto em <c>docs/produto/configurador/</c>. A lista de termos guarda
/// <b>só o SHA-256</b> do termo normalizado (minúsculas, sem acento, só letras e dígitos), nunca o texto: o nome do cliente não pode entrar no repositório
/// nem pela lista que o proíbe.
/// </summary>
public partial class ConfiguratorClosureRulesTests
{
    // ---- CA 13: rotas com 2FA recente ----

    /// <summary>Nomes das rotas do Configurador que exigem 2FA recente: liberar revisão, validar memorial e exportar configurador (E-1).</summary>
    private static readonly string[] ConfiguratorTwoFactorRoutes = ["ExportConfiguratorRevision", "ReleaseConfiguratorRevision", "ValidateConfiguration"];

    /// <summary>Rotas que NÃO pedem 2FA recente (liberar BOM e estrutura padrão continuam como hoje).</summary>
    private static readonly string[] RoutesWithoutTwoFactor = ["ReleaseBom", "ReleaseStandardBom"];

    [Fact]
    public void Rotas_do_Configurador_com_2FA_recente_sao_exatamente_liberar_revisao_validar_memorial_e_exportar()
    {
        var routes = TwoFactorRoutes();
        routes.Where(r => r.File.Contains("/Configurator/", StringComparison.Ordinal)).Select(r => r.Name).Order(StringComparer.Ordinal)
            .Should().Equal(ConfiguratorTwoFactorRoutes);
    }

    [Fact]
    public void Liberar_BOM_e_estrutura_padrao_nao_pedem_2FA_recente_e_a_varredura_enxerga_as_rotas_de_fora()
    {
        var routes = TwoFactorRoutes();
        routes.Select(r => r.Name).Should().NotContain(RoutesWithoutTwoFactor);
        routes.Should().Contain(r => r.Name == "CreateSubscriptionMigration", "a varredura precisa achar as rotas dos outros módulos (prova de que não está vazia)");
    }

    [Fact]
    public void Varredura_de_rotas_liga_a_marca_ao_nome_da_mesma_rota()
    {
        const string source = """
            routes.MapPost("/a", () => 1).RequirePermission("x.approve").WithName("SemMarca");
            routes.MapPost("/b", () => 1)
                .RequirePermission("x.approve").RequireRecentTwoFactor().WithName("ComMarca");
            routes.MapPost("/c", () => 1).WithName("OutraSemMarca");
            """;
        TwoFactorNames("X.cs", source).Select(r => r.Name).Should().Equal("ComMarca");
    }

    private static List<(string File, string Name)> TwoFactorRoutes()
    {
        var found = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Solution.RootDirectory, "src"), "*Endpoints*.cs", SearchOption.AllDirectories)
                     .Where(f => !IsBuildOutput(f)))
        {
            found.AddRange(TwoFactorNames(file.Replace('\\', '/'), File.ReadAllText(file)));
        }

        return found;
    }

    /// <summary>Cada <c>RequireRecentTwoFactor()</c> pertence à rota cujo <c>WithName</c> vem logo depois, sem outro <c>Map*</c> no meio.</summary>
    private static IEnumerable<(string File, string Name)> TwoFactorNames(string file, string source)
    {
        foreach (Match mark in Regex.Matches(source, @"\.RequireRecentTwoFactor\(\)"))
        {
            var rest = source[(mark.Index + mark.Length)..];
            var next = Regex.Match(rest, @"\.Map(Get|Post|Put|Patch|Delete)\(");
            var name = Regex.Match(rest, "\\.WithName\\(\"(?<n>[A-Za-z0-9_]+)\"\\)");
            if (name.Success && (!next.Success || name.Index < next.Index))
            {
                yield return (file, name.Groups["n"].Value);
            }
        }
    }

    // ---- CA 8: dado de cliente fora do Configurador ----

    /// <summary>
    /// SHA-256 (hex minúsculo) de termos proibidos já normalizados: nome do tenant piloto, do segmento (produto e variantes de máquina) e das normas
    /// técnicas do segmento. Termo novo: acrescente o hash do termo normalizado (e do termo com as palavras juntas), nunca o texto.
    /// </summary>
    private static readonly HashSet<string> ForbiddenHashes = new(StringComparer.Ordinal)
    {
        "0a36d6b76d318bddb0920a550ab8db014481aec5295b9047fccac682ddf963f6",
        "b5e67ac4652b17f78541f13311dfc2ccc93e60eaaae57bddbb1e1df2942f11ad",
        "044034b0a00e1ab50c158d57bfb0a4b3018f8e08d6bc2dccd222c997d9520964",
        "de4b3b0760c0b5ca35cbf34d60d665ec8c0c4dd424aaf16406741f97ab7dd8b1",
        "8e1395823f0e54bb3d373db4c9982bb1374693a8d5d3bf95af66de35f8581d6e",
        "db1df02cdf39eb63ca6d12170b13422460d796f11afe18cdbdf2ba95ca1959f1",
        "cb9df339ba59abe5158cac651d4e0722deeb82505452a0df2321cb701ba4253a",
        "fb65a8b62e9ff121dc18d7f07f4c5b38290ca3eb449ef4a97a5a144ace81b701",
        "e73b56867ee05653de4d83b0ed529dbfc2eeacf746552dfd4139b6143eada3d9",
        "cde0061dc9bda84f9353fa995b79dad7eb1164fc956eaab04764c20ffb2bee2f",
    };

    /// <summary>
    /// Código de item de cliente: dois blocos de letras e um de dígitos (<c>AAA-BBB-0000</c>), que o exemplo fictício e os testes nunca usam
    /// (<c>ITEM-A</c>, <c>PRD-0001</c>, <c>PORT-001</c> têm outra forma).
    /// </summary>
    [GeneratedRegex(@"\b[A-Z]{3}-[A-Z]{3}-\d{4}\b")]
    private static partial Regex ClientItemCodePattern();

    /// <summary>
    /// SHA-256 (hex minúsculo) dos prefixos de código de item do tenant piloto (as letras iniciais do código, em minúsculas), calculados no
    /// catálogo dele em 05/12/2026 sem que o texto saísse do servidor (CA 8 da CFG-E1). Só valem antes de hífen, como em código de item, para
    /// não acusar palavra comum de três letras. Prefixo novo: acrescente o hash, nunca o texto.
    /// </summary>
    private static readonly HashSet<string> ClientItemPrefixHashes = new(StringComparer.Ordinal)
    {
        "3ea6bc47a6277afef178e3a230f945fca1153690cafc7f61be2738f5abb5165f",
        "b6b1ecf2b1b3b58ba2e7cdd8d60e52ee94eb51c603b4c6cec8f6f610849925d8",
        "0b883aa10f7af56fcb4f60d1a21539603a66898be31552cba4e623a5e3f73505",
        "18889a721a537ee1d9f6de4268a9ccf9f3e59bfebac6441f393996fa66ac80a0",
        "6548d955790a22925c1e23508ec4e2bffb8e45d80261b4b2c1f9d8c9b0d152b6",
        "0fe2f384b65669dee5d51c2756bc9754ac553f4672ceedd9b3d29c8384f3b7a1",
        "b4e0a9016f56f0c9445c7e5b7975f423c4cc0b5cf2837f6a996f88e6ab95928a",
        "827a50bcdb99747a0e833ef936f5c5d0de0bb4a172f84007f4b8e1e3eea754bd",
        "8a2aec9d14383dddb8026796879b4df5e117f054bf0b8462756c4c688a873a8e",
        "5e12afeaaf89408e6914798bc50be2047bcd9443a01a380c23c281e531770348",
    };

    /// <summary>Letras iniciais de um código de item (três letras seguidas de hífen).</summary>
    [GeneratedRegex(@"\b([A-Za-z]{3})-[A-Za-z0-9]")]
    private static partial Regex ItemCodePrefixPattern();

    private static readonly string[] Extensions = [".cs", ".ts", ".tsx", ".json", ".md", ".sql"];

    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules", "dist", "dev-dist", "coverage", ".vite", "generated"];

    [Fact]
    public void Dado_de_cliente_nao_aparece_no_codigo_nem_nos_testes_do_Configurador()
    {
        var root = Solution.RootDirectory;
        var folders = new List<string>();
        folders.AddRange(Directory.GetDirectories(Path.Combine(root, "src", "Modules", "Configurator")));
        folders.Add(Path.Combine(root, "src", "Web", "src", "pages", "configurator"));
        folders.AddRange(Directory.EnumerateDirectories(Path.Combine(root, "tests"), "Configurator", SearchOption.AllDirectories).Where(d => !IsBuildOutput(d)));

        var files = folders.Where(Directory.Exists).SelectMany(Files)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "Ajuda"), "configurador-*.md"))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "tests", "BemAqui.Architecture.Tests"), "Configurator*.cs").Where(f => !f.EndsWith("ConfiguratorClosureRulesTests.cs", StringComparison.Ordinal)))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "Web", "e2e"), "configurator*.ts"))
            .ToList();
        files.Should().NotBeEmpty();

        var found = new List<string>();
        foreach (var file in files)
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                if (Violates(line))
                {
                    found.Add(Path.GetRelativePath(root, file).Replace('\\', '/') + ":" + lineNumber);
                }
            }
        }

        found.Should().BeEmpty("nome de cliente, termo do segmento, norma técnica ou código de item de cliente não entram no código, nos testes nem na ajuda do Configurador (repositório público; revisão §9)");
    }

    [Fact]
    public void Docs_do_configurador_nao_trazem_lista_de_materiais_do_piloto()
    {
        var folder = Path.Combine(Solution.RootDirectory, "docs", "produto", "configurador");
        Directory.EnumerateFiles(folder, "gabarito*.json", SearchOption.AllDirectories).Should().BeEmpty("o gabarito completo fica fora do repositório");
        Directory.EnumerateFiles(Path.Combine(Solution.RootDirectory, "docs"), "gabarito*.json", SearchOption.AllDirectories).Should().BeEmpty();

        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories))
        {
            var rows = File.ReadLines(file).Count(QuantityTableRow);
            if (rows >= 5)
            {
                found.Add($"{Path.GetFileName(file)} ({rows} linhas)");
            }
        }

        found.Should().BeEmpty("tabela de quantidades por item do piloto é segredo industrial do tenant (revisão §9)");
    }

    [Theory]
    [InlineData("| ABC-DEF-0001 | Parafuso | 12 |", true)]
    [InlineData("| `ABC-DEF-0001` | 1,5 |", true)]
    [InlineData("| PRD-0001 | Parafuso | 12 |", true)]
    [InlineData("| Paradas | 4 | 6 | 8 |", false)]
    [InlineData("| Item | `ITEM(\"PRD-0001\")` | Conferido ao salvar |", false)]
    public void Varredura_de_tabela_de_quantidades_reconhece_linha_de_item_com_numero(string line, bool expected) =>
        QuantityTableRow(line).Should().Be(expected);

    /// <summary>Linha de tabela cuja primeira célula é um código de item (letras e dígitos, com hífen) e que tem uma célula numérica.</summary>
    private static bool QuantityTableRow(string line)
    {
        if (!line.TrimStart().StartsWith('|'))
        {
            return false;
        }

        var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim().Trim('`')).ToArray();
        return cells.Length >= 2
            && Regex.IsMatch(cells[0], @"^[A-Z]{2,5}(-[A-Z0-9]{2,5})*-\d{3,5}$")
            && cells.Skip(1).Any(c => Regex.IsMatch(c, @"^\d+([.,]\d+)?$"));
    }

    [Theory]
    [InlineData("var x = \"ABC-DEF-0001\";", true)]
    [InlineData("var x = \"ITEM-A\"; // PRD-0001 PORT-001", false)]
    [InlineData("Portão sob medida com acabamento", false)]
    public void Varredura_de_codigo_de_item_de_cliente_pega_so_o_padrao(string line, bool expected) =>
        ClientItemCodePattern().IsMatch(line).Should().Be(expected);

    [Fact]
    public void Termos_sao_normalizados_antes_do_hash()
    {
        Hash("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        PartnerNameRulesTests.Words("Ação-Final").Should().Contain(["acao", "final"]);
    }

    private static bool Violates(string line) =>
        ClientItemCodePattern().IsMatch(line)
        || PartnerNameRulesTests.Words(line).Any(w => ForbiddenHashes.Contains(Hash(w)))
        || ItemCodePrefixPattern().Matches(line).Any(m => ClientItemPrefixHashes.Contains(Hash(m.Groups[1].Value.ToLowerInvariant())));

    [Theory]
    [InlineData("var x = \"ABC-0001\";", "abc")]
    [InlineData("var x = \"abc-DEF\";", "abc")]
    [InlineData("var abc = 1; // abc sem hífen", null)]
    public void Prefixo_de_codigo_de_item_so_conta_antes_de_hifen(string line, string? expected) =>
        ItemCodePrefixPattern().Matches(line).Select(m => m.Groups[1].Value.ToLowerInvariant()).FirstOrDefault().Should().Be(expected);

    private static string Hash(string word) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(word)));

    private static bool IsBuildOutput(string path) =>
        path.Replace('\\', '/').Split('/').Any(SkippedFolders.Contains);

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !IsBuildOutput(f));
}
