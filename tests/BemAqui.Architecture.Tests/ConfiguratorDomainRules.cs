using System.Text;
using System.Text.RegularExpressions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// Varredura de APIs proibidas no domínio do motor de fórmulas (CFG-01a CA 36, revisão M-8), no padrão de <see cref="CompositionRules"/>:
/// funções puras sobre o texto, para também provar que falham. O motor não executa código, não usa reflexão, relógio, aleatório, E/S, rede
/// nem expressão regular: o prazo chega por <c>CancellationToken</c> e o tokenizador é escrito à mão (ADR 0059).
/// </summary>
public static partial class ConfiguratorDomainRules
{
    /// <summary>Cada padrão com o motivo, citado na falha. Procura no código, depois de tirar comentários e o conteúdo de textos.</summary>
    private static readonly (Regex Pattern, string Reason)[] Forbidden =
    [
        (Reflection(), "reflexão (System.Reflection, Emit, Activator, GetType, Type.GetType)"),
        (Expressions(), "árvore de expressão compilável (System.Linq.Expressions / Compile)"),
        (Roslyn(), "compilação dinâmica (Microsoft.CodeAnalysis, CSharpScript)"),
        (DynamicCode(), "código dinâmico (dynamic, eval, AppDomain, carga de assembly)"),
        (Clock(), "relógio (DateTime.Now/UtcNow/Today, DateTimeOffset.Now, TimeProvider, Stopwatch, Environment.TickCount)"),
        (RandomUse(), "aleatório (Random, RandomNumberGenerator, Guid.NewGuid)"),
        (EnvironmentUse(), "ambiente do processo (Environment.*, Process)"),
        (InputOutput(), "E/S (System.IO, File, Directory, Path)"),
        (Network(), "rede (HttpClient, System.Net, Socket)"),
        (RegexUse(), "expressão regular (o tokenizador é escrito à mão, sem retrocesso)"),
        (Persistence(), "banco (DbContext, EntityFrameworkCore, Npgsql)"),
        (Native(), "código nativo ou inseguro (unsafe, DllImport, Marshal)"),
    ];

    [GeneratedRegex(@"System\.Reflection|\bActivator\b|\.GetType\s*\(|\bType\.GetType\b|\bMethodInfo\b|\bInvokeMember\b|\bDynamicInvoke\b")]
    private static partial Regex Reflection();

    [GeneratedRegex(@"System\.Linq\.Expressions|\bExpression\.Lambda\b|\.Compile\s*\(")]
    private static partial Regex Expressions();

    [GeneratedRegex(@"Microsoft\.CodeAnalysis|\bCSharpScript\b|\bJint\b|\bNCalc\b|\bDynamicExpresso\b")]
    private static partial Regex Roslyn();

    [GeneratedRegex(@"\bdynamic\b|\bAppDomain\b|\bAssemblyLoadContext\b|System\.Runtime\.Loader|\bAssembly\.Load")]
    private static partial Regex DynamicCode();

    [GeneratedRegex(@"\bDateTime(Offset)?\.(Now|UtcNow|Today)\b|\bTimeProvider\b|\bStopwatch\b|\bEnvironment\.TickCount|\bTimer\b|\bTask\.Delay\b|\bThread\.Sleep\b")]
    private static partial Regex Clock();

    [GeneratedRegex(@"\bRandom\b|\bRandomNumberGenerator\b|\bGuid\.NewGuid\b|\bGuid\.CreateVersion7\b")]
    private static partial Regex RandomUse();

    [GeneratedRegex(@"\bEnvironment\.|System\.Diagnostics\.Process|\bProcess\.Start\b")]
    private static partial Regex EnvironmentUse();

    [GeneratedRegex(@"System\.IO\b|\bFile\.|\bDirectory\.|\bPath\.|\bStreamReader\b|\bStreamWriter\b|\bFileStream\b")]
    private static partial Regex InputOutput();

    [GeneratedRegex(@"\bHttpClient\b|System\.Net\b|\bSocket\b|\bWebRequest\b")]
    private static partial Regex Network();

