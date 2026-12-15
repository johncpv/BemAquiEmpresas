using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Integration.Tests.Messaging;
using BemAqui.Integration.Tests.Persistence;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Hangfire;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Email;

/// <summary>Mailpit: SMTP real para teste, com API HTTP para ler as mensagens recebidas.</summary>
public sealed class MailpitFixture : IAsyncLifetime
{
    public IContainer Container { get; } = new ContainerBuilder("axllent/mailpit:v1.21")
        .WithPortBinding(1025, assignRandomHostPort: true)
        .WithPortBinding(8025, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/api/v1/info")))
        .Build();

    public int SmtpPort => Container.GetMappedPublicPort(1025);

    public Uri Api => new($"http://{Container.Hostname}:{Container.GetMappedPublicPort(8025)}/api/v1/");

    public async ValueTask InitializeAsync() => await Container.StartAsync();

    public async ValueTask DisposeAsync() => await Container.DisposeAsync();
}

public static class EmailHarness
{
    public static readonly TenantInfo Tenant = new(Guid.CreateVersion7(), "konebras", TenantStatus.Active);

    public static async Task<(ServiceProvider Provider, CapturingJobClient Jobs, FakeTenantDirectory Directory)> CreateAsync(string connection, string smtpHost, int smtpPort)
    {
        var jobs = new CapturingJobClient();
        var directory = new FakeTenantDirectory();
        directory.Tenants.Add(Tenant);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Email:SmtpHost"] = smtpHost,
            ["Email:SmtpPort"] = smtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Email:Security"] = "None",
            ["Email:Timeout"] = "00:00:05",
        }).Build();

        var provider = await TestPersistence.CreateAsync(connection, configure: s =>
        {
            s.AddBemAquiEmail(configuration);
            s.AddBemAquiMessaging(configuration, r => r.AddEmailEvents(), runDispatcher: false);
            s.AddSingleton<IBackgroundJobClient>(jobs);
            s.AddSingleton<ITenantDirectory>(directory);
            s.AddSingleton<ITenantScopeFactory>(sp => new ResolvedScopeFactory(sp));
            s.AddSingleton<ITenantResolver>(new StaticResolver());
            s.AddScoped<TenantContextHolder>();
            s.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContextHolder>());
        });
        return (provider, jobs, directory);
    }

    /// <summary>Empresa real resolvida (INT-12a): a guarda do ambiente de teste e o SMTP dos tenants falham fechados sem ela.</summary>
    public static ResolvedTenant Resolved { get; } = new(Tenant, "WSP", "Konebras", "app.konebras.com.br", "x") { Kind = BemAqui.SharedKernel.TenantKind.Live };

    private sealed class ResolvedScopeFactory(IServiceProvider root) : ITenantScopeFactory
    {
        public Task<AsyncServiceScope> CreateScopeAsync(TenantInfo tenant, CancellationToken cancellationToken = default)
        {
            var scope = root.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContextHolder>().Set(Resolved);
            return Task.FromResult(scope);
        }
    }

    private sealed class StaticResolver : ITenantResolver
    {
        public Task<ResolvedTenant?> ResolveByHostAsync(string host, CancellationToken cancellationToken = default) => Task.FromResult<ResolvedTenant?>(null);

        public Task<ResolvedTenant?> FindByIdAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(tenantId == Tenant.Id ? Resolved : null);

        public void Invalidate()
        {
        }
    }
}
