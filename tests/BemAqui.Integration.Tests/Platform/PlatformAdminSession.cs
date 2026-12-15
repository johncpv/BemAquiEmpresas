using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Host.Cli;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>Super admin pela CLI, com senha e 2FA confirmados (o mesmo caminho do <see cref="PlatformAuthTests"/>), e o cliente do painel com o cookie dele.</summary>
internal static class PlatformAdminSession
{
    public const string Host = "plataforma.bemaquiapp.com.br";
    private const string Password = "frase longa do super admin";

    public sealed record Admin(string Cookie, TestAuthenticator Authenticator);

    public static HttpClient Client(WebApplicationFactory<Program> factory, string? cookie = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Add("Origin", "https://" + Host);
        client.DefaultRequestHeaders.Add("X-CSRF", "1");
        if (cookie is not null)
        {
            client.DefaultRequestHeaders.Add("Cookie", "__Host-bq_pa=" + cookie);
        }

        return client;
    }

    public static async Task<Admin> CreateAsync(WebApplicationFactory<Program> factory, string catalogConnection)
    {
        var email = "admin-" + Guid.NewGuid().ToString("N")[..12] + "@bemaquiapp.com.br";
        var output = new StringWriter();
        var exit = await CliCommand.RunAsync(["platform-admin", "create", "--email", email], c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = catalogConnection,
            ["DataProtection:CertificatePath"] = TestCertificates.Primary,
            ["DataProtection:CertificatePassword"] = TestCertificates.Password,
            ["DataProtection:AllowKeyRingCreation"] = "false",
        }), output);
        exit.Should().Be(0, output.ToString());
        var link = output.ToString().Split('\n').Single(l => l.Contains("/plataforma/definir-senha?token=", StringComparison.Ordinal)).Trim();
        var token = Uri.UnescapeDataString(link[(link.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
        (await Client(factory).PostAsJsonAsync("/api/v1/platform/auth/set-password", new { token, password = Password })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var challenge = await JsonAsync(await Client(factory).PostAsJsonAsync("/api/v1/platform/auth/login", new { email, password = Password }));
        var setup = await JsonAsync(await Client(factory).PostAsJsonAsync("/api/v1/platform/auth/2fa/setup", new { challenge = challenge.GetProperty("challenge").GetString() }));
        var authenticator = new TestAuthenticator(Base32.Decode(setup.GetProperty("manualKey").GetString()!));
        var confirmed = await Client(factory).PostAsJsonAsync("/api/v1/platform/auth/2fa/confirm", new { challenge = challenge.GetProperty("challenge").GetString(), code = authenticator.Next() });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        var cookie = confirmed.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-bq_pa=", StringComparison.Ordinal)).Split(';')[0]["__Host-bq_pa=".Length..];
        return new Admin(cookie, authenticator);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();
}
