using System.Reflection;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Application;
using BemAqui.Finance.Application;
using BemAqui.Host;
using BemAqui.Host.Cli;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// O <c>tenant provision</c> do CLI roda os pacotes de seed dos perfis, que resolvem serviços de outros módulos pelo escopo do tenant. Faltou o
/// <c>AddBemAquiLookups</c> na composição do CLI e o seed do varejo caiu em "Unable to resolve IIbgeLookup" (provisionamento da demo, 16/12).
/// Depois, faltaram os módulos Commercial e Pos: o <see cref="ProfileSeedRunner"/> pulou <c>projects.services</c> e <c>pos.retail</c> em silêncio
/// e os tenants do supermercado ficaram sem a loja do PDV. Este teste monta o provedor do CLI, compara os pacotes com os da API e resolve, sem banco,
/// o que cada pacote pede ao escopo (lido do IL do próprio pacote).
/// </summary>
public class CliSeedServicesTests
{
    private static IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Catalog"] = "Host=localhost;Database=catalog", ["DataProtection:GenerateDevelopmentCertificate"] = "true" })
        .Build();

    [Fact]
    public void CLI_registra_todo_pacote_de_perfil_da_API()
    {
        var configuration = Configuration();
        var host = new ServiceCollection();
        foreach (var module in ModuleRegistry.All)
        {
            module.AddServices(host, configuration);
        }

        var cli = new ServiceCollection();
        CliCommand.AddCliServices(cli, configuration, new TestEnvironment(), demo: false);

        var hostPackages = PackageTypes(host);
        hostPackages.Should().NotBeEmpty();
        PackageTypes(cli).Should().Contain(hostPackages, "pacote que a API registra e o CLI não é pulado no provisionamento pelo CLI (ProfileSeedRunner)");

        // Toda chave prevista nos perfis e segmentos tem implementação na composição do CLI.
        using var provider = cli.BuildServiceProvider();
        var keys = provider.GetServices<IProfileSeedPackage>().Select(p => p.Key).ToList();
        var expected = BusinessProfileSeeds.ByProfile.Values.Concat(BusinessProfileSeeds.BySegment.Values).SelectMany(k => k).Distinct();
        keys.Should().Contain(expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Provedor_do_CLI_resolve_os_servicos_dos_pacotes_de_seed(bool demo)
    {
        var services = new ServiceCollection();
        CliCommand.AddCliServices(services, Configuration(), new TestEnvironment(), demo);
        using var provider = services.BuildServiceProvider();
        var packages = PackageTypes(services);
        packages.Should().NotBeEmpty();

        // O pacote pede serviços ao escopo do tenant (GetRequiredService<T>): o IL do pacote diz quais. Sem banco não dá para instanciar (o
        // TenantDbContext exige escopo de tenant): confere que cada um está registrado e que todo construtor, em cadeia, tem o que resolver.
        var roots = packages.SelectMany(RequestedServices).Concat([typeof(BemAqui.Parties.Application.PartiesContract), typeof(RetailFinanceSeed), typeof(CatalogDefaults)]).Distinct().ToList();
        roots.Should().Contain(typeof(BemAqui.Pos.Application.IPosDb), "a leitura do IL precisa achar o que o pacote do PDV pede");

        var isService = provider.GetRequiredService<IServiceProviderIsService>();
        var missing = new List<string>();
        foreach (var root in roots)
        {
            if (!isService.IsService(root) && (!root.IsClass || root.IsAbstract))
            {
                missing.Add($"pacote de seed pede {root.FullName}");
                continue;
            }

            CheckClosure(services, isService, root, [], missing);
        }

        missing.Should().BeEmpty("a composição do CLI precisa registrar tudo que os pacotes de seed dos perfis resolvem");
    }

    private static List<Type> PackageTypes(IServiceCollection services) =>
        services.Where(d => d.ServiceType == typeof(IProfileSeedPackage)).Select(d => d.ImplementationType ?? throw new InvalidOperationException("Pacote de seed registrado por fábrica: registre pelo tipo.")).Distinct().ToList();

    /// <summary>Tipos pedidos por <c>GetRequiredService&lt;T&gt;</c>/<c>GetService&lt;T&gt;</c> no pacote e nos tipos aninhados (máquina de estado do async).</summary>
    private static IEnumerable<Type> RequestedServices(Type package)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var types = new List<Type> { package };
        for (var i = 0; i < types.Count; i++)
        {
            types.AddRange(types[i].GetNestedTypes(all));
        }

        foreach (var method in types.SelectMany(t => t.GetMethods(all)))
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il is null)
            {
                continue;
            }

            for (var i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] is not (0x28 or 0x6F)) // call, callvirt
                {
                    continue;
                }

                MethodBase? called;
                try
                {
                    called = method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (called is MethodInfo { IsGenericMethod: true, Name: "GetRequiredService" or "GetService" } mi && mi.DeclaringType == typeof(ServiceProviderServiceExtensions))
                {
                    yield return mi.GetGenericArguments()[0];
                }
            }
        }
    }

    private static void CheckClosure(IServiceCollection services, IServiceProviderIsService isService, Type type, HashSet<Type> seen, List<string> missing)
    {
        if (!seen.Add(type))
        {
            return;
        }

        var impl = services.LastOrDefault(d => d.ServiceType == type)?.ImplementationType ?? (type.IsClass && !type.IsAbstract ? type : null);
        if (impl is null)
        {
            return; // fábrica ou instância: não dá para inspecionar
        }

        var ctor = impl.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
        foreach (var p in ctor?.GetParameters() ?? [])
        {
            if (p.HasDefaultValue || p.ParameterType.IsGenericType && p.ParameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                continue;
            }

            if (!isService.IsService(p.ParameterType))
            {
                missing.Add($"{impl.Name} precisa de {p.ParameterType.FullName}");
                continue;
            }

            CheckClosure(services, isService, p.ParameterType, seen, missing);
        }
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "BemAqui.Host";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
