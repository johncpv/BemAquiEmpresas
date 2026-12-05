using System.Net;
using BemAqui.Host.Health;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace BemAqui.Integration.Tests;

[Collection(PostgresTestGroup.Name)]
public class HostSmokeTests(PostgresFixture postgres)
{
    internal static WebApplicationFactory<Program> Factory(string connectionString, bool allowKeyRingCreation = true) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:Catalog", connectionString);
            b.UseSetting("DataProtection:CertificatePath", TestCertificates.Primary);
            b.UseSetting("DataProtection:CertificatePassword", TestCertificates.Password);
            b.UseSetting("DataProtection:AllowKeyRingCreation", allowKeyRingCreation.ToString());
            b.UseSetting("DataProtection:AutoMigrate", "true");
            b.UseSetting("Catalog:AutoMigrate", "true");
            b.UseSetting("Jobs:ServerEnabled", "false");
            b.UseSetting("RateLimit:Auth:PerIpPerMinute", "100000");
            b.UseSetting("RateLimit:Auth:PerTenantPerMinute", "100000");
            b.UseSetting("RateLimit:Auth:AskPerMinute", "100000");
            b.UseSetting("Health:ClamAv", "false");
            // MKT-00b2: o ambiente de origem das contas de canal é obrigatório fora de Development.
            b.UseSetting("Marketplaces:EnvironmentId", "teste-integracao");
            // DSH-04: com a suíte em paralelo, uma fonte da pauta passa dos 300 ms de produção e vira falha parcial, sumindo com o item que o
            // teste confere. O corte do tempo limite tem teste próprio, com 300 ms (AgendaTests.Fonte_com_falha_ou_atraso...).
            b.UseSetting("Agenda:SourceTimeoutMs", "5000");
            b.UseSetting("Storage:Root", Path.Combine(Path.GetTempPath(), "bemaqui-test-files"));
            b.UseSetting("Auth:SigningKey", BemAqui.Integration.Tests.Tenancy.TestTokens.SigningKeyBase64);
            // INT-06a-2 CA 26: as linhas de aplicativo de teste (teste-*, outro-*) têm definição; sem ela, o token responde 401.
            b.ConfigureTestServices(LegacyTestAppDefinitions.Register);
        });

    [Fact]
    public async Task Testcontainers_sobe_PostgreSQL_17()
    {
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        connection.PostgreSqlVersion.Major.Should().Be(17);
    }

    [Fact]
    public async Task Health_responde_200_com_banco_disponivel()
    {
        await using var factory = Factory(postgres.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);
        var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        live.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Host_sobe_com_o_servidor_de_jobs_e_cria_o_schema_do_Hangfire_no_catalogo()
    {
        var db = await postgres.CreateDatabaseAsync("host_jobs");
        await using var factory = Factory(db).WithWebHostBuilder(b => b.UseSetting("Jobs:ServerEnabled", "true"));
        using var client = factory.CreateClient();

        // O servidor de jobs aparece no primeiro heartbeat: o ready fica 503 até lá.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        HttpStatusCode status;
        do
        {
            status = (await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode;
        }
        while (status != HttpStatusCode.OK && watch.Elapsed < TimeSpan.FromSeconds(20) && await Task.Delay(300).ContinueWith(_ => true));

        status.Should().Be(HttpStatusCode.OK);

        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'hangfire'", connection);
        ((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().Be(1);
    }

    [Fact]
    public async Task Host_nao_sobe_sem_o_key_ring()
    {
        var db = await postgres.CreateDatabaseAsync("host_sem_keys");
        await using var factory = Factory(db, allowKeyRingCreation: false);

        var subir = () => factory.CreateClient();

        subir.Should().Throw<InvalidOperationException>().WithMessage("*Key ring*vazio*");
    }

    [Fact]
    public async Task Health_check_do_catalogo_acusa_banco_indisponivel()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Catalog"] = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2" })
            .Build();

        var result = await new PostgresHealthCheck(configuration).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        result.Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task OpenApi_nao_e_exposto_fora_de_desenvolvimento()
    {
        await using var factory = Factory(postgres.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative), TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
