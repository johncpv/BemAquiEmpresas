using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Application;
using BemAqui.Finance.Application;
using BemAqui.Host.Cli;
using BemAqui.Parties.Contracts;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// O <c>tenant provision</c> do CLI roda os pacotes de seed dos perfis, que resolvem serviços de outros módulos pelo escopo do tenant. Faltou o
/// <c>AddBemAquiLookups</c> na composição do CLI e o seed do varejo caiu em "Unable to resolve IIbgeLookup" (provisionamento da demo, 16/12).
/// Este teste monta o provedor do CLI e resolve o que os pacotes usam, sem banco.
/// </summary>
public class CliSeedServicesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Provedor_do_CLI_resolve_os_servicos_dos_pacotes_de_seed(bool demo)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Catalog"] = "Host=localhost;Database=catalog", ["DataProtection:GenerateDevelopmentCertificate"] = "true" })
            .Build();
        var services = new ServiceCollection();
        CliCommand.AddCliServices(services, configuration, new TestEnvironment(), demo);
        using var provider = services.BuildServiceProvider();
        provider.GetServices<IProfileSeedPackage>().Should().NotBeEmpty();

        // Sem banco não dá para instanciar (o TenantDbContext exige escopo de tenant): confere que todo construtor, em cadeia, tem o que resolver.
        var missing = new List<string>();
        foreach (var root in new[] { typeof(BemAqui.Parties.Application.PartiesContract), typeof(RetailFinanceSeed), typeof(CatalogDefaults) })
        {
            CheckClosure(services, provider.GetRequiredService<IServiceProviderIsService>(), root, [], missing);
        }

        missing.Should().BeEmpty("a composição do CLI precisa registrar tudo que os pacotes de seed dos perfis resolvem");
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
