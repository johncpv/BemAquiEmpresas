using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.Conecta;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>
/// INT-05: Plataforma → Conecta. O Conecta é falso, mas faz o que o de verdade faz: busca a prova de domínio no host da empresa (rota anônima do
/// ERP, uso único) e confere o HMAC antes de devolver só o SHA-256 do segredo. O <c>/oauth/token</c> passa a aceitar o segredo registrado.
/// </summary>
public partial class PlatformAuthTests
{
    private const string TenantHost = "a.localhost";

    /// <summary>Conecta falso: prova de domínio de verdade no ERP de teste, segredo que nunca sai daqui.</summary>
    private sealed class FakeConecta : IConectaRegistrationClient
    {
        public Func<string, HttpClient> TenantClient { get; set; } = _ => throw new InvalidOperationException();
        public string Secret { get; private set; } = "segredo-registrado-" + Guid.NewGuid().ToString("N");
        public Guid EnvironmentId { get; set; } = Guid.NewGuid();
        public bool ConfirmDown { get; set; }
        public int RegisterCalls;
        public string? LastProofId;
        public HttpStatusCode SecondProofStatus;
        public HttpStatusCode OtherHostProofStatus;

        public void NewSecret() => Secret = "segredo-rotacionado-" + Guid.NewGuid().ToString("N");

        public async Task<ConectaCall<ConectaRegisterResponse>> RegisterAsync(string url, ConectaRegisterRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref RegisterCalls);
            LastProofId = request.ProofId;
            OtherHostProofStatus = (await TenantClient("b.localhost").GetAsync("/api/v1/public/conecta-registration/" + request.ProofId, cancellationToken)).StatusCode;
            var proof = await TenantClient(request.Host).GetAsync("/api/v1/public/conecta-registration/" + request.ProofId, cancellationToken);
            SecondProofStatus = (await TenantClient(request.Host).GetAsync("/api/v1/public/conecta-registration/" + request.ProofId, cancellationToken)).StatusCode;
            if (proof.StatusCode != HttpStatusCode.OK)
            {
                return ConectaCall<ConectaRegisterResponse>.Failed("domain_proof_failed");
            }

            var binding = (await proof.Content.ReadFromJsonAsync<Dictionary<string, string>>(cancellationToken))!["binding"];
            if (binding != ConectaRegistrationRules.Binding(request.Code, request.ProofId, request.Host))
            {
                return ConectaCall<ConectaRegisterResponse>.Failed("domain_proof_failed");
            }

