using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Observability;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>
/// INT-11: Plataforma → Aplicativos parceiros. Cadastro, situação, credencial por ambiente e liberação por empresa, pelas rotas da plataforma com o 2FA de
/// verdade. O lado do tenant (revogar na retirada, avisar os Proprietários) roda no banco real do tenant A; o banco do tenant "cai" por um interruptor no
/// contrato <see cref="IPartnerAppTenantOps"/>. Jobs e logs são capturados para provar que nem o segredo nem o hash vazam.
/// </summary>
public partial class PlatformAuthTests
{
    private const string PartnerApps = "/api/v1/platform/partner-apps";

    /// <summary>Banco do tenant fora do ar para a retirada (CA 18 b).</summary>
    public sealed class PartnerOpsSwitch
    {
        private volatile bool _down;

        public bool Down
        {
            get => _down;
            set => _down = value;
        }

        /// <summary>Chamado no começo de cada revogação (B2: prova a ordem entre o job agendado e a tentativa no pedido).</summary>
        public Action<string>? BeforeRevoke { get; set; }
    }

    private sealed class SwitchableOps(IPartnerAppTenantOps inner, PartnerOpsSwitch state) : IPartnerAppTenantOps
    {
        public Task<PartnerAppTenantUsage> UsageAsync(string clientId, CancellationToken cancellationToken = default) => inner.UsageAsync(clientId, cancellationToken);

        public Task<int> RevokeForWithdrawalAsync(string clientId, DateTimeOffset cutoff, CancellationToken cancellationToken = default)
        {
            state.BeforeRevoke?.Invoke(clientId);
            return state.Down ? throw new InvalidOperationException("banco do tenant fora do ar") : inner.RevokeForWithdrawalAsync(clientId, cutoff, cancellationToken);
        }

        public Task NotifyOwnersAsync(string clientId, PartnerAppNotice notice, DateTimeOffset at, string? previousName, CancellationToken cancellationToken = default) =>
            inner.NotifyOwnersAsync(clientId, notice, at, previousName, cancellationToken);
    }

    /// <summary>Jobs enfileirados: tipo e argumentos (para rodar na mão e para procurar segredo).</summary>
    public sealed class PartnerJobs : IBackgroundJobClient
    {
        public ConcurrentQueue<Job> Created { get; } = new();

        public string Create(Job job, IState state)
        {
            Created.Enqueue(job);
            return Created.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public bool ChangeState(string jobId, IState state, string expectedState) => true;
    }

