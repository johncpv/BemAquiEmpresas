using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// INT-06a-1 (ADR 0058 §22): o Conecta deixou de ser fixo no código. O literal <c>"conecta"</c> só aparece na montagem da definição dele, no
/// <c>ModuleCatalog</c> e em dois valores persistidos do WhatsApp; todo o resto lê <c>IAppDefinitions</c>.
/// </summary>
public class AppDefinitionRulesTests
{
    private const string Literal = "\"conecta\"";

    /// <summary>Arquivo → quantas vezes o literal pode aparecer, e por quê.</summary>
    private static readonly Dictionary<string, (int Count, string Reason)> Allowed = new(StringComparer.Ordinal)
    {
        ["src/BuildingBlocks/BemAqui.BuildingBlocks/Modules/ModuleCatalog.cs"] = (1, "código do módulo no catálogo (ModuleCatalog.ConectaCode)"),
        ["src/Modules/Identity/BemAqui.Identity.Application/ConnectedApps/ConnectedAppOptions.cs"] = (1, "client_id padrão do Conecta, na montagem da definição"),
        ["src/Modules/Identity/BemAqui.Identity.Application/ConnectedApps/ConfiguredAppDefinitions.cs"] = (1, "tipo da notificação do Conecta, na montagem da definição"),
        ["src/BuildingBlocks/BemAqui.BuildingBlocks/WhatsApp/WhatsAppEntities.cs"] = (1, "valor padrão persistido da origem do opt-out (rota só da primeira parte)"),
        ["src/BuildingBlocks/BemAqui.BuildingBlocks/WhatsApp/WhatsAppIntegration.cs"] = (1, "valor persistido da origem do opt-out (rota só da primeira parte)"),
    };

    [Fact]
    public void Literal_conecta_so_aparece_nos_lugares_permitidos()
    {
        var source = Path.Combine(Solution.RootDirectory, "src");
        var found = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "Migrations" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (Path: Path.GetRelativePath(Solution.RootDirectory, f).Replace('\\', '/'), Count: CountOf(File.ReadAllText(f))))
            .Where(f => f.Count > 0)
            .ToDictionary(f => f.Path, f => f.Count, StringComparer.Ordinal);

        var problems = found.Where(f => !Allowed.TryGetValue(f.Key, out var rule) || rule.Count != f.Value)
            .Select(f => f.Key + ": " + f.Value + " ocorrência(s) de " + Literal).ToList();
        problems.AddRange(Allowed.Keys.Where(k => !found.ContainsKey(k)).Select(k => k + ": entrada permitida sem o literal (tire da lista)"));

        problems.Should().BeEmpty("o Conecta vem de IAppDefinitions; só os lugares da lista podem ter o literal (INT-06a-1)");
    }

    private static int CountOf(string text)
    {
        var count = 0;
        for (var at = text.IndexOf(Literal, StringComparison.Ordinal); at >= 0; at = text.IndexOf(Literal, at + Literal.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