            return new ConectaCall<ConectaRegisterResponse>(new ConectaRegisterResponse(EnvironmentId, "conecta",
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Secret))), "token-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddMinutes(10),
                "https://app.conecta.bemaquiapp.com.br/integracoes/bemaqui-empresas/retorno", "https://app.conecta.bemaquiapp.com.br/integracoes/bemaqui-empresas/conectar",
                "https://api.atende.bemaquiapp.com.br/api/v1/erp-integration/events"), null);
        }

        public Task<ConectaCall<bool>> ConfirmAsync(string url, Guid environmentId, string confirmToken, CancellationToken cancellationToken) =>
            Task.FromResult(ConfirmDown ? ConectaCall<bool>.Failed("unreachable") : new ConectaCall<bool>(true, null));
    }

    private WebApplicationFactory<Program> ConectaFactory => tenancy.Shared("int05-conecta", b =>
    {
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.ConfigureTestServices(s =>
        {
            s.AddSingleton(tenancy.State<FakeConecta>());
            s.AddScoped<IConectaRegistrationClient>(sp => sp.GetRequiredService<FakeConecta>());
        });
    });

    private FakeConecta Conecta
    {
        get
        {
            var fake = tenancy.State<FakeConecta>();
            fake.TenantClient = host =>
            {
                var client = ConectaFactory.CreateClient();
                client.DefaultRequestHeaders.Host = host;
                return client;
            };
            return fake;
        }
    }

    /// <summary>O anti-replay do 2FA não aceita o mesmo passo duas vezes: entre duas ações do mesmo teste, zera o último passo aceito.</summary>
    private async Task ResetTotpStepAsync(Admin admin)
    {
        await using var connection = new NpgsqlConnection(tenancy.CatalogConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("UPDATE catalog.platform_admins SET totp_last_step = NULL WHERE normalized_email = @e", connection);
        command.Parameters.AddWithValue("e", admin.Email.ToLowerInvariant());
        await command.ExecuteNonQueryAsync();
        admin.Authenticator.Forget();
    }

    /// <summary>Próximo código do 2FA do admin: passo maior que o último usado e dentro da janela do servidor, longe da virada de 30 s (ver <see cref="TestAuthenticator"/>).</summary>
    private static string Code(Admin admin) => admin.Authenticator.Next();

    /// <summary>Resposta do <c>/oauth/token</c> com o <c>client_secret_basic</c> informado: <c>invalid_client</c> = segredo recusado.</summary>
    private async Task<string?> TokenErrorAsync(string secret)
    {
        var client = ConectaFactory.CreateClient();
        client.DefaultRequestHeaders.Host = TenantHost;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("conecta:" + Uri.EscapeDataString(secret))));
        var response = await client.PostAsync("/api/v1/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = "codigo-inexistente", ["redirect_uri"] = "https://app.conecta.bemaquiapp.com.br/integracoes/bemaqui-empresas/retorno",
            ["code_verifier"] = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk",
        }));
        var body = await JsonAsync(response);
        return body.TryGetProperty("error", out var error) ? error.GetString() : "http-" + (int)response.StatusCode + " " + body.GetRawText();
    }

    /// <summary>O /oauth/token exige o módulo conecta liberado (ADR 0053 §12): liberado por exceção no tenant A, como nos testes da INT-01.</summary>
    private async Task ReleaseConectaAsync()
    {
        await using var scope = ConectaFactory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id, [new ModuleReleaseChange("conecta", true)], null, null))
            .IsSuccess.Should().BeTrue();
        ConectaFactory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    /// <summary>Aquece o host antes de gerar o código do 2FA: o host de teste sobe a frio (~60 s) no primeiro request e o código (janela de 30 s) vence enquanto espera. Gere o código só depois disto e logo antes do POST.</summary>
    private async Task WarmUpAsync(Admin admin)
    {
        using var warm = await PlatformClient(admin.Cookie).GetAsync("/health/live");
    }

    private HttpClient PlatformClient(string cookie) => WithCookie(Client(factory: ConectaFactory), cookie);

    [Fact]
    public void Binding_e_codigo_iguais_aos_do_Conecta()
    {
        // Vetor fixo, o mesmo do teste do Conecta (ErpEnvironmentTests).
        ConectaRegistrationRules.Binding("ABCD-EFGH-JKMN", "proof", "app.konebras.com.br").Should().Be("c702b9cecb6ab38906b86c2d82ddeb32b7f6df2f0444cfcda141999b36c21b8e");
        ConectaRegistrationRules.NormalizeCode(" abcdefghjkmn ").Should().Be("ABCD-EFGH-JKMN");
        ConectaRegistrationRules.NormalizeCode("ABCD-EFGH-JKM0").Should().BeNull();
        ConectaRegistrationRules.CheckUrl("https://app.conecta.bemaquiapp.com.br/x", ".bemaquiapp.com.br").Should().BeNull();
        ConectaRegistrationRules.CheckUrl("http://app.conecta.bemaquiapp.com.br/x", ".bemaquiapp.com.br").Should().NotBeNull();
        ConectaRegistrationRules.CheckUrl("https://app.conecta.bemaquiapp.com.br:8443/x", ".bemaquiapp.com.br").Should().NotBeNull();
        ConectaRegistrationRules.CheckUrl("https://bemaquiapp.com.br.evil.com/x", ".bemaquiapp.com.br").Should().NotBeNull();
    }

    [Fact]
    public void Hashes_aceitos_e_precedencia_da_variavel()
    {
        var now = DateTimeOffset.UtcNow;
        var registration = new ConectaRegistration { Host = "a.localhost", RegisteredAt = now };
        registration.Receive(new string('1', 64), "cifra", now.AddMinutes(10), "https://x.bemaquiapp.com.br/c", "https://x.bemaquiapp.com.br/r", "https://y.bemaquiapp.com.br/e", now);
        registration.AcceptedHashes(now).Should().Equal(new string('1', 64));
        registration.Confirm(now);
        registration.Receive(new string('2', 64), "cifra", now.AddMinutes(10), "https://x.bemaquiapp.com.br/c", "https://x.bemaquiapp.com.br/r", "https://y.bemaquiapp.com.br/e", now);
        registration.AcceptedHashes(now).Should().BeEquivalentTo([new string('1', 64), new string('2', 64)], "na rotação, o atual e o pendente valem");
        registration.Confirm(now);
        registration.AcceptedHashes(now.AddMinutes(5)).Should().BeEquivalentTo([new string('2', 64), new string('1', 64)], "o anterior vale 10 min");
        registration.AcceptedHashes(now.AddMinutes(11)).Should().Equal(new string('2', 64));
        registration.Revoke(null, now);
        registration.AcceptedHashes(now).Should().BeEmpty();

        // Revisão B1: depois do ConfirmBefore, o pendente só vale no primeiro registro; na rotação vencida, só o atual.
        var first = new ConectaRegistration { Host = "b.localhost", RegisteredAt = now };
        first.Receive(new string('5', 64), "cifra", now.AddMinutes(10), "https://x.bemaquiapp.com.br/c", "https://x.bemaquiapp.com.br/r", "https://y.bemaquiapp.com.br/e", now);
        first.AcceptedHashes(now.AddMinutes(11)).Should().Equal(new string('5', 64));
        first.ConfirmationExpired(now.AddMinutes(11)).Should().BeTrue();
        first.Confirm(now);
        first.Receive(new string('6', 64), "cifra", now.AddMinutes(10), "https://x.bemaquiapp.com.br/c", "https://x.bemaquiapp.com.br/r", "https://y.bemaquiapp.com.br/e", now);
        first.AcceptedHashes(now.AddMinutes(9)).Should().BeEquivalentTo([new string('5', 64), new string('6', 64)]);
        first.AcceptedHashes(now.AddMinutes(11)).Should().Equal(new string('5', 64));

        var configured = new ConnectedAppOptions { StartUrl = "https://var/c", RedirectUris = ["https://var/r"], ClientSecretHash = new string('3', 64) };
        var merged = ConnectedAppOptions.Merge(configured, new ConectaRegistrationSnapshot([new string('4', 64)], "https://reg/c", "https://reg/r", "https://reg/e"));
        merged.StartUrl.Should().Be("https://var/c", "a variável tem precedência (CA 18)");
        merged.RedirectUris.Should().Equal("https://var/r");
        merged.RegisteredSecretHashes.Should().Equal(new string('4', 64));
        ConnectedAppOptions.Merge(new ConnectedAppOptions(), new ConectaRegistrationSnapshot([new string('4', 64)], "https://reg/c", "https://reg/r", null)).IsConfigured.Should().BeTrue();
    }

    [Fact]
    public async Task Registro_com_2FA_e_prova_de_dominio_faz_o_oauth_aceitar_o_segredo_e_revogar_recusa()
    {
        await ReleaseConectaAsync();
        var admin = await AdminWithSessionAsync();
        var conecta = Conecta;
        conecta.EnvironmentId = Guid.NewGuid();
        conecta.ConfirmDown = false;
        conecta.NewSecret();
        (await TokenErrorAsync(conecta.Secret)).Should().Be("invalid_client", "antes do registro o segredo não vale");

        // 2FA errado: nada é chamado no Conecta.
        var calls = conecta.RegisterCalls;
        var wrong = await PlatformClient(admin.Cookie).PostAsJsonAsync("/api/v1/platform/conecta/registrations", new { host = TenantHost, code = "ABCD-EFGH-JKMN", totpCode = "000000" });
        wrong.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        conecta.RegisterCalls.Should().Be(calls);

        await WarmUpAsync(admin);
        var registered = await PlatformClient(admin.Cookie).PostAsJsonAsync("/api/v1/platform/conecta/registrations", new { host = TenantHost, code = "abcd-efgh-jkmn", totpCode = Code(admin) });
        registered.StatusCode.Should().Be(HttpStatusCode.OK, await registered.Content.ReadAsStringAsync());
        var row = await JsonAsync(registered);
        row.GetProperty("status").GetString().Should().Be("Active");
        conecta.SecondProofStatus.Should().Be(HttpStatusCode.NotFound, "a prova é de uso único");
        conecta.OtherHostProofStatus.Should().Be(HttpStatusCode.NotFound, "a prova é presa ao host");

        (await TokenErrorAsync(conecta.Secret)).Should().NotBe("invalid_client", "o segredo registrado autentica o Conecta (CA 17)");
        (await TokenErrorAsync("segredo-errado")).Should().Be("invalid_client");

        var page = await JsonAsync(await PlatformClient(admin.Cookie).GetAsync("/api/v1/platform/conecta"));
        page.GetProperty("registered").GetBoolean().Should().BeTrue();
        page.GetRawText().Should().NotContain(conecta.Secret).And.NotContain("token-");

        await ResetTotpStepAsync(admin);
        var id = row.GetProperty("id").GetGuid();
        var revoked = await PlatformClient(admin.Cookie).PostAsJsonAsync($"/api/v1/platform/conecta/registrations/{id}/revoke", new { totpCode = Code(admin) });
        revoked.StatusCode.Should().Be(HttpStatusCode.OK);
        (await TokenErrorAsync(conecta.Secret)).Should().Be("invalid_client", "revogado, o segredo deixa de valer na hora nesta instância");
    }

    /// <summary>Diagnóstico para o log quando o 2FA do admin é recusado (a causa da recusa ainda não está provada): estado do anti-replay no banco, passo local e uma 2ª tentativa com código novo.</summary>
    private async Task<string> TotpDiagnosisAsync(Admin admin, string code)
    {
        await using var connection = new NpgsqlConnection(tenancy.CatalogConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT totp_last_step, access_failed_count, lockout_end, totp_enabled, totp_secret_cipher IS NOT NULL FROM catalog.platform_admins WHERE normalized_email = @e", connection);
        command.Parameters.AddWithValue("e", admin.Email.ToLowerInvariant());
        await using var reader = await command.ExecuteReaderAsync();
        var row = await reader.ReadAsync()
            ? FormattableString.Invariant($"last_step={(reader.IsDBNull(0) ? "null" : reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture))} failed={reader.GetInt32(1)} lockout={(reader.IsDBNull(2) ? "null" : reader.GetValue(2).ToString())} enabled={reader.GetBoolean(3)} cipher={reader.GetBoolean(4)}")
            : "admin sem linha";
        await reader.DisposeAsync();
        var now = DateTimeOffset.UtcNow;
        var retry = await PlatformClient(admin.Cookie).PostAsJsonAsync("/api/v1/platform/conecta/registrations", new { host = TenantHost, code = "WXYZ-2345-6789", totpCode = Code(admin) });
        var local = Totp.Match(admin.Secret, code, now);
        return FormattableString.Invariant($"\n[diagnostico 2FA] {row}; passo_local={Totp.StepAt(now)} casa_local={(local is null ? "nao" : local.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}; 2a_tentativa={(int)retry.StatusCode}");
    }

    [Fact]
    public async Task Confirmacao_perdida_aceita_o_pendente_e_confirmar_de_novo_ativa()
    {
        await ReleaseConectaAsync();
        var admin = await AdminWithSessionAsync();
        var conecta = Conecta;
        conecta.EnvironmentId = Guid.NewGuid();
        conecta.NewSecret();
        conecta.ConfirmDown = true;

        await WarmUpAsync(admin);
        var totp = Code(admin);
        var registered = await PlatformClient(admin.Cookie).PostAsJsonAsync("/api/v1/platform/conecta/registrations", new { host = TenantHost, code = "WXYZ-2345-6789", totpCode = totp });
        var body = await registered.Content.ReadAsStringAsync();
        registered.StatusCode.Should().Be(HttpStatusCode.OK, registered.IsSuccessStatusCode ? body : body + await TotpDiagnosisAsync(admin, totp));
        var row = await JsonAsync(registered);
        row.GetProperty("status").GetString().Should().Be("Pending");
        (await TokenErrorAsync(conecta.Secret)).Should().NotBe("invalid_client", "o pendente já vale: o Conecta pode ter trocado (CA 16)");

        conecta.ConfirmDown = false;
        var confirmed = await PlatformClient(admin.Cookie).PostAsync($"/api/v1/platform/conecta/registrations/{row.GetProperty("id").GetGuid()}/confirm", null);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(confirmed)).GetProperty("status").GetString().Should().Be("Active");
    }

    [Fact]
    public async Task Prova_desconhecida_responde_404_sem_binding()
    {
        var client = ConectaFactory.CreateClient();
        client.DefaultRequestHeaders.Host = TenantHost;
        var response = await client.GetAsync("/api/v1/public/conecta-registration/" + OpaqueToken.New());
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("binding");
    }
}
