using System.Runtime.CompilerServices;
using BemAqui.BuildingBlocks.Help;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Modules;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// Central de integrações (ITG-02 CA 3 e 4): o catálogo em código aponta para módulos do catálogo e leituras conhecidas, toda chave tem uma fonte e o texto
/// de cada passo está na ajuda da integração, na seção "Passos na Central", um item por passo e na ordem.
/// </summary>
public class IntegrationCatalogRulesTests
{
    private static IReadOnlyList<IIntegrationStatusSource> Sources() =>
        [.. Solution.Assemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => typeof(IIntegrationStatusSource).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false })
            .Select(t => (IIntegrationStatusSource)RuntimeHelpers.GetUninitializedObject(t))];

    [Fact]
    public void Catalogo_com_modulo_e_leitura_conhecidos_e_chaves_unicas()
    {
        var problems = new List<string>();
        foreach (var definition in IntegrationCatalog.All)
        {
            if (ModuleCatalog.Find(definition.Module) is null)
            {
                problems.Add($"{definition.Key}: módulo '{definition.Module}' fora do catálogo");
            }

            problems.AddRange(definition.ViewPermissions.Where(p => !ModuleCatalog.IsKnownPermission(p)).Select(p => $"{definition.Key}: leitura '{p}' fora do catálogo"));
            if (!definition.DetailsLink.StartsWith("/app/", StringComparison.Ordinal))
            {
                problems.Add($"{definition.Key}: tela de detalhe fora do app");
            }
        }

        problems.Should().BeEmpty();
        IntegrationCatalog.All.GroupBy(d => d.Key).Where(g => g.Count() > 1).Select(g => g.Key).Should().BeEmpty();
    }

    [Fact]
    public void Toda_chave_tem_uma_fonte_so()
    {
        var keys = Sources().SelectMany(s => s.Keys).ToList();
        keys.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key).Should().BeEmpty("uma fonte por integração");
        IntegrationCatalog.All.Select(d => d.Key).Should().BeSubsetOf(keys, "integração no catálogo sem fonte vira sempre falha");
        keys.Should().BeSubsetOf(IntegrationCatalog.All.Select(d => d.Key), "fonte com chave fora do catálogo");
    }

    [Fact]
    public void Texto_dos_passos_vem_da_ajuda_um_item_por_passo()
    {
        var problems = new List<string>();
        foreach (var definition in IntegrationCatalog.All.Where(d => d.Steps.Count > 0))
        {
            var path = Path.Combine(Solution.RootDirectory, "Ajuda", definition.HelpKey + ".md");
            if (!File.Exists(path))
            {
                problems.Add($"{definition.Key}: ajuda {definition.HelpKey} não existe");
                continue;
            }

            var section = HelpCatalog.Parse(definition.HelpKey, File.ReadAllText(path)).Sections.FirstOrDefault(s => s.Title == IntegrationCatalog.StepsSection);
            var items = section?.Body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Count(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal)) ?? 0;
            if (items != definition.Steps.Count)
            {
                problems.Add($"{definition.Key}: a seção \"{IntegrationCatalog.StepsSection}\" de {definition.HelpKey} tem {items} itens e o catálogo {definition.Steps.Count} passos");
            }
        }

        problems.Should().BeEmpty();
    }
}
