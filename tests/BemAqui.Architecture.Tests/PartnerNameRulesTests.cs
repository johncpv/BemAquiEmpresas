using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// INT-06a-2 CA 24 (ADR 0058 §1, produto genérico): o nome de um aplicativo parceiro só aparece em dado (o cadastro) e em documentação. Este teste
/// varre <c>src/</c> (C#, migrations, seed, <c>src/Web</c>) e <c>Ajuda/</c> e falha se alguma palavra tiver o hash de um nome proibido. O repositório é
/// público: a lista guarda <b>só o SHA-256</b> do nome normalizado (minúsculas, sem acento, só letras e dígitos), nunca o nome.
/// </summary>
public partial class PartnerNameRulesTests
{
    /// <summary>SHA-256 (hex minúsculo) dos nomes normalizados. Novo parceiro: acrescente o hash do nome (e do nome com as palavras juntas), nunca o texto.</summary>
    private static readonly HashSet<string> ForbiddenHashes = new(StringComparer.Ordinal)
    {
        "1bd3279565437b8fe82a3abc3312e982b1e2c73dfbaaea4c01ece3e5b7d8a2bc",
        "7ae7b2c650a57ccf4c6569725cc36b673f3229e79f632a101cbc9373e3806946",
    };

    private static readonly string[] Extensions = [".cs", ".ts", ".tsx", ".js", ".json", ".md", ".html", ".css", ".sql", ".yml", ".yaml"];

    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules", "dist", "dev-dist", "coverage", ".vite"];

    [Fact]
    public void Nome_de_parceiro_nao_aparece_no_codigo_nem_na_ajuda()
    {
        var root = Solution.RootDirectory;
        var found = new List<string>();
        foreach (var folder in new[] { Path.Combine(root, "src"), Path.Combine(root, "Ajuda") }.Where(Directory.Exists))
        {
            foreach (var file in Files(folder))
            {
                var lineNumber = 0;
                foreach (var line in File.ReadLines(file))
                {
                    lineNumber++;
                    if (Words(line).Any(w => ForbiddenHashes.Contains(Hash(w))))
                    {
                        found.Add(Path.GetRelativePath(root, file).Replace('\\', '/') + ":" + lineNumber);
                    }
                }
            }
        }

        found.Should().BeEmpty("o nome de um parceiro só pode estar no cadastro do aplicativo e na documentação (ADR 0058 §1)");
    }

    [Fact]
    public void Palavras_sao_normalizadas_antes_do_hash()
    {
        Words("ClienteParceiro, Ação_final-2").Should().Contain(["clienteparceiro", "cliente", "parceiro", "acao", "final", "2"]);
        Hash("abc").Should().Be("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact]
    public void Nome_com_espaco_e_comparado_pelos_pares_de_palavras_vizinhas()
    {
        // Nome de duas palavras: o par vizinho entra com espaço e junto, entre palavras separadas e entre as partes do CamelCase.
        Words("Integração Banco Azul aqui").Should().Contain(["integracao banco", "banco azul", "bancoazul", "azul aqui"]);
        Words("novoBancoAzul.ts").Should().Contain(["novo banco", "banco azul", "bancoazul"]);
        Words("MeuBanco Azul").Should().Contain(["banco azul", "meubanco azul"]);
        Words("banco").Should().NotContain(w => w.Contains(' ', StringComparison.Ordinal));
    }

    private static IEnumerable<string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(SkippedFolders.Contains));

    /// <summary>
    /// Cada palavra (letras e dígitos) inteira e partida no CamelCase, em minúsculas e sem acento, e cada par de palavras vizinhas (com espaço e junto),
    /// para pegar nome de parceiro com mais de uma palavra: entre palavras inteiras e entre as partes, na ordem da linha.
    /// </summary>
    internal static IEnumerable<string> Words(string line)
    {
        string? previousToken = null;
        string? previousPart = null;
        foreach (Match token in TokenPattern().Matches(line))
        {
            var word = Normalize(token.Value);
            yield return word;
            if (previousToken is not null)
            {
                yield return previousToken + " " + word;
                yield return previousToken + word;
            }

            previousToken = word;
            foreach (Match match in CamelPattern().Matches(token.Value))
            {
                var part = Normalize(match.Value);
                yield return part;
                if (previousPart is not null)
                {
                    yield return previousPart + " " + part;
                    yield return previousPart + part;
                }

                previousPart = part;
            }
        }
    }

    private static string Normalize(string word)
    {
        var decomposed = word.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    private static string Hash(string word) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(word)));

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"\p{Lu}?\p{Ll}+|\p{Lu}+(?!\p{Ll})|\p{Nd}+")]
    private static partial Regex CamelPattern();
}