    private WebApplicationFactory<Program> PartnerFactory => tenancy.Shared("int11-parceiros", b =>
    {
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IBackgroundJobClient>();
            s.AddSingleton<IBackgroundJobClient>(tenancy.State<PartnerJobs>());
            s.AddSingleton<ILogEventSink>(tenancy.State<MemorySink>());
            s.Replace(ServiceDescriptor.Scoped<IPartnerAppTenantOps>(sp =>
                new SwitchableOps(ActivatorUtilities.CreateInstance<PartnerAppTenantOps>(sp), tenancy.State<PartnerOpsSwitch>())));
            // INT-17: a evidência do checklist vem das empresas de teste; o teste fixa a evidência por aplicativo (sem empresa de teste provisionada).
            s.Replace(ServiceDescriptor.Scoped<IPartnerAppEvidenceCollector>(sp =>
                new FixedEvidenceCollector(ActivatorUtilities.CreateInstance<SandboxPartnerEvidenceCollector>(sp), tenancy.State<PartnerEvidenceSwitch>())));
        });
    });

    private HttpClient PartnerClient(Admin admin) => WithCookie(Client(factory: PartnerFactory), admin.Cookie);

    /// <summary>Um código de 2FA que ainda não foi usado (o anti-replay não aceita o mesmo passo duas vezes).</summary>
    private async Task<string> FreshCodeAsync(Admin admin)
    {
        // Aquece o host antes de gerar o código: no host frio o 1º request demora e o código (janela de 30 s) venceria.
        using (await PartnerClient(admin).GetAsync("/health/live")) { }
        await ResetTotpStepAsync(admin);
        return Code(admin);
    }

    /// <summary>Zera o contador de falhas e o bloqueio do super admin (a varredura de 2FA erra o código de propósito em toda rota).</summary>
    private async Task ResetStepUpFailuresAsync(string email)
    {
        await using var connection = new Npgsql.NpgsqlConnection(tenancy.CatalogConnection);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "UPDATE catalog.platform_admins SET access_failed_count = 0, lockout_end = NULL WHERE normalized_email = @e", connection);
        command.Parameters.AddWithValue("e", email.ToLowerInvariant());
        await command.ExecuteNonQueryAsync();
    }

    private static string NewClientId() => "exemplo-" + Guid.NewGuid().ToString("N")[..8];

    private static object Input(string clientId, string? name = null, string[]? scopes = null) => new
    {
        clientId,
        name = name ?? "Aplicativo Exemplo " + clientId[^8..],
        description = "Aplicativo de teste.",
        technicalContactName = "Contato Técnico",
        technicalContactEmail = "contato@exemplo.test",
        technicalContactPhone = (string?)null,
        startUrl = "https://" + clientId + ".test/iniciar",
        redirectUris = new[] { "https://" + clientId + ".test/cb" },
        webhookUrl = string.Empty,
        requiresPairing = false,
        allowedScopes = scopes ?? ["parties.view"],
        eventTypes = Array.Empty<string>(),
    };

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;

    private static async Task<JsonElement> DetailAsync(HttpClient client, string clientId) => await OkAsync(await client.GetAsync($"{PartnerApps}/{clientId}"));

    private static async Task<HttpResponseMessage> MoveAsync(HttpClient client, string clientId, string to, string? reason = null, string? totpCode = null) =>
        await client.PostAsJsonAsync($"{PartnerApps}/{clientId}/transitions",
            new { to, reason, totpCode, version = (await DetailAsync(client, clientId)).GetProperty("version").GetUInt32() });

    /// <summary>Cadastro → Em teste → credencial de teste → Em homologação → Homologado, pela API. Devolve o segredo de teste.</summary>
    private async Task<string> HomologatedAsync(Admin admin, string clientId)
    {
        var client = PartnerClient(admin);
        await OkAsync(await client.PostAsJsonAsync(PartnerApps, Input(clientId)));
        await OkAsync(await MoveAsync(client, clientId, "Testing"));
        var test = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{clientId}/credentials/test/generate", new { totpCode = await FreshCodeAsync(admin) }));
        await OkAsync(await MoveAsync(client, clientId, "Certifying"));
        await ChecklistDoneAsync(client, clientId);
        await OkAsync(await MoveAsync(client, clientId, "Homologated", "Fluxo de conexão conferido.", await FreshCodeAsync(admin)));
        return test.GetProperty("secret").GetString()!;
    }

    private async Task ReleaseModuleAsync(Guid tenantId, bool released)
    {
        await using var scope = PartnerFactory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenantId, [new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, released)], null, null))
            .IsSuccess.Should().BeTrue();
        PartnerFactory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private async Task<AsyncServiceScope> TenantScopeAsync(Guid tenantId)
    {
        var info = (await PartnerFactory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenantId))!;
        return await PartnerFactory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> TenantQueryAsync<T>(Guid tenantId, Func<IIdentityDb, Task<T>> query)
    {
        await using var scope = await TenantScopeAsync(tenantId);
        return await query(scope.ServiceProvider.GetRequiredService<IIdentityDb>());
    }

    private async Task<T> CatalogQueryAsync<T>(Func<CatalogDbContext, Task<T>> query)
    {
        await using var scope = PartnerFactory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<CatalogDbContext>());
    }

    /// <summary>Conexão e token gravados direto no tenant (como o "Conectar" faria), mais um código de autorização e uma intenção pendentes.</summary>
    private async Task<(Guid ConnectionId, HttpClient Api)> ConnectPartnerAsync(Guid tenantId, string host, string clientId)
    {
        await PartnerFactory.Services.GetRequiredService<IPartnerAppCatalog>().RefreshAsync();
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await TenantScopeAsync(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
        var (owner, _) = await tenancy.SeedUserAsync(tenantId == tenancy.TenantA.Id ? tenancy.TenantA : tenancy.TenantB, "int11" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        db.UserGroups.Add(new UserGroup { UserId = owner, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
        var connection = AppConnection.Create(app.Id, owner, ["parties.view"], "Loja de teste", now);
        db.AppConnections.Add(connection);
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        db.AppAuthorizationCodes.Add(new AppAuthorizationCode
        {
            CodeHash = OpaqueToken.Hash(OpaqueToken.New()), AppId = app.Id, UserId = owner, RedirectUri = "https://" + clientId + ".test/cb", CodeChallenge = new string('a', 43),
            Scopes = ["parties.view"], CreatedAt = now, ExpiresAt = now + AppAuthorizationCode.Lifetime,
        });
        db.AppConnectIntents.Add(new AppConnectIntent { IntentHash = OpaqueToken.Hash(OpaqueToken.New()), UserId = owner, AppId = app.Id, CreatedAt = now, ExpiresAt = now + AppConnectIntent.Lifetime });
        await db.SaveChangesAsync();
        var api = PartnerFactory.CreateClient();
        api.DefaultRequestHeaders.Host = host;
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (connection.Id, api);
    }

    /// <summary>A linha do aplicativo no tenant, como o primeiro "Conectar" grava: sem ela o cliente não autentica (INT-06a-2 CA 13).</summary>
    private async Task EnsureAppRowAsync(Guid tenantId, string clientId)
    {
        await PartnerFactory.Services.GetRequiredService<IPartnerAppCatalog>().RefreshAsync();
        await using var scope = await TenantScopeAsync(tenantId);
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
    }

    private HttpClient PartnerBasic(string host, string clientId, string secret)
    {
        var client = PartnerFactory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + secret)));
        return client;
    }

    /// <summary>Renovação com token inexistente: 400 = o cliente autenticou; 401 = <c>invalid_client</c>.</summary>
    private static async Task<HttpStatusCode> PartnerRefreshAsync(HttpClient client) => (await client.PostAsync("/api/v1/oauth/token",
        new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", AppClaims.RefreshPrefix + "inexistente")]))).StatusCode;

    private async Task RunJobsAsync<TJob>(Func<Job, bool>? where = null)
    {
        var jobs = tenancy.State<PartnerJobs>();
        foreach (var job in jobs.Created.Where(j => j.Type == typeof(TJob) && (where?.Invoke(j) ?? true)).ToList())
        {
            var instance = ActivatorUtilities.CreateInstance<TJob>(PartnerFactory.Services)!;
            await (Task)job.Method.Invoke(instance, [.. job.Args.Take(job.Args.Count - 1), CancellationToken.None])!;
        }
    }

    private static bool JobOf(Job job, string clientId) => job.Args.Any(a => a?.ToString()?.Contains(clientId, StringComparison.Ordinal) == true);

    [Fact]
    public void Situacoes_credenciais_e_logo_seguem_as_regras_da_story()
    {
        // CA 10: mudanças permitidas, o 2FA e o motivo.
        PartnerAppLifecycle.Transitions.Select(t => (t.From, t.To, t.RequiresStepUp, t.RequiresReason)).Should().BeEquivalentTo(new[]
        {
            (PartnerAppStatus.Draft, PartnerAppStatus.Testing, false, false),
            (PartnerAppStatus.Testing, PartnerAppStatus.Certifying, false, false),
            (PartnerAppStatus.Certifying, PartnerAppStatus.Homologated, true, true),
            (PartnerAppStatus.Certifying, PartnerAppStatus.Testing, false, true),
            (PartnerAppStatus.Testing, PartnerAppStatus.Draft, true, true),
            (PartnerAppStatus.Certifying, PartnerAppStatus.Draft, true, true),
            (PartnerAppStatus.Homologated, PartnerAppStatus.Suspended, true, true),
            (PartnerAppStatus.Suspended, PartnerAppStatus.Homologated, true, true),
        });
        PartnerAppLifecycle.CanMove(PartnerAppStatus.Homologated, PartnerAppStatus.Draft).Should().BeNull();
        PartnerAppLifecycle.CanRelease(PartnerAppStatus.Certifying, testTenant: false).Should().BeFalse();
        PartnerAppLifecycle.CanRelease(PartnerAppStatus.Certifying, testTenant: true).Should().BeTrue();
        PartnerAppLifecycle.CanRelease(PartnerAppStatus.Suspended, testTenant: true).Should().BeFalse();
        PartnerAppLifecycle.CanGenerate(PartnerAppStatus.Certifying, PartnerAppEnvironment.Production).Should().BeFalse();
        PartnerAppLifecycle.CanGenerate(PartnerAppStatus.Draft, PartnerAppEnvironment.Test).Should().BeFalse();
        PartnerAppLifecycle.CanRotate(PartnerAppStatus.Suspended).Should().BeTrue("trocar na suspensão é o caminho depois de um vazamento");

        // CA 12: 256 bits, prefixo por ambiente, hash no formato que o OAuth confere.
        var secret = PartnerAppSecretFormat.New(PartnerAppEnvironment.Production);
        secret.Should().StartWith("bqa_live_");
        Base64UrlDecode(secret["bqa_live_".Length..]).Should().HaveCount(32);
        PartnerAppSecretFormat.New(PartnerAppEnvironment.Test).Should().StartWith("bqa_test_");
        OAuthRules.SecretMatches(secret, PartnerAppSecretFormat.Hash(secret)).Should().BeTrue();
        PartnerAppSecretFormat.Label(Guid.Parse("0193b9a1-0000-7000-8000-00000000abcd")).Should().Be("abcd");

        // CA 8: assinatura e dimensões; bytes depois do fim, PNG animado, GIF e SVG recusados.
        var png = Png(16, 16);
        PartnerAppLogoRules.Detect(png).Should().Be("image/png");
        PartnerAppLogoRules.Detect([.. png, 0x00]).Should().BeNull("bytes depois do IEND");
        PartnerAppLogoRules.Detect(Png(2000, 10)).Should().BeNull("mais de 1024 px");
        PartnerAppLogoRules.Detect(Png(16, 16, animated: true)).Should().BeNull("PNG animado");
        PartnerAppLogoRules.Detect("GIF89a"u8.ToArray()).Should().BeNull();
        PartnerAppLogoRules.Detect("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray()).Should().BeNull();
        PartnerAppLogoRules.Detect(Jpeg(32, 32)).Should().Be("image/jpeg");
        PartnerAppLogoRules.Detect([.. Jpeg(32, 32), 0x41]).Should().BeNull("bytes depois do FFD9");
    }

    private static byte[] Base64UrlDecode(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));

    private static byte[] Png(int width, int height, bool animated = false)
    {
        static byte[] Chunk(string type, byte[] data)
        {
            var bytes = new List<byte>();
            bytes.AddRange(BitConverter.GetBytes(data.Length).Reverse());
            bytes.AddRange(Encoding.ASCII.GetBytes(type));
            bytes.AddRange(data);
            bytes.AddRange(new byte[4]); // CRC não é conferido pela detecção
            return [.. bytes];
        }

        var ihdr = new List<byte>();
        ihdr.AddRange(BitConverter.GetBytes(width).Reverse());
        ihdr.AddRange(BitConverter.GetBytes(height).Reverse());
        ihdr.AddRange(new byte[] { 8, 6, 0, 0, 0 });
        var file = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        file.AddRange(Chunk("IHDR", [.. ihdr]));
        if (animated)
        {
            file.AddRange(Chunk("acTL", new byte[8]));
        }

        file.AddRange(Chunk("IDAT", new byte[] { 0x78, 0x9C, 0x03, 0x00 }));
        file.AddRange(Chunk("IEND", []));
        return [.. file];
    }

    private static byte[] Jpeg(int width, int height) =>
    [
        0xFF, 0xD8,
        0xFF, 0xC0, 0x00, 0x0B, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x01, 0x01, 0x11, 0x00,
        0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00,
        0x12, 0x34,
        0xFF, 0xD9,
    ];

    /// <summary>
    /// CA 5, 6, 10, 12, 13, 15, 16 e 23 de ponta a ponta: cadastro recusado e aceito, homologação, credencial de produção que autentica na empresa liberada, troca
    /// com 24 h e no máximo dois vivos, revogação imediata. No fim, o segredo e o hash não aparecem em leitura, auditoria (catálogo e tenant), log nem job.
    /// </summary>
    [Fact]
    public async Task Do_cadastro_a_empresa_com_credencial_que_autentica_e_segredo_que_nunca_vaza()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        await ReleaseModuleAsync(tenancy.TenantA.Id, true);

        // CA 6: escopo proibido derruba a gravação inteira; client_id reservado também; nada é gravado.
        var refused = await OkAsync(await client.PostAsJsonAsync(PartnerApps, Input(id, scopes: ["parties.view", "settings.edit"])), HttpStatusCode.UnprocessableEntity);
        refused.GetRawText().Should().Contain("O escopo settings.edit não pode ser dado a aplicativo parceiro.");
        (await client.PostAsJsonAsync(PartnerApps, Input("conecta-x" + id[^4..]))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.GetAsync($"{PartnerApps}/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var created = await OkAsync(await client.PostAsJsonAsync(PartnerApps, Input(id)));
        created.GetProperty("status").GetString().Should().Be("Draft");
        created.GetProperty("nextStep").GetString().Should().Be("Testing");
        (await client.PostAsJsonAsync(PartnerApps, Input(id))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "client_id único");
        (await client.PostAsJsonAsync(PartnerApps, Input(NewClientId(), name: created.GetProperty("name").GetString()!.ToUpperInvariant())))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "nome único sem diferenciar caixa");

        // CA 10 e 12: sem credencial de teste não vai para homologação; produção só em Homologado.
        await OkAsync(await MoveAsync(client, id, "Testing"));
        (await ProblemCodeAsync(await MoveAsync(client, id, "Certifying"))).Should().NotBeNull();
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/generate", new { totpCode = await FreshCodeAsync(admin) })))
            .Should().Be("partner_app_credential_not_allowed");
        var generated = await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/test/generate", new { totpCode = await FreshCodeAsync(admin) });
        generated.Headers.CacheControl!.NoStore.Should().BeTrue();
        var testSecret = (await OkAsync(generated)).GetProperty("secret").GetString()!;
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/test/generate", new { totpCode = await FreshCodeAsync(admin) })))
            .Should().Be("partner_app_credential_exists");
        await OkAsync(await MoveAsync(client, id, "Certifying"));
        (await MoveAsync(client, id, "Homologated", reason: null, await FreshCodeAsync(admin))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "observação obrigatória");
        await ChecklistDoneAsync(client, id);
        await OkAsync(await MoveAsync(client, id, "Homologated", "Fluxo de conexão conferido.", await FreshCodeAsync(admin)));
        var first = (await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/generate", new { totpCode = await FreshCodeAsync(admin) })))
            .GetProperty("secret").GetString()!;
        first.Should().StartWith("bqa_live_");

        // CA 16: liberar vale na requisição seguinte; a credencial de teste não autentica (CA 15).
        await EnsureAppRowAsync(tenancy.TenantA.Id, id);
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, first))).Should().Be(HttpStatusCode.Unauthorized, "ainda não liberado");
        var release = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) }));
        release.GetProperty("moduleReleased").GetBoolean().Should().BeTrue();
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) })))
            .Should().Be("partner_app_already_released");
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, first))).Should().Be(HttpStatusCode.BadRequest, "liberado: o cliente autentica");
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, testSecret))).Should().Be(HttpStatusCode.Unauthorized, "teste não autentica até a INT-12");

        // CA 13: trocar → os dois valem; trocar de novo → o mais antigo para na hora.
        var rotated = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/rotate", new { totpCode = await FreshCodeAsync(admin) }));
        var second = rotated.GetProperty("secret").GetString()!;
        rotated.GetProperty("previousValidUntil").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow.AddHours(24), TimeSpan.FromMinutes(1));
        rotated.GetProperty("applied").GetBoolean().Should().BeTrue();
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, first))).Should().Be(HttpStatusCode.BadRequest, "o anterior vale 24 h");
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, second))).Should().Be(HttpStatusCode.BadRequest);
        var third = (await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/rotate", new { totpCode = await FreshCodeAsync(admin) })))
            .GetProperty("secret").GetString()!;
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, first))).Should().Be(HttpStatusCode.Unauthorized, "no máximo dois vivos");
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, second))).Should().Be(HttpStatusCode.BadRequest);

        // CA 13: revogar para na hora; segredo de outro aplicativo responde 404.
        var rows = await OkAsync(await client.GetAsync($"{PartnerApps}/{id}/credentials"));
        var newest = rows.EnumerateArray().First(r => r.GetProperty("environment").GetString() == "Production" && r.GetProperty("state").GetString() == "Active");
        (await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/{Guid.NewGuid()}/revoke", new { reason = "x", totpCode = await FreshCodeAsync(admin) }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var revoked = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/{newest.GetProperty("id").GetGuid()}/revoke",
            new { reason = "Vazou no repositório do parceiro.", totpCode = await FreshCodeAsync(admin) }));
        revoked.GetProperty("applied").GetBoolean().Should().BeTrue();
        (await PartnerRefreshAsync(PartnerBasic("a.localhost", id, third))).Should().Be(HttpStatusCode.Unauthorized, "revogado, para na hora neste processo");

        // CA 18 e 23: retirar (gera auditoria no tenant) e procurar os segredos e os hashes em todo lugar.
        await ConnectPartnerAsync(tenancy.TenantA.Id, "a.localhost", id);
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases/{tenancy.TenantA.Key}/withdraw",
            new { reason = "Contrato encerrado.", totpCode = await FreshCodeAsync(admin) }));
        string[] secrets = [testSecret, first, second, third];
        string[] leaks = [.. secrets, .. secrets.Select(PartnerAppSecretFormat.Hash)];
        var reads = (await client.GetStringAsync($"{PartnerApps}/{id}")) + await client.GetStringAsync($"{PartnerApps}/{id}/credentials")
            + await client.GetStringAsync($"{PartnerApps}/{id}/history?pageSize=100") + await client.GetStringAsync($"{PartnerApps}/{id}/releases");
        var catalogAudit = string.Join('\n', await CatalogQueryAsync(db => db.AuditEntries.Select(a => a.Changes).ToListAsync()));
        var tenantAudit = string.Join('\n', await TenantQueryAsync(tenancy.TenantA.Id, db => db.AuditEntries.Select(a => a.Changes).ToListAsync()));
        var sink = tenancy.State<MemorySink>();
        string logs;
        lock (sink.Events)
        {
            logs = string.Join('\n', sink.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " " + string.Join(' ', e.Properties.Select(p => p.Value.ToString()))));
        }

        var jobs = string.Join('\n', tenancy.State<PartnerJobs>().Created.SelectMany(j => j.Args).Where(a => a is not CancellationToken)
            .Select(a => JsonSerializer.Serialize(a)));
        foreach (var leak in leaks)
        {
            reads.Should().NotContain(leak);
            catalogAudit.Should().NotContain(leak);
            tenantAudit.Should().NotContain(leak);
            logs.Should().NotContain(leak);
            jobs.Should().NotContain(leak);
        }

        tenantAudit.Should().NotContain("Contrato encerrado.", "o motivo do super admin fica só no catálogo (CA 18 e 20)");
        jobs.Should().NotContain("Contrato encerrado.");
    }

    /// <summary>
    /// CA 14 (revisão B1): código errado em cada ação com 2FA não muda nada do aplicativo (linha, segredos, liberações e auditoria dele) e conta a falha do
    /// super admin, com a linha <c>StepUpRejected</c>; a quinta falha bloqueia.
    /// </summary>
    [Fact]
    public async Task Codigo_errado_nao_muda_nada_do_aplicativo_e_conta_a_falha_ate_bloquear()
    {
        var owner = await AdminWithSessionAsync();
        var id = NewClientId();
        await HomologatedAsync(owner, id);
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);

        async Task<string> SnapshotAsync() => await CatalogQueryAsync(async db =>
        {
            var app = await db.PartnerApps.AsNoTracking().SingleAsync(a => a.ClientId == id);
            var secrets = await db.PartnerAppSecrets.AsNoTracking().Where(s => s.PartnerAppId == app.Id).Select(s => s.Id + ":" + s.RevokedAt + ":" + s.ExpiresAt).ToListAsync();
            var releases = await db.TenantPartnerApps.CountAsync(r => r.PartnerAppId == app.Id);
            var audit = await db.AuditEntries.CountAsync(a => a.Entity == "PartnerApp" && a.EntityId == app.Id.ToString());
            return app.Version + "|" + app.Status + "|" + app.Name + "|" + string.Join(',', secrets.Order()) + "|" + releases + "|" + audit;
        });

        var before = await SnapshotAsync();
        var version = (await DetailAsync(client, id)).GetProperty("version").GetUInt32();
        var secretId = (await OkAsync(await client.GetAsync($"{PartnerApps}/{id}/credentials"))).EnumerateArray().First().GetProperty("id").GetGuid();
        var attempts = new Func<Task<HttpResponseMessage>>[]
        {
            () => client.PutAsJsonAsync($"{PartnerApps}/{id}", new { app = Input(id, name: "Aplicativo Exemplo Novo " + id[^4..]), version, totpCode = "000000" }),
            () => client.PostAsJsonAsync($"{PartnerApps}/{id}/transitions", new { to = "Suspended", reason = "Teste.", totpCode = "000000", version }),
            () => client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/generate", new { totpCode = "000000" }),
            () => client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/{secretId}/revoke", new { reason = "Teste.", totpCode = "000000" }),
            () => client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = "000000" }),
        };
        for (var i = 0; i < attempts.Length; i++)
        {
            var response = await attempts[i]();
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
            (await ProblemCodeAsync(response)).Should().Be(i < attempts.Length - 1 ? "auth.2fa_invalid_code" : "auth.2fa_locked");
            (await SnapshotAsync()).Should().Be(before, "código errado não muda nada do aplicativo (tentativa " + i + ")");
        }

        var adminEmail = admin.Email.ToLowerInvariant();
        var adminRow = await CatalogQueryAsync(db => db.PlatformAdmins.AsNoTracking().SingleAsync(a => a.NormalizedEmail == adminEmail));
        (await CatalogQueryAsync(db => db.AuditEntries.CountAsync(a => a.Entity == "PlatformAuth" && a.EntityId == adminRow.Id.ToString() && a.Action == "StepUpRejected")))
            .Should().Be(4);
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/generate", new { totpCode = Code(admin) })))
            .Should().Be("auth.2fa_locked", "bloqueado, nem o código certo passa");
    }

    /// <summary>
    /// CA 14 (varredura) e CA 7 (revisão B2): toda rota de escrita de <c>/platform/partner-apps</c> está numa lista com a decisão do 2FA; as que pedem código,
    /// chamadas sem ele num aplicativo já promovido, respondem <c>auth.2fa_invalid_code</c>. Rota nova sem decisão faz o teste falhar.
    /// </summary>
    [Fact]
    public async Task Toda_rota_de_escrita_tem_decisao_de_2FA_e_as_marcadas_pedem_o_codigo()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        await HomologatedAsync(admin, id);
        await client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/generate", new { totpCode = await FreshCodeAsync(admin) });
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) }));
        var version = (await DetailAsync(client, id)).GetProperty("version").GetUInt32();
        var secretId = (await OkAsync(await client.GetAsync($"{PartnerApps}/{id}/credentials"))).EnumerateArray().First().GetProperty("id").GetGuid();
        // Gerar só passa das pré-condições (sem segredo vivo no ambiente) antes de pedir o código: o aplicativo acima já tem os dois.
        var fresh = NewClientId();
        await OkAsync(await client.PostAsJsonAsync(PartnerApps, Input(fresh)));
        await OkAsync(await MoveAsync(client, fresh, "Testing"));

        var withTotp = new Dictionary<string, Func<Task<HttpResponseMessage>>>(StringComparer.Ordinal)
        {
            ["PUT /{clientId}"] = () => client.PutAsJsonAsync($"{PartnerApps}/{id}", new { app = Input(id, name: "Nome Novo " + id[^8..]), version }),
            ["PUT /{clientId}/logo"] = () => client.PutAsync($"{PartnerApps}/{id}/logo", Logo(Png(16, 16))),
            ["POST /{clientId}/logo/remove"] = () => client.PostAsJsonAsync($"{PartnerApps}/{id}/logo/remove", new { }),
            ["POST /{clientId}/transitions"] = () => client.PostAsJsonAsync($"{PartnerApps}/{id}/transitions", new { to = "Suspended", reason = "Teste.", version }),
            ["POST /{clientId}/credentials/{environment}/generate"] = () => client.PostAsJsonAsync($"{PartnerApps}/{fresh}/credentials/test/generate", new { }),
            ["POST /{clientId}/credentials/{environment}/rotate"] = () => client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/production/rotate", new { }),
            ["POST /{clientId}/credentials/{secretId:guid}/revoke"] = () => client.PostAsJsonAsync($"{PartnerApps}/{id}/credentials/{secretId}/revoke", new { reason = "Teste." }),
            ["POST /{clientId}/releases"] = () => client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantB.Key }),
            ["POST /{clientId}/releases/{tenantKey}/withdraw"] = () => client.PostAsJsonAsync($"{PartnerApps}/{id}/releases/{tenancy.TenantA.Key}/withdraw", new { reason = "Teste." }),
        };
        // Sem 2FA, por decisão da story: criar; descartar (só Rascunho nunca promovido); tentar de novo a retirada (só reenfileira); marcar e desmarcar item manual do
        // checklist (INT-17 CA 3: a marca é auditada; o 2FA fica na promoção).
        string[] without = ["POST /", "DELETE /{clientId}", "POST /{clientId}/releases/{tenantKey}/withdraw/retry", "POST /{clientId}/checklist/{item}/mark",
            "POST /{clientId}/checklist/{item}/unmark"];

        var writes = PartnerFactory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith(PartnerApps, StringComparison.Ordinal) == true)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Where(m => m != "GET")
                .Select(m => m + " " + e.RoutePattern.RawText![PartnerApps.Length..]))
            .ToList();
        writes.Should().BeEquivalentTo([.. withTotp.Keys, .. without], "toda rota de escrita tem a decisão do 2FA declarada aqui");

        foreach (var (route, call) in withTotp)
        {
            // A varredura confere a decisão de cada rota; o bloqueio depois de 5 erros é provado em Codigo_errado_nao_muda_nada_do_aplicativo_e_conta_a_falha_ate_bloquear.
            await ResetStepUpFailuresAsync(admin.Email);
            var response = await call();
            (await ProblemCodeAsync(response)).Should().Be("auth.2fa_invalid_code", route + " → " + (int)response.StatusCode);
        }

        await ResetStepUpFailuresAsync(admin.Email);

        // B2: voltar para Rascunho também pede o código, e depois disso alterar e descartar continuam presos.
        var other = NewClientId();
        await OkAsync(await client.PostAsJsonAsync(PartnerApps, Input(other)));
        await OkAsync(await MoveAsync(client, other, "Testing"));
        (await ProblemCodeAsync(await MoveAsync(client, other, "Draft", "Voltar."))).Should().Be("auth.2fa_invalid_code");
        await OkAsync(await MoveAsync(client, other, "Draft", "Voltar.", await FreshCodeAsync(admin)));
        var back = await DetailAsync(client, other);
        back.GetProperty("everPromoted").GetBoolean().Should().BeTrue();
        var renamed = new { app = Input(other, name: "Nome Novo " + other[^8..]), version = back.GetProperty("version").GetUInt32() };
        (await ProblemCodeAsync(await client.PutAsJsonAsync($"{PartnerApps}/{other}", renamed)))
            .Should().Be("auth.2fa_invalid_code", "Rascunho que já saiu altera só com 2FA");
        (await ProblemCodeAsync(await client.DeleteAsync($"{PartnerApps}/{other}"))).Should().Be("partner_app_not_deletable");
    }

    private static MultipartFormDataContent Logo(byte[] bytes, string? totpCode = null)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        content.Add(file, "file", "logo.png");
        if (totpCode is not null)
        {
            content.Add(new StringContent(totpCode), "totpCode");
        }

        return content;
    }

    /// <summary>CA 8, 9 e 11: Rascunho nunca promovido altera, troca o logo e é descartado sem 2FA; versão antiga responde 409; logo fora da regra, 422.</summary>
    [Fact]
    public async Task Rascunho_altera_e_descarta_sem_2FA_versao_antiga_responde_409_e_logo_e_conferido_pelos_bytes()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        var created = await OkAsync(await client.PostAsJsonAsync(PartnerApps, Input(id)));
        var old = created.GetProperty("version").GetUInt32();

        var saved = await OkAsync(await client.PutAsJsonAsync($"{PartnerApps}/{id}", new { app = Input(id, name: "Aplicativo Exemplo Alterado " + id[^4..]), version = old }));
        saved.GetProperty("version").GetUInt32().Should().NotBe(old);
        (await ProblemCodeAsync(await client.PutAsJsonAsync($"{PartnerApps}/{id}", new { app = Input(id), version = old }))).Should().Be("partner_app_changed");

        (await client.PutAsync($"{PartnerApps}/{id}/logo", Logo([.. Png(16, 16), 0x00]))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.PutAsync($"{PartnerApps}/{id}/logo", Logo("<svg/>"u8.ToArray()))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.PutAsync($"{PartnerApps}/{id}/logo", Logo(Png(16, 16)))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var logo = await client.GetAsync($"{PartnerApps}/{id}/logo");
        logo.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        logo.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");

        (await client.DeleteAsync($"{PartnerApps}/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.GetAsync($"{PartnerApps}/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CatalogQueryAsync(db => db.AuditEntries.Where(a => a.Entity == "PartnerApp" && a.Action == "PartnerAppDraftDiscarded").Select(a => a.Changes).ToListAsync()))
            .Any(c => c.Contains(id, StringComparison.Ordinal))
            .Should().BeTrue("a auditoria guarda o descarte");
    }

    /// <summary>
    /// CA 19 a 22: suspender corta a chamada seguinte sem esperar os 30 s (<c>applied: true</c>); o aviso aos Proprietários vai por job com tenantId e sem
    /// motivo; reativar volta a autenticar a mesma conexão.
    /// </summary>
    [Fact]
    public async Task Suspender_corta_na_hora_avisa_sem_o_motivo_e_reativar_volta()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        await HomologatedAsync(admin, id);
        await ReleaseModuleAsync(tenancy.TenantA.Id, true);
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) }));
        var (_, api) = await ConnectPartnerAsync(tenancy.TenantA.Id, "a.localhost", id);
        (await api.GetAsync("/api/v1/integration/connection")).StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);

        const string reason = "Cobrança indevida em análise.";
        var suspended = await OkAsync(await MoveAsync(client, id, "Suspended", reason, await FreshCodeAsync(admin)));
        suspended.GetProperty("applied").GetBoolean().Should().BeTrue();
        (await api.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a foto deste processo já mudou");

        var notices = tenancy.State<PartnerJobs>().Created.Where(j => j.Type == typeof(PartnerAppStatusNoticeJob) && JobOf(j, id)).ToList();
        notices.Should().ContainSingle().Which.Args[0].Should().Be(tenancy.TenantA.Id, "job com tenantId");
        await RunJobsAsync<PartnerAppStatusNoticeJob>(j => JobOf(j, id));
        var titles = await TenantNotificationsAsync(tenancy.TenantA.Id, id);
        titles.Should().NotBeEmpty().And.OnlyContain(t => !t.Contains(reason, StringComparison.Ordinal), "o motivo nunca chega ao tenant (CA 20)");
        titles.Should().Contain(t => t.EndsWith("o BemAqui pausou este aplicativo. Ele não lê nem envia dados até a volta.", StringComparison.Ordinal));

        var reactivated = await OkAsync(await MoveAsync(client, id, "Homologated", "Análise concluída.", await FreshCodeAsync(admin)));
        reactivated.GetProperty("applied").GetBoolean().Should().BeTrue();
        (await api.GetAsync("/api/v1/integration/connection")).StatusCode.Should().NotBe(HttpStatusCode.Unauthorized, "a conexão não revogada volta sem novo consentimento");
    }

    private async Task<List<string>> TenantNotificationsAsync(Guid tenantId, string clientId)
    {
        await using var scope = await TenantScopeAsync(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        var name = (await CatalogQueryAsync(c => c.PartnerApps.AsNoTracking().SingleAsync(a => a.ClientId == clientId))).Name;
        return await db.Set<Notification>().AsNoTracking().Where(n => n.Type == PartnerAppRules.NotificationType && n.Title.StartsWith(name)).Select(n => n.Title).ToListAsync();
    }

    /// <summary>
    /// CA 18 (revisão B4), casos (a), (d), (e) e (f): a retirada revoga no próprio pedido, expira o código de autorização e a intenção pendentes, avisa os
    /// Proprietários uma vez, e o job repetido não faz nada a mais. Depois de confirmada, liberar de novo não traz a conexão antiga.
    /// </summary>
    [Fact]
    public async Task Retirada_revoga_no_pedido_expira_o_pendente_avisa_uma_vez_e_o_job_e_idempotente()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        await HomologatedAsync(admin, id);
        await ReleaseModuleAsync(tenancy.TenantA.Id, true);
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) }));
        var (connectionId, api) = await ConnectPartnerAsync(tenancy.TenantA.Id, "a.localhost", id);

        var withdrawn = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases/{tenancy.TenantA.Key}/withdraw",
            new { reason = "Contrato encerrado.", totpCode = await FreshCodeAsync(admin) }));
        withdrawn.GetProperty("revoked").GetBoolean().Should().BeTrue("(a) revoga no próprio pedido, antes do job");
        (await api.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var connection = await TenantQueryAsync(tenancy.TenantA.Id, db => db.AppConnections.AsNoTracking().SingleAsync(c => c.Id == connectionId));
        connection.Status.Should().Be(AppConnectionStatus.Revoked);
        connection.StatusReason.Should().Be(AppConnectionReason.ReleaseWithdrawn);
        var appRowId = connection.AppId;
        (await TenantQueryAsync(tenancy.TenantA.Id, db => db.AppAuthorizationCodes.AnyAsync(c => c.AppId == appRowId && c.ExpiresAt > DateTimeOffset.UtcNow)))
            .Should().BeFalse("(d) código emitido antes da retirada não vira conexão depois");
        (await TenantQueryAsync(tenancy.TenantA.Id, db => db.AppConnectIntents.AnyAsync(c => c.AppId == appRowId && c.ExpiresAt > DateTimeOffset.UtcNow))).Should().BeFalse();
        (await TenantQueryAsync(tenancy.TenantA.Id, db => db.AuditEntries.AsNoTracking()
                .Where(a => a.EntityId == connectionId.ToString() && a.Action == "AppConnectionRevoked").Select(a => a.Origin).ToListAsync()))
            .Should().Equal(PartnerAppTenantOps.PlatformOrigin);

        int owners;
        await using (var scope = await TenantScopeAsync(tenancy.TenantA.Id))
        {
            owners = (await scope.ServiceProvider.GetRequiredService<IUserDirectory>().OwnerIdsAsync()).Count;
        }

        owners.Should().BePositive();

        var withdrawnText = AppNotificationTexts.PartnerWithdrawn((await DetailAsync(client, id)).GetProperty("name").GetString()!);
        (await TenantNotificationsAsync(tenancy.TenantA.Id, id)).Count(t => t == withdrawnText).Should().Be(owners, "(e) uma notificação por Proprietário, e não duas");

        await RunJobsAsync<PartnerAppWithdrawnJob>(j => JobOf(j, id));
        await RunJobsAsync<PartnerAppWithdrawnJob>(j => JobOf(j, id));
        (await TenantNotificationsAsync(tenancy.TenantA.Id, id)).Count(t => t == withdrawnText).Should().Be(owners, "(f) o job repetido não avisa de novo");
        (await CatalogQueryAsync(db => db.AuditEntries.Where(a => a.Action == "PartnerAppWithdrawalConfirmed").Select(a => a.Changes).ToListAsync()))
            .Count(c => c.Contains(id, StringComparison.Ordinal)).Should().Be(1);

        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) }));
        (await api.GetAsync("/api/v1/integration/connection")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a conexão antiga não volta");
    }

    /// <summary>
    /// CA 18 (revisão B4), casos (b) e (c): com o banco do tenant fora do ar, a resposta leva <c>revoked: false</c>, liberar de novo responde 409
    /// <c>partner_app_withdrawal_pending</c> e o job conclui e solta a trava; com a empresa suspensa, o job revoga pelo <c>OnSkippedAsync</c>.
    /// </summary>
    [Fact]
    public async Task Retirada_com_o_tenant_fora_do_ar_fica_pendente_e_o_job_conclui_mesmo_com_a_empresa_suspensa()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        await HomologatedAsync(admin, id);
        await ReleaseModuleAsync(tenancy.TenantB.Id, true);
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantB.Key, totpCode = await FreshCodeAsync(admin) }));
        var (connectionId, _) = await ConnectPartnerAsync(tenancy.TenantB.Id, "b.localhost", id);

        var down = tenancy.State<PartnerOpsSwitch>();
        down.Down = true;
        JsonElement withdrawn;
        try
        {
            withdrawn = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases/{tenancy.TenantB.Key}/withdraw",
                new { reason = "Contrato encerrado.", totpCode = await FreshCodeAsync(admin) }));
        }
        finally
        {
            down.Down = false;
        }

        withdrawn.GetProperty("revoked").GetBoolean().Should().BeFalse();
        (await ProblemCodeAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantB.Key, totpCode = await FreshCodeAsync(admin) })))
            .Should().Be("partner_app_withdrawal_pending");
        var view = await OkAsync(await client.GetAsync($"{PartnerApps}/{id}/releases"));
        view.GetProperty("pendingWithdrawals").GetArrayLength().Should().Be(1);

        await tenancy.SetStatusAsync(tenancy.TenantB.Id, suspended: true);
        try
        {
            await RunJobsAsync<PartnerAppWithdrawnJob>(j => JobOf(j, id));
        }
        finally
        {
            await tenancy.SetStatusAsync(tenancy.TenantB.Id, suspended: false);
        }

        (await TenantQueryAsync(tenancy.TenantB.Id, db => db.AppConnections.AsNoTracking().SingleAsync(c => c.Id == connectionId))).StatusReason
            .Should().Be(AppConnectionReason.ReleaseWithdrawn, "(c) com a empresa suspensa, o job revoga pelo OnSkippedAsync");
        (await OkAsync(await client.GetAsync($"{PartnerApps}/{id}/releases"))).GetProperty("pendingWithdrawals").GetArrayLength().Should().Be(0);
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantB.Key, totpCode = await FreshCodeAsync(admin) }));
    }

    /// <summary>
    /// Revisão B1 e B2, com a corrida simulada na ordem: a revogação no pedido falha; uma troca de código que escapou entre a retirada e o job cria uma conexão
    /// <b>depois</b> do instante da retirada; o job revoga essa conexão também (o corte é o instante da execução), vence o código emitido antes da retirada, e a
    /// troca dele depois é recusada. Liberar de novo não traz nada de volta e o job repetido não faz nada. O job é agendado antes da tentativa no pedido.
    /// </summary>
    [Fact]
    public async Task Troca_de_codigo_em_corrida_com_a_retirada_nao_escapa_e_o_job_nasce_antes_da_tentativa()
    {
        var admin = await AdminWithSessionAsync();
        var client = PartnerClient(admin);
        var id = NewClientId();
        await HomologatedAsync(admin, id);
        await ReleaseModuleAsync(tenancy.TenantA.Id, true);
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) }));
        await EnsureAppRowAsync(tenancy.TenantA.Id, id);

        // Código emitido antes da retirada, com verificador PKCE conhecido.
        var code = OpaqueToken.New();
        var verifier = "verificador-" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var redirect = "https://" + id + ".test/cb";
        var (owner, _) = await tenancy.SeedUserAsync(tenancy.TenantA, "int11b1" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        Guid appRowId;
        await using (var scope = await TenantScopeAsync(tenancy.TenantA.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            appRowId = await db.ConnectedApps.Where(a => a.ClientId == id).Select(a => a.Id).SingleAsync();
            var now = DateTimeOffset.UtcNow;
            db.AppAuthorizationCodes.Add(new AppAuthorizationCode
            {
                CodeHash = OpaqueToken.Hash(code), AppId = appRowId, UserId = owner, RedirectUri = redirect, CodeChallenge = OAuthRules.Challenge(verifier), Scopes = ["parties.view"],
                CreatedAt = now, ExpiresAt = now + AppAuthorizationCode.Lifetime,
            });
            await db.SaveChangesAsync();
        }

        var jobs = tenancy.State<PartnerJobs>();
        var ops = tenancy.State<PartnerOpsSwitch>();
        bool? scheduledBefore = null;
        ops.BeforeRevoke = c => scheduledBefore ??= c == id ? jobs.Created.Any(j => j.Type == typeof(PartnerAppWithdrawnJob) && JobOf(j, id)) : (bool?)null;
        ops.Down = true;
        JsonElement withdrawn;
        try
        {
            withdrawn = await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases/{tenancy.TenantA.Key}/withdraw",
                new { reason = "Contrato encerrado.", totpCode = await FreshCodeAsync(admin) }));
        }
        finally
        {
            ops.Down = false;
            ops.BeforeRevoke = null;
        }

        withdrawn.GetProperty("revoked").GetBoolean().Should().BeFalse();
        scheduledBefore.Should().BeTrue("B2: a segunda tentativa nasce antes da tentativa no pedido");

        // A troca que escapou: conexão criada depois do instante da retirada (antes, o corte era withdrawnAt e ela ficava viva).
        Guid escaped;
        await using (var scope = await TenantScopeAsync(tenancy.TenantA.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var connection = AppConnection.Create(appRowId, owner, ["parties.view"], "Loja de teste", DateTimeOffset.UtcNow);
            db.AppConnections.Add(connection);
            await db.SaveChangesAsync();
            escaped = connection.Id;
        }

        await RunJobsAsync<PartnerAppWithdrawnJob>(j => JobOf(j, id));
        (await TenantQueryAsync(tenancy.TenantA.Id, db => db.AppConnections.AsNoTracking().SingleAsync(c => c.Id == escaped))).StatusReason
            .Should().Be(AppConnectionReason.ReleaseWithdrawn, "B1: o corte é o instante da execução do job");

        await using (var scope = await TenantScopeAsync(tenancy.TenantA.Id))
        {
            var sp = scope.ServiceProvider;
            var app = await sp.GetRequiredService<IIdentityDb>().ConnectedApps.SingleAsync(a => a.Id == appRowId);
            var outcome = await sp.GetRequiredService<OAuthTokenService>().ExchangeCodeAsync(new ClientAuthentication(app, sp.GetRequiredService<IAppDefinitions>().Find(id)!),
                code, redirect, verifier, null);
            outcome.Error.Should().NotBeNull("B1: o código emitido antes da retirada venceu");
            outcome.Error!.Error.Should().Be(OAuthError.InvalidGrant);
        }

        (await TenantQueryAsync(tenancy.TenantA.Id, db => db.AppConnections.AnyAsync(c => c.AppId == appRowId && c.Status != AppConnectionStatus.Revoked))).Should().BeFalse();
        await OkAsync(await client.PostAsJsonAsync($"{PartnerApps}/{id}/releases", new { tenantKey = tenancy.TenantA.Key, totpCode = await FreshCodeAsync(admin) }));
        await RunJobsAsync<PartnerAppWithdrawnJob>(j => JobOf(j, id));
        (await TenantQueryAsync(tenancy.TenantA.Id, db => db.AppConnections.AnyAsync(c => c.AppId == appRowId && c.Status != AppConnectionStatus.Revoked)))
            .Should().BeFalse("liberar de novo não traz a conexão de volta e o job já confirmado não faz nada");
    }

    /// <summary>
    /// CA 25 (varredura, sem teste por rota): toda rota <c>/api/v1/platform/*</c> responde 404 em host de tenant, inclusive com token válido de Proprietário,
    /// e 401 no host da plataforma sem sessão. Exceção declarada: <c>/platform/auth/*</c>.
    /// </summary>
    [Fact]
    public async Task Toda_rota_da_plataforma_some_no_host_de_tenant_e_pede_sessao_no_host_da_plataforma()
    {
        var routes = PartnerFactory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/platform", StringComparison.Ordinal) == true
                && !e.RoutePattern.RawText.StartsWith("/api/v1/platform/auth", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => (Method: m, Path: Concrete(e.RoutePattern.RawText!))))
            .ToList();
        routes.Should().Contain(r => r.Path.StartsWith(PartnerApps, StringComparison.Ordinal));

        var ownerToken = await tenancy.TokenAsync(tenancy.TenantA, "a.localhost");
        foreach (var (method, path) in routes)
        {
            var tenant = Client("a.localhost", PartnerFactory);
            tenant.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            (await tenant.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) })).StatusCode
                .Should().Be(HttpStatusCode.NotFound, method + " " + path + " em host de tenant");
            (await Client(factory: PartnerFactory).SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) })).StatusCode
                .Should().Be(HttpStatusCode.Unauthorized, method + " " + path + " sem sessão");
        }
    }

    private static string Concrete(string template) => System.Text.RegularExpressions.Regex.Replace(template, @"\{([^}:]+)(:[^}]*)?\}",
        m => m.Groups[2].Value.Contains("guid", StringComparison.Ordinal) ? Guid.NewGuid().ToString() : "aplicativo-exemplo");

    /// <summary>CA 27: as rotas de pessoa do parceiro têm limite por usuário no tenant, contado antes da guarda do <c>clientId</c> (429 com <c>Retry-After</c>).</summary>
    [Fact]
    public async Task Paginas_do_parceiro_tem_limite_por_usuario()
    {
        var factory = tenancy.Derive(b => b.UseSetting("Integrations:AppRateLimit:PartnerPagesPerMinute", "3"));
        await ReleaseModuleAsync(tenancy.TenantA.Id, true);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Host = "a.localhost";
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await tenancy.TokenAsync(tenancy.TenantA, "a.localhost"));
        var statuses = new List<HttpResponseMessage>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add(await client.GetAsync("/api/v1/connected-apps/partners/nao-existe-" + i));
        }

        // O limite conta antes da guarda do clientId e da permissão: os 3 primeiros passam pelo limitador (404 ou 403, conforme o usuário), o quarto não.
        statuses.Take(3).Select(r => r.StatusCode).Should().NotContain(HttpStatusCode.TooManyRequests).And.OnlyContain(c => c == statuses[0].StatusCode);
        statuses[3].StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        statuses[3].Headers.RetryAfter.Should().NotBeNull();
    }
}
