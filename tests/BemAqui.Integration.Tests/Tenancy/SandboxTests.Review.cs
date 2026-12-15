using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Application.Invoices;
using BemAqui.Integration.Tests.Fiscal;
using BemAqui.Host.Cli;
using BemAqui.Host.Tenancy;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>Transporte que só guarda o e-mail (o host do e-mail da empresa de teste): a prova da guarda e o corpo são conferidos no teste.</summary>
public sealed class RecordingEmailTransport : IEmailTransport
{
    public ConcurrentQueue<OutgoingEmail> Sent { get; } = new();

    public Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken)
    {
        Sent.Enqueue(email);
        return Task.CompletedTask;
    }
}

/// <summary>Revisão de segurança da INT-12a: I1 a I3, M1, M3, M5, M8, M9 e a concorrência do teto e de "um aplicativo por empresa".</summary>
public partial class SandboxTests
{
    private const string PlatformHost = "plataforma.bemaquiapp.com.br";

    private WebApplicationFactory<Program> MailHost => tenancy.Shared("sandbox-mail", b => b
        .UseSetting("Platform:Sandbox:Enabled", "true")
        .UseSetting("Platform:Sandbox:HostSuffix", Suffix)
        .ConfigureTestServices(s =>
        {
            s.RemoveAll<IEmailTransport>();
            s.AddSingleton<IEmailTransport>(tenancy.State<RecordingEmailTransport>());
        }));

    /// <summary>Usuário ativo no grupo Proprietário da empresa de teste e um cliente HTTP no host dela.</summary>
    private async Task<(HttpClient Client, Guid UserId)> OwnerAsync(Tenant sandbox, string name = "Usuário de teste")
    {
        Guid id;
        string stamp;
        await using (var scope = await ScopeAsync(sandbox))
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<IIdentityDb>();
            var user = User.Invite("dono-" + Guid.NewGuid().ToString("N")[..8] + "@parceiro.test", name);
            user.SetPassword(sp.GetRequiredService<IPasswordHasher<User>>().HashPassword(user, TenancyFixture.DefaultPassword));
            user.Activate();
            db.Users.Add(user);
            db.UserGroups.Add(new UserGroup { UserId = user.Id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await sp.GetRequiredService<IPermissionService>().BumpAsync([user.Id]);
            (id, stamp) = (user.Id, user.SecurityStamp);
        }

        var host = sandbox.Domains.Single().Host;
        var client = ClientFor(Sandboxed, host);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(sandbox.Id, host, userId: id, stamp: stamp));
        return (client, id);
    }