    [GeneratedRegex(@"\bRegex\b|RegularExpressions|\bGeneratedRegex\b")]
    private static partial Regex RegexUse();

    [GeneratedRegex(@"\bDbContext\b|Microsoft\.EntityFrameworkCore|\bNpgsql\b|\bDbSet<")]
    private static partial Regex Persistence();

    [GeneratedRegex(@"\bunsafe\b|\bDllImport\b|\bLibraryImport\b|\bMarshal\.")]
    private static partial Regex Native();

    public static IReadOnlyList<string> SourceViolations(IEnumerable<(string File, string Text)> sources) =>
        sources.SelectMany(s =>
        {
            var code = StripCommentsAndStrings(s.Text);
            return Forbidden.SelectMany(f => f.Pattern.Matches(code).Select(m => $"{s.File} usa '{m.Value.Trim()}': {f.Reason}"));
        }).ToList();

    /// <summary>Projeto do domínio do motor: sem pacote nenhum e só o SharedKernel como referência.</summary>
    public static IReadOnlyList<string> ProjectViolations(ProjectInfo project) =>
    [
        .. project.PackageReferences.Select(p => $"{project.Name} usa o pacote {p} (o motor é código próprio, sem dependência externa)"),
        .. project.FrameworkReferences.Select(f => $"{project.Name} usa o framework {f}"),
        .. project.ProjectReferences.Where(r => r != "BemAqui.SharedKernel").Select(r => $"{project.Name} referencia {r} (o domínio do motor só referencia o SharedKernel)"),
    ];

    public static IEnumerable<(string File, string Text)> DomainSources()
    {
        var root = Path.Combine(Solution.RootDirectory, "src", "Modules", "Configurator", "BemAqui.Configurator.Domain");
        var sep = Path.DirectorySeparatorChar;
        return Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal) && !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(root, f).Replace(sep, '/'), File.ReadAllText(f)));
    }

    /// <summary>
    /// Trata o texto que começa na aspa de <paramref name="start"/>: literal comum, verbatim (<c>@"..."</c>) e bruto (<c>"""..."""</c>) perdem o
    /// conteúdo; texto interpolado (<c>$"..."</c>) mantém o conteúdo, para o código dentro das chaves também ser varrido. Devolve o índice do
    /// último caractere consumido.
    /// </summary>
    private static int StripString(string text, int start, StringBuilder builder)
    {
        var interpolated = false;
        var verbatim = false;
        for (var k = start - 1; k >= 0 && text[k] is '$' or '@'; k--)
        {
            interpolated |= text[k] == '$';
            verbatim |= text[k] == '@';
        }

        if (string.CompareOrdinal(text, start, "\"\"\"", 0, 3) == 0)
        {
            var end = text.IndexOf("\"\"\"", start + 3, StringComparison.Ordinal);
            end = end < 0 ? text.Length - 3 : end;
            builder.Append('"').Append(interpolated ? text[(start + 3)..end] : string.Empty).Append('"');
            return Math.Min(end + 2, text.Length - 1);
        }

        builder.Append('"');
        var i = start + 1;
        var content = new StringBuilder();
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '"')
            {
                if (verbatim && i + 1 < text.Length && text[i + 1] == '"')
                {
                    content.Append("\"\"");
                    i += 2;
                    continue;
                }

                break;
            }

            if (c == '\n' && !verbatim)
            {
                break;
            }

            content.Append(c);
            i++;
            if (c == '\\' && !verbatim && i < text.Length)
            {
                content.Append(text[i]);
                i++;
            }
        }

        builder.Append(interpolated ? content.ToString() : string.Empty).Append('"');
        return i;
    }

    /// <summary>Tira comentários e o conteúdo de textos (mensagens em português não disparam a varredura); mantém as aspas e as quebras de linha.</summary>
    public static string StripCommentsAndStrings(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    i++;
                }

                builder.Append('\n');
            }
            else if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                {
                    i++;
                }

                i++;
            }
            else if (c == '"')
            {
                i = StripString(text, i, builder);
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