    private async Task<int> CatalogSqlAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(tenancy.CatalogConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private Task<int> ApproveAddressAsync(Tenant sandbox, string email) =>
        CatalogSqlAsync("INSERT INTO catalog.sandbox_invite_addresses (id, tenant_id, email, approved_at) VALUES (gen_random_uuid(), @t, @e, now())", ("t", sandbox.Id), ("e", email));

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;

    /// <summary>I1 e M6: o convite da empresa de teste sai só com link e validade (nenhum texto digitado) e leva a prova selada da guarda.</summary>
    [Fact]
    public async Task Convite_sai_sem_texto_digitado_e_com_a_prova_da_guarda()
    {
        var sandbox = await SandboxAsync();
        const string invitee = "convidada@aprovado.test";
        await ApproveAddressAsync(sandbox, invitee);
        var (_, actor) = await OwnerAsync(sandbox, "Fulano QuemConvida");
        await using (var scope = await ScopeAsync(sandbox))
        {
            var invited = await scope.ServiceProvider.GetRequiredService<UserService>().InviteAsync(new InviteUserRequest("Beltrana NomeDigitado <b>oi</b>", invitee, null), actor);
            invited.IsSuccess.Should().BeTrue(invited.IsFailure ? invited.Error!.Message : null);
        }

        Guid logId;
        await using (var scope = await ScopeAsync(sandbox))
        {
            logId = await scope.ServiceProvider.GetRequiredService<BemAquiDbContext>().EmailLogs.AsNoTracking()
                .Where(l => l.Template == "invite" && l.To == invitee).Select(l => l.Id).SingleAsync();
        }

        var recorder = tenancy.State<RecordingEmailTransport>();
        await ActivatorUtilities.CreateInstance<SendEmailJob>(MailHost.Services).ExecuteAsync(sandbox.Id, new SendEmailArgs(logId), CancellationToken.None);

        var sent = recorder.Sent.Where(e => e.To == invitee).Should().ContainSingle().Subject;
        var everything = sent.Content.Subject + "\n" + sent.Content.Html + "\n" + sent.Content.Text;
        foreach (var typed in new[] { "Beltrana", "NomeDigitado", "Fulano", "QuemConvida", "Parceiro X", "<b>oi" })
        {
            everything.Should().NotContain(typed, "texto digitado não sai pelo SMTP do SaaS");
        }

        sent.Content.Subject.Should().StartWith(SendEmailJob.SandboxSubjectPrefix);
        everything.Should().Contain(SandboxEmailGuard.SandboxTenantName).And.Contain("/convite?token=");
        sent.FromName.Should().BeNull();
        sent.ReplyTo.Should().BeNull();

        // M6: a prova é presa ao tenant, ao destinatário e ao e-mail sem cópia; o SMTP real recusa a mesma prova noutro destinatário.
        var clearance = sent.SandboxClearance;
        clearance.Should().NotBeNull();
        clearance!.Covers(sent, sandbox.Id).Should().BeTrue();
        clearance.Covers(sent with { To = "outra@aprovado.test" }, sandbox.Id).Should().BeFalse();
        clearance.Covers(sent with { Cc = ["copia@aprovado.test"] }, sandbox.Id).Should().BeFalse();
        clearance.Covers(sent with { TenantId = tenancy.TenantA.Id }, tenancy.TenantA.Id).Should().BeFalse();
        var smtp = Sandboxed.Services.GetRequiredService<IEmailTransport>();
        await FluentActions.Awaiting(() => smtp.SendAsync(sent with { To = "outra@aprovado.test" }, CancellationToken.None)).Should().ThrowAsync<SandboxRefusedException>();
    }

    /// <summary>I1: o modelo do e-mail da empresa de teste é a lista fechada de chaves; o resto do modelo gravado é descartado.</summary>
    [Fact]
    public void Modelo_do_email_da_empresa_de_teste_e_lista_fechada()
    {
        var model = new Dictionary<string, object?>
        {
            ["link"] = "https://sbx-a.sandbox.localhost/convite?token=x", ["expires_at"] = "2026-12-04T00:00:00Z", ["recipient_name"] = "Digitado",
            ["inviter_name"] = "Digitado", ["tenant_name"] = "Digitado", ["logo_cid"] = "x", ["locked_until"] = "fora do modelo",
        };

        SandboxEmailGuard.SandboxModel("invite", model).Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["link"] = "https://sbx-a.sandbox.localhost/convite?token=x", ["expires_at"] = "2026-12-04T00:00:00Z", ["tenant_name"] = SandboxEmailGuard.SandboxTenantName,
        });
        SandboxEmailGuard.SandboxModel("collection-reminder", model).Should().BeEquivalentTo(new Dictionary<string, object?> { ["tenant_name"] = SandboxEmailGuard.SandboxTenantName });
    }

    /// <summary>I2: o teto de 10 convites por dia conta envios; reenviar consome e, esgotado, criar e reenviar recusam.</summary>
    [Fact]
    public async Task Teto_diario_de_convites_conta_criar_e_reenviar()
    {
        var sandbox = await SandboxAsync();
        var (_, actor) = await OwnerAsync(sandbox);
        await ApproveAddressAsync(sandbox, "nova@aprovado.test");
        await using var scope = await ScopeAsync(sandbox);
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<UserService>();
        var normalized = User.Normalize("dev@parceiro.test");
        var ownerId = await sp.GetRequiredService<IIdentityDb>().Users.Where(u => u.NormalizedEmail == normalized).Select(u => u.Id).SingleAsync();
        var limit = sp.GetRequiredService<IOptions<SandboxOptions>>().Value.MaxInvitesPerDay;
        var since = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        var already = await sp.GetRequiredService<EmailLogReader>().CountSinceAsync(SandboxInviteGate.InviteTemplate, since);
        already.Should().BeLessThan(limit);

        for (var i = already; i < limit; i++)
        {
            var resent = await users.ResendInviteAsync(ownerId, actor);
            resent.IsSuccess.Should().BeTrue(resent.IsFailure ? resent.Error!.Message : null);
        }

        (await sp.GetRequiredService<EmailLogReader>().CountSinceAsync(SandboxInviteGate.InviteTemplate, since)).Should().Be(limit);
        (await users.ResendInviteAsync(ownerId, actor)).Error!.Code.Should().Be(SandboxErrors.LimitReachedCode, "o reenvio conta no teto");
        (await users.InviteAsync(new InviteUserRequest("Nova", "nova@aprovado.test", null), actor)).Error!.Code.Should().Be(SandboxErrors.LimitReachedCode, "criar também");
    }

    /// <summary>I3: o total de arquivos da empresa de teste tem teto; passou, o envio responde 409 sandbox_quota_exceeded.</summary>
    [Fact]
    public async Task Total_de_arquivos_da_empresa_de_teste_tem_teto()
    {
        var sandbox = await SandboxAsync();
        var (client, _) = await OwnerAsync(sandbox);
        var max = Sandboxed.Services.GetRequiredService<IOptions<SandboxOptions>>().Value.MaxStorageMb;
        await using (var scope = await ScopeAsync(sandbox))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAquiDbContext>();
            db.Attachments.Add(new Attachment
            {
                OwnerType = "teste", OwnerId = Guid.NewGuid(), FileName = "grande.pdf", ContentType = "application/pdf", Size = max * 1024L * 1024L,
                Sha256 = new string('0', 64), StoragePath = "nao-existe", CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using var file = new ByteArrayContent("%PDF-1.4\n1 0 obj\n<<>>\nendobj\n%%EOF\n"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var form = new MultipartFormDataContent { { file, "file", "pequeno.pdf" } };
        var response = await client.PostAsync($"/api/v1/attachments/{BemAqui.Finance.Application.PaymentOrderService.AttachmentOwner}/{Guid.NewGuid()}", form);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        (await CodeAsync(response)).Should().Be(SandboxErrors.QuotaExceededCode);
    }

    /// <summary>I3: escritas da API de integração têm teto diário por empresa de teste; leitura, pedido sem aplicativo e empresa real não consomem.</summary>
    [Fact]
    public async Task Escritas_da_API_de_integracao_tem_teto_diario_por_empresa_de_teste()
    {
        var options = Options.Create(new SandboxOptions { IntegrationWritesPerDay = 2 });
        var quota = new SandboxQuota(options, TimeProvider.System);
        var middleware = new SandboxIntegrationQuotaMiddleware(_ => Task.CompletedTask);
        ResolvedTenant Resolved(bool sandbox) => new(new TenantInfo(Guid.NewGuid(), sandbox ? "sbx-cota" : "real-cota", TenantStatus.Active), "A", null, "x.localhost", "c") { IsSandbox = sandbox, Kind = sandbox ? BemAqui.SharedKernel.TenantKind.Sandbox : BemAqui.SharedKernel.TenantKind.Live };
        var sandboxTenant = Resolved(true);
        var realTenant = Resolved(false);
        var app = new ClaimsPrincipal(new ClaimsIdentity([new Claim(AppClaims.Connection, Guid.NewGuid().ToString())], AppClaims.Scheme));
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());

        async Task<(int Status, string Body)> SendAsync(string method, ResolvedTenant tenant, ClaimsPrincipal user, string path = "/api/v1/integration/charges")
        {
            var holder = new TenantContextHolder();
            holder.Set(tenant);
            var http = new DefaultHttpContext { RequestServices = Sandboxed.Services, User = user };
            http.Request.Method = method;
            http.Request.Path = path;
            http.Response.Body = new MemoryStream();
            await middleware.InvokeAsync(http, holder, quota, options);
            http.Response.Body.Position = 0;
            return (http.Response.StatusCode, await new StreamReader(http.Response.Body).ReadToEndAsync());
        }

        (await SendAsync("POST", sandboxTenant, app)).Status.Should().Be(200);
        (await SendAsync("GET", sandboxTenant, app)).Status.Should().Be(200, "leitura não consome");
        (await SendAsync("POST", sandboxTenant, anonymous)).Status.Should().Be(200, "sem aplicativo autenticado não consome (a rota responde 401)");
        (await SendAsync("POST", sandboxTenant, app, "/api/v1/parties")).Status.Should().Be(200, "fora da API de integração");
        (await SendAsync("PUT", sandboxTenant, app)).Status.Should().Be(200);
        var refused = await SendAsync("DELETE", sandboxTenant, app);
        refused.Status.Should().Be(429);
        refused.Body.Should().Contain(SandboxErrors.QuotaExceededCode);
        (await SendAsync("GET", sandboxTenant, app)).Status.Should().Be(200, "leitura segue depois do teto");
        for (var i = 0; i < 5; i++)
        {
            (await SendAsync("POST", realTenant, app)).Status.Should().Be(200, "empresa real não tem este teto");
        }
    }

    /// <summary>
    /// M1: os avisos do Conecta (primeira parte) recusam na empresa de teste pelo caminho HTTP real. Sem o módulo, 403; com o módulo forçado no catálogo (como
    /// se a trava da liberação falhasse), o serviço recusa com 409 live_only em mudar, testar e trocar o segredo.
    /// </summary>
    [Fact]
    public async Task Avisos_do_Conecta_recusam_na_empresa_de_teste_pelo_HTTP()
    {
        var sandbox = await SandboxAsync();
        var path = $"/api/v1/outbound-webhooks/subscriptions/{Guid.NewGuid()}";
        var (before, _) = await OwnerAsync(sandbox);
        var blocked = await before.PutAsJsonAsync(path, new { url = "https://avisos.parceiro.test/x", events = new[] { "ping" } });
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(blocked)).Should().Be("module_not_released");

        (await CatalogSqlAsync("UPDATE catalog.tenant_modules SET enabled = true WHERE tenant_id = @t AND module_code = 'conecta'", ("t", sandbox.Id))).Should().Be(1);
        Sandboxed.Services.GetRequiredService<ITenantResolver>().Invalidate();
        var (client, _) = await OwnerAsync(sandbox);

        foreach (var response in new[]
                 {
                     await client.PutAsJsonAsync(path, new { url = "https://avisos.parceiro.test/x", events = new[] { "ping" } }),
                     await client.PostAsync(path + "/test", null),
                     await client.PostAsJsonAsync(path + "/secret/rotate", new { immediate = false }),
                 })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
            (await CodeAsync(response)).Should().Be(SandboxErrors.LiveOnlyCode);
        }
    }

    /// <summary>M3 e M9: o domínio não muda de empresa; empresa real não recebe host do sufixo reservado; o plano fixo é o da migration, pelo id.</summary>
    [Fact]
    public async Task Gatilho_de_dominio_segura_o_sufixo_reservado_e_o_plano_e_fixo()
    {
        var sandbox = await SandboxAsync();
        async Task Refused(string sql, params (string Name, object Value)[] parameters)
        {
            var act = () => CatalogSqlAsync(sql, parameters);
            await act.Should().ThrowAsync<PostgresException>(sql);
        }

        await Refused("UPDATE catalog.tenant_domains SET tenant_id = @a WHERE tenant_id = @s", ("a", tenancy.TenantA.Id), ("s", sandbox.Id));
        await Refused("UPDATE catalog.tenant_domains SET tenant_id = @s WHERE tenant_id = @a", ("a", tenancy.TenantA.Id), ("s", sandbox.Id));
        await Refused("UPDATE catalog.tenant_domains SET tenant_id = @b WHERE tenant_id = @a", ("a", tenancy.TenantA.Id), ("b", tenancy.TenantB.Id));
        await Refused("INSERT INTO catalog.tenant_domains (id, tenant_id, host, is_primary) VALUES (gen_random_uuid(), @a, @h, false)", ("a", tenancy.TenantA.Id), ("h", "real-x." + Suffix));
        await Refused("INSERT INTO catalog.tenant_domains (id, tenant_id, host, is_primary) VALUES (gen_random_uuid(), @a, @h, false)", ("a", tenancy.TenantA.Id), ("h", Suffix));
        await Refused("INSERT INTO catalog.tenant_domains (id, tenant_id, host, is_primary) VALUES (gen_random_uuid(), @a, @h, false)", ("a", tenancy.TenantA.Id), ("h", "REAL-Y." + Suffix.ToUpperInvariant()));

        var allowed = "livre-" + Guid.NewGuid().ToString("N")[..8] + ".localhost";
        (await CatalogSqlAsync("INSERT INTO catalog.tenant_domains (id, tenant_id, host, is_primary) VALUES (gen_random_uuid(), @a, @h, false)", ("a", tenancy.TenantA.Id), ("h", allowed)))
            .Should().Be(1, "host fora do sufixo continua valendo para empresa real");
        await CatalogSqlAsync("DELETE FROM catalog.tenant_domains WHERE host = @h", ("h", allowed));

        sandbox.PlanId.Should().Be(Plan.SandboxId);
        await using var scope = Sandboxed.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        (await catalog.PlanModules.Where(m => m.PlanId == Plan.SandboxId).Select(m => m.ModuleCode).ToListAsync()).Should().BeEquivalentTo(ProvisioningService.SandboxPlanModules);
    }

    /// <summary>M5: numa empresa de teste, exceção de módulo só dentro do plano do ambiente de teste e do partner_apps.</summary>
    [Fact]
    public async Task Empresa_de_teste_nao_libera_modulo_fora_do_plano()
    {
        var sandbox = await SandboxAsync();
        await using var scope = Sandboxed.Services.CreateAsyncScope();
        var modules = scope.ServiceProvider.GetRequiredService<TenantModuleService>();
        foreach (var code in new[] { "hr", "pos", "production", "conecta" })
        {
            (await modules.SaveAsync(sandbox.Id, [new ModuleReleaseChange(code, true)], null, null)).Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode, code);
        }

        (await modules.SaveAsync(sandbox.Id, [new ModuleReleaseChange("finance", true), new ModuleReleaseChange("partner_apps", true)], null, null)).IsSuccess.Should().BeTrue();
        (await modules.SaveAsync(sandbox.Id, [new ModuleReleaseChange("quotes", false)], null, null)).IsSuccess.Should().BeTrue("bloquear um módulo do plano é permitido");
    }

    /// <summary>M8: trocar o segredo de webhook e abrir a integração fiscal numa empresa de teste respondem 409 live_only ou abrem sem chave, nunca 500.</summary>
    [Fact]
    public async Task Rotacao_de_webhook_e_tela_fiscal_nao_estouram_na_empresa_de_teste()
    {
        var sandbox = await SandboxAsync();
        var (client, _) = await OwnerAsync(sandbox);
        var rotate = await client.PostAsJsonAsync($"/api/v1/settings/integrations/webhooks/{BemAqui.Integration.Tests.Webhooks.WebhookFixture.Token.Code}/rotate", new { code = "000000" });
        rotate.StatusCode.Should().Be(HttpStatusCode.Conflict, await rotate.Content.ReadAsStringAsync());
        (await CodeAsync(rotate)).Should().Be(SandboxErrors.LiveOnlyCode);

        await using (var scope = await ScopeAsync(sandbox))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAquiDbContext>();
            db.WebhookCredentials.Add(new WebhookCredential { Provider = EmissorFiscalWebhook.ProviderCode, ScopeId = Guid.Empty, Kind = WebhookCredentialKind.HmacSecret, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var fiscal = await client.GetAsync("/api/v1/fiscal/integration");
        fiscal.StatusCode.Should().Be(HttpStatusCode.OK, await fiscal.Content.ReadAsStringAsync());
        (await fiscal.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("webhookUrl").ValueKind.Should().Be(JsonValueKind.Null);

        // Segunda barreira: a chave de webhook da empresa de teste nunca nasce (e o handler devolve 409 em vez de 500 se a recusa chegar à rota).
        await FluentActions.Awaiting(() => Sandboxed.Services.GetRequiredService<IWebhookTenantKeys>().EnsureAsync(sandbox.Id)).Should().ThrowAsync<SandboxRefusedException>();
        var http = new DefaultHttpContext { RequestServices = Sandboxed.Services };
        http.Response.Body = new MemoryStream();
        (await new BemAqui.BuildingBlocks.Web.SandboxRefusedExceptionHandler().TryHandleAsync(http, new InvalidOperationException("x", new SandboxRefusedException("teste")), CancellationToken.None))
            .Should().BeTrue();
        http.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
    }

    /// <summary>Lacuna de teste: o teto de empresas de teste segura dois registros simultâneos (trava consultiva na mesma transação do INSERT).</summary>
    [Fact]
    public async Task Teto_de_empresas_de_teste_segura_dois_registros_ao_mesmo_tempo()
    {
        await SandboxAsync();
        int current;
        await using (var scope = Sandboxed.Services.CreateAsyncScope())
        {
            current = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.CountAsync(t => t.IsSandbox);
        }

        var keys = new[] { NewKey(), NewKey() };
        async Task<bool> AddAsync(string key)
        {
            await using var scope = Sandboxed.Services.CreateAsyncScope();
            var tenant = Tenant.CreateSandbox(Guid.CreateVersion7(), key, "Empresa de teste — Corrida", "tenant_" + key.Replace('-', '_'), "cifra-de-teste", DateTimeOffset.UtcNow,
                "dev@parceiro.test");
            tenant.Domains.Add(new TenantDomain { TenantId = tenant.Id, Host = key + "." + Suffix, IsPrimary = true });
            return await scope.ServiceProvider.GetRequiredService<IProvisioningCatalog>()
                .AddSandboxTenantAsync(tenant, current + 1, Suffix, ProvisioningService.SandboxPlanModules, CancellationToken.None);
        }

        try
        {
            var results = await Task.WhenAll(AddAsync(keys[0]), AddAsync(keys[1]));
            results.Count(added => added).Should().Be(1, "só uma vaga sobrava");
        }
        finally
        {
            await CatalogSqlAsync("DELETE FROM catalog.tenant_domains WHERE tenant_id IN (SELECT id FROM catalog.tenants WHERE key = ANY(@k))", ("k", keys));
            await CatalogSqlAsync("DELETE FROM catalog.tenants WHERE key = ANY(@k)", ("k", keys));
        }
    }

    /// <summary>Lacuna de teste: dois super admins liberam aplicativos diferentes para a mesma empresa de teste ao mesmo tempo; só um fica (FOR UPDATE).</summary>
    [Fact]
    public async Task Um_aplicativo_por_empresa_de_teste_mesmo_com_dois_pedidos_ao_mesmo_tempo()
    {
        var sandbox = await SandboxAsync();
        var first = await PartnerAppAsync();
        var second = await PartnerAppAsync();
        var adminA = await PlatformAdminAsync();
        var adminB = await PlatformAdminAsync();

        async Task<Result<PartnerAppReleaseRow>> ReleaseAsync(string clientId, (Guid Id, byte[] Secret) admin)
        {
            await using var scope = Sandboxed.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<PartnerAppReleaseService>()
                .ReleaseAsync(admin.Id, clientId, sandbox.Key, Totp.Code(admin.Secret, Totp.StepAt(DateTimeOffset.UtcNow) + 1), null);
        }

        var results = await Task.WhenAll(ReleaseAsync(first, adminA), ReleaseAsync(second, adminB));
        results.Count(r => r.IsSuccess).Should().Be(1, string.Join(" | ", results.Where(r => r.IsFailure).Select(r => r.Error!.Code)));
        results.Single(r => r.IsFailure).Error!.Code.Should().Be(SandboxErrors.AppLimitCode);
        await using var check = Sandboxed.Services.CreateAsyncScope();
        (await check.ServiceProvider.GetRequiredService<CatalogDbContext>().TenantPartnerApps.CountAsync(r => r.TenantId == sandbox.Id)).Should().Be(1);
    }

    private async Task<string> PartnerAppAsync()
    {
        var clientId = "sbx-corrida-" + Guid.NewGuid().ToString("N")[..8];
        await using var scope = Sandboxed.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        db.PartnerApps.Add(new PartnerApp
        {
            ClientId = clientId, Name = "Aplicativo Exemplo " + clientId[^8..], Status = PartnerAppStatus.Certifying, TechnicalContactEmail = "dev@" + clientId + ".test",
            StartUrl = "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"], AllowedScopes = ["finance.view"],
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return clientId;
    }

    /// <summary>Super admin pela CLI, com senha e 2FA configurados (o fluxo do <c>PlatformAuthTests</c>): devolve o id e o segredo do autenticador.</summary>
    private async Task<(Guid Id, byte[] Secret)> PlatformAdminAsync()
    {
        const string password = "frase longa do super admin";
        var email = "admin-" + Guid.NewGuid().ToString("N")[..12] + "@bemaquiapp.com.br";
        var output = new StringWriter();
        (await CliCommand.RunAsync(["platform-admin", "create", "--email", email], c => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = tenancy.CatalogConnection,
            ["DataProtection:CertificatePath"] = TestCertificates.Primary,
            ["DataProtection:CertificatePassword"] = TestCertificates.Password,
            ["DataProtection:AllowKeyRingCreation"] = "false",
        }), output)).Should().Be(0, output.ToString());
        var link = output.ToString().Split('\n').Single(l => l.Contains("/plataforma/definir-senha?token=", StringComparison.Ordinal)).Trim();
        var token = Uri.UnescapeDataString(link[(link.IndexOf("token=", StringComparison.Ordinal) + 6)..]);

        HttpClient Platform()
        {
            var client = Sandboxed.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Host = PlatformHost;
            client.DefaultRequestHeaders.Add("Origin", "https://" + PlatformHost);
            client.DefaultRequestHeaders.Add("X-CSRF", "1");
            return client;
        }

        (await Platform().PostAsJsonAsync("/api/v1/platform/auth/set-password", new { token, password })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var challenge = await (await Platform().PostAsJsonAsync("/api/v1/platform/auth/login", new { email, password })).Content.ReadFromJsonAsync<JsonElement>();
        var setup = await (await Platform().PostAsJsonAsync("/api/v1/platform/auth/2fa/setup", new { challenge = challenge.GetProperty("challenge").GetString() }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var secret = Base32.Decode(setup.GetProperty("manualKey").GetString()!);
        (await Platform().PostAsJsonAsync("/api/v1/platform/auth/2fa/confirm",
            new { challenge = challenge.GetProperty("challenge").GetString(), code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) })).StatusCode.Should().Be(HttpStatusCode.OK);

        await using var scope = Sandboxed.Services.CreateAsyncScope();
        var normalized = PlatformAdmin.Normalize(email);
        var id = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().PlatformAdmins.Where(a => a.NormalizedEmail == normalized).Select(a => a.Id).SingleAsync();
        return (id, secret);
    }
}
