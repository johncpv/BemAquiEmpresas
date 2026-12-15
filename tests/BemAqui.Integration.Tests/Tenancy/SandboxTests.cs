using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.BuildingBlocks.WhatsApp;
using BemAqui.Finance.Application;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Application.Incoming;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.Ai;
using BemAqui.Inventory.Application;
using BemAqui.Parties.Application;
using BemAqui.Parties.Contracts;
using BemAqui.Platform.Application.Modules;
using BemAqui.SharedKernel;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// INT-12a: empresa de teste no catálogo (marca imutável no banco), provisionamento, rotas do sandbox (404 fora dela), certificado recusado no middleware,
/// credencial pelo prefixo, saídas barradas (<c>SandboxEgressTests</c> do CA 17) e travas do convite. Um host com o sandbox ligado para a classe toda.
/// </summary>
public partial class SandboxTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Suffix = "sandbox.localhost";

    private WebApplicationFactory<Program> Sandboxed => tenancy.Shared("sandbox", b => b
        .UseSetting("Platform:Sandbox:Enabled", "true")
        .UseSetting("Platform:Sandbox:HostSuffix", Suffix)
        .UseSetting("Platform:Sandbox:MaxTenants", "200") // a classe cria mais de 20 empresas de teste no mesmo catálogo; o teto padrão (P8) segue 20
        .ConfigureTestServices(s => s.AddWebhookProvider(BemAqui.Integration.Tests.Webhooks.WebhookFixture.Token))); // M8: um provedor com rotação na tela

    private static string NewKey() => "sbx-" + Guid.NewGuid().ToString("N")[..10];

    private static async Task<ProvisioningResult> ProvisionAsync(ProvisionRequest request, WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ProvisioningService>().ProvisionAsync(request);
    }

    private static ProvisionRequest SandboxRequest(string key) =>
        new(key, "Parceiro X", null, string.Empty, "dev@parceiro.test", null, Sandbox: true);

    private async Task<Tenant> SandboxAsync()
    {
        var key = NewKey();
        var result = await ProvisionAsync(SandboxRequest(key), Sandboxed);
        result.Success.Should().BeTrue(result.Error);
        return await tenancy.FindAsync(key);
    }

    private static HttpClient ClientFor(WebApplicationFactory<Program> factory, string host)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Host = host;
        return client;
    }

    private async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        var resolver = Sandboxed.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        var info = (await resolver.FindByIdAsync(tenant.Id))!.Tenant;
        return await Sandboxed.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    /// <summary>CA 4, 5, 8 e 9: marca, host fixo, Proprietário gravado, plano fixo, aplicativos liberados e o pacote de exemplo sem dado pessoal.</summary>
    [Fact]
    public async Task Empresa_de_teste_nasce_marcada_com_host_fixo_e_dados_de_exemplo()
    {
        var tenant = await SandboxAsync();

        tenant.IsSandbox.Should().BeTrue();
        tenant.SandboxOwnerEmail.Should().Be("dev@parceiro.test");
        tenant.LegalName.Should().Be("Empresa de teste — Parceiro X");
        tenant.Document.Should().BeNull();
        tenant.DbName.Should().Be("tenant_" + tenant.Key.Replace('-', '_'));
        tenant.Domains.Should().ContainSingle().Which.Host.Should().Be(tenant.Key + "." + Suffix);
        tenant.BankProductionAllowed.Should().BeFalse();
        tenant.WebhookKey.Should().BeNull();

        var resolved = await Sandboxed.Services.GetRequiredService<ITenantResolver>().FindByIdAsync(tenant.Id);
        resolved!.IsSandbox.Should().BeTrue();
        resolved.IsReleased("partner_apps").Should().BeTrue("liberado por exceção manual na etapa Profile");
        resolved.IsReleased("conecta").Should().BeFalse();
        resolved.IsReleased("production").Should().BeFalse();

        await using var scope = await ScopeAsync(tenant);
        var sp = scope.ServiceProvider;
        var texts = new List<string?>();
        var company = await sp.GetRequiredService<IIdentityDb>().CompanyProfiles.AsNoTracking().SingleAsync();
        company.LegalName.Should().Be("Empresa de Teste Ltda");
        texts.AddRange([company.LegalName, company.Email, company.Phone]);
        var account = await sp.GetRequiredService<IFinanceDb>().BankAccounts.AsNoTracking().SingleAsync(a => a.Name == "Banco simulado");
        account.BankCode.Should().Be("999", "banco fictício do simulador (INT-12b CA 1)");
        account.Provider.Should().Be(BemAqui.Finance.Domain.BankProvider.Simulated);
        var simulated = await sp.GetRequiredService<IFinanceDb>().BankIntegrations.AsNoTracking().SingleAsync(i => i.BankAccountId == account.Id);
        simulated.Environment.Should().Be(BemAqui.Finance.Domain.BankEnvironment.Simulated);
        simulated.ClientIdCipher.Should().BeNull();
        simulated.CertificateCipher.Should().BeNull();
        var parties = await sp.GetRequiredService<IPartiesDb>().Parties.AsNoTracking().ToListAsync();
        parties.Select(p => p.LegalName).Should().BeEquivalentTo(["Cliente Exemplo 1 Ltda", "Cliente Exemplo 2 Ltda"]);
        parties.Should().OnlyContain(p => p.Kind == PartyKind.PJ && p.Phone == null);
        texts.AddRange(parties.SelectMany(p => new[] { p.LegalName, p.Email, p.Document, p.Phone }));
        (await sp.GetRequiredService<IInventoryDb>().Items.AsNoTracking().SingleAsync(i => i.Code == "EXEMPLO-SERVICO")).IsRecurring.Should().BeTrue();

        // Detector de dado pessoal (ADR 0058 §15) sobre o que o pacote grava: sem CPF, telefone, e-mail fora de exemplo.invalid.
        PersonalDataScan(texts).Should().BeEmpty();
    }

    /// <summary>CA 3 e 5: sandbox desligado recusa; sufixo reservado recusado para empresa real; prefixo amarrado à marca.</summary>
    [Fact]
    public async Task Provisionamento_recusa_sandbox_desligado_sufixo_reservado_e_prefixo_trocado()
    {
        (await ProvisionAsync(SandboxRequest(NewKey()), tenancy.Factory)).Success.Should().BeFalse("desligado por padrão");

        var real = "real-" + Guid.NewGuid().ToString("N")[..8];
        var reserved = await ProvisionAsync(new ProvisionRequest(real, "Real Ltda", "47.225.005/0001-86", real + "." + Suffix, "dono@real.test", null), Sandboxed);
        reserved.Success.Should().BeFalse();
        reserved.Error.Should().Contain(ProvisioningService.ReservedHostMessage);

        (await ProvisionAsync(new ProvisionRequest(NewKey(), "Real Ltda", "47.225.005/0001-86", "x" + Guid.NewGuid().ToString("N")[..6] + ".localhost", "dono@real.test", null), Sandboxed))
            .Success.Should().BeFalse("chave sbx- só com a marca");
    }

    /// <summary>CA 1: o banco segura a marca, a chave, o nome do banco, as travas e o domínio único, mesmo gravando por fora da aplicação.</summary>
    [Fact]
    public async Task Catalogo_segura_a_marca_e_as_travas_por_SQL()
    {
        var sandbox = await SandboxAsync();
        await using var connection = new NpgsqlConnection(tenancy.CatalogConnection);
        await connection.OpenAsync();

        async Task Refused(string sql, Guid id)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", id);
            var act = async () => await command.ExecuteNonQueryAsync();
            await act.Should().ThrowAsync<PostgresException>(sql);
        }

        await Refused("UPDATE catalog.tenants SET is_sandbox = false WHERE id = @id", sandbox.Id);
        await Refused("UPDATE catalog.tenants SET key = key || 'x' WHERE id = @id", sandbox.Id);
        await Refused("UPDATE catalog.tenants SET db_name = 'tenant_outro' WHERE id = @id", sandbox.Id);
        await Refused("UPDATE catalog.tenants SET bank_production_allowed = true WHERE id = @id", sandbox.Id);
        await Refused("UPDATE catalog.tenants SET webhook_key = 'abc' WHERE id = @id", sandbox.Id);
        await Refused("UPDATE catalog.tenants SET key = key || 'x' WHERE id = @id", tenancy.TenantA.Id);
        await Refused("UPDATE catalog.tenants SET is_sandbox = true WHERE id = @id", tenancy.TenantA.Id);
        await Refused("INSERT INTO catalog.tenant_domains (id, tenant_id, host, is_primary) VALUES (gen_random_uuid(), @id, 'outro.localhost', false)", sandbox.Id);
    }

    /// <summary>CA 3, 15 e 27: o grupo do sandbox responde 404 em empresa real (ativa ou suspensa) e com o sandbox desligado, antes de autenticar.</summary>
    [Fact]
    public async Task Rotas_do_sandbox_nao_existem_fora_da_empresa_de_teste()
    {
        var sandbox = await SandboxAsync();
        _ = Sandboxed.Server;
        var routes = Sandboxed.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(d => d.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => p.StartsWith(SandboxRoutes.Prefix, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        routes.Should().Contain(SandboxRoutes.Prefix + "/events", "varredura das rotas do host");
        var paths = routes.Append(SandboxRoutes.Prefix + "/qualquer").ToArray();
        var owner = ClientFor(Sandboxed, "a.localhost");
        owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await tenancy.TokenAsync(tenancy.TenantA, "a.localhost"));
        foreach (var path in paths)
        {
            (await ClientFor(Sandboxed, "a.localhost").PostAsJsonAsync(path, new { type = "ping" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await owner.PostAsJsonAsync(path, new { type = "ping" })).StatusCode.Should().Be(HttpStatusCode.NotFound, "mesmo com token válido");
            var off = await ClientFor(tenancy.Factory, sandbox.Domains[0].Host).PostAsJsonAsync(path, new { type = "ping" });
            off.StatusCode.Should().Be(HttpStatusCode.NotFound, "sandbox desligado: 404, não 403 de suspensa");
        }

        await tenancy.SetStatusAsync(tenancy.TenantB.Id, suspended: true);
        try
        {
            Sandboxed.Services.GetRequiredService<ITenantResolver>().Invalidate();
            (await ClientFor(Sandboxed, "b.localhost").PostAsJsonAsync(paths[0], new { type = "ping" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await tenancy.SetStatusAsync(tenancy.TenantB.Id, suspended: false);
            Sandboxed.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }

        // Na empresa de teste a rota existe e exige aplicativo.
        (await ClientFor(Sandboxed, sandbox.Domains[0].Host).PostAsJsonAsync(paths[0], new { type = "ping" })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>CA 12: certificado e credencial real recusados no middleware, sem login e antes do endpoint (409, não 401 nem 400 do formulário).</summary>
    [Fact]
    public async Task Certificado_e_recusado_antes_de_ler_o_corpo()
    {
        var sandbox = await SandboxAsync();
        var host = sandbox.Domains[0].Host;
        foreach (var (method, path) in new[]
                 {
                     (HttpMethod.Post, "/api/v1/fiscal/settings/certificate"), (HttpMethod.Put, "/api/v1/settings/integrations/inter/" + Guid.NewGuid()),
                     (HttpMethod.Post, "/api/v1/settings/integrations/inter/" + Guid.NewGuid() + "/rotate"),
                 })
        {
            var body = new CertificateContent();
            using var request = new HttpRequestMessage(method, path) { Content = body };
            var response = await ClientFor(Sandboxed, host).SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.Conflict, path);
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(SandboxErrors.LiveOnlyCode);
        }
    }

    /// <summary>CA 12 (prova pedida): o middleware recusa com o corpo intocado; o stream lança se alguém ler um byte.</summary>
    [Fact]
    public async Task Middleware_recusa_certificado_sem_ler_um_byte()
    {
        var sandbox = await SandboxAsync();
        await using var scope = Sandboxed.Services.CreateAsyncScope();
        var resolver = Sandboxed.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        var nextCalled = false;
        var middleware = new BemAqui.Host.Tenancy.TenantResolutionMiddleware(_ => { nextCalled = true; return Task.CompletedTask; }, resolver,
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BemAqui.Host.Tenancy.PlatformHostOptions>>(),
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SandboxOptions>>(),
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<BemAqui.Platform.Application.Marketplaces.MarketplacePlatformOptions>>());
        var body = new TrapStream();
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Method = "POST";
        context.Request.Host = new Microsoft.AspNetCore.Http.HostString(sandbox.Domains[0].Host);
        context.Request.Path = "/api/v1/fiscal/settings/certificate";
        context.Request.ContentType = "multipart/form-data; boundary=x";
        context.Request.Body = body;
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context, new TenantContextHolder());

        context.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        body.BytesRead.Should().Be(0);
        nextCalled.Should().BeFalse();
    }

    /// <summary>CA 23: só pelo prefixo, antes do hash e sem olhar o client_id: o corpo é igual para cliente real ou inventado.</summary>
    [Fact]
    public async Task Segredo_do_ambiente_errado_responde_igual_pelo_prefixo()
    {
        var sandbox = await SandboxAsync();
        async Task<(HttpStatusCode Status, string Body)> TokenAsync(string host, string clientId, string secret)
        {
            var client = ClientFor(Sandboxed, host);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(clientId + ":" + secret)));
            var response = await client.PostAsync("/api/v1/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = "x" }));
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var sandboxHost = sandbox.Domains[0].Host;
        var live1 = await TokenAsync(sandboxHost, "inventado-1", "bqa_live_" + new string('a', 40));
        var live2 = await TokenAsync(sandboxHost, "conecta", "bqa_live_" + new string('b', 40));
        live1.Status.Should().Be(HttpStatusCode.Unauthorized);
        live1.Body.Should().Be(live2.Body);
        JsonDocument.Parse(live1.Body).RootElement.GetProperty("code").GetString().Should().Be(SandboxErrors.LiveOnlyCode);
        JsonDocument.Parse(live1.Body).RootElement.GetProperty("error").GetString().Should().Be("invalid_client");

        var test = await TokenAsync("a.localhost", "inventado-2", "bqa_test_" + new string('c', 40));
        test.Status.Should().Be(HttpStatusCode.Unauthorized);
        JsonDocument.Parse(test.Body).RootElement.GetProperty("code").GetString().Should().Be(SandboxErrors.SandboxOnlyCode);
    }

    /// <summary>
    /// CA 10 a 13 (<c>SandboxEgressTests</c>): numa empresa de teste, banco, emissor, IA, WhatsApp, webhooks da empresa, importação fiscal e Conecta recusam
    /// antes de qualquer saída; o transporte SMTP dos tenants recusa sem tenant e o e-mail não liberado.
    /// </summary>
    [Fact]
    public async Task Saidas_barradas_recusam_na_empresa_de_teste()
    {
        var sandbox = await SandboxAsync();
        await using var scope = await ScopeAsync(sandbox);
        var sp = scope.ServiceProvider;

        (await sp.GetRequiredService<BankIntegrationService>().EffectsAllowedAsync(Guid.NewGuid())).Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode);
        // INT-12b CA 6: o emissor deixou de ser recusado e passou a ser simulado (sem rede).
        (await sp.GetRequiredService<FiscalEmitterAccess>().CurrentAsync()).Value.Should().BeOfType<BemAqui.Fiscal.Application.Emitter.SimulatedFiscalEmitter>();
        (await sp.GetRequiredService<OutboundSubscriptionService>().UpdateAsync(Guid.NewGuid(), new OutboundSubscriptionInput("https://x.test", null)))
            .Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode);
        (await sp.GetRequiredService<IncomingInvoiceService>().ImportAsync("nota.xml", [1, 2, 3])).Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode);
        (await sp.GetRequiredService<WhatsAppDispatcher>().ChannelAsync()).Reason.Should().Be(SandboxErrors.UnavailableMessage);
        foreach (var provider in sp.GetServices<IAiProvider>())
        {
            var ask = () => provider.CompleteAsync(new AiRequest("modelo", new Secret("chave"), "sistema", "pergunta", 10), CancellationToken.None);
            (await ask.Should().ThrowAsync<AiProviderException>()).Which.Kind.Should().Be(AiFailureKind.Unavailable);
        }

        var modules = sp.GetRequiredService<TenantModuleService>();
        (await modules.SaveAsync(sandbox.Id, [new ModuleReleaseChange("conecta", true)], null, null)).Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode);

        var smtp = sp.GetRequiredService<IEmailTransport>();
        var mail = new OutgoingEmail("dev@parceiro.test", new RenderedEmail("assunto", "<p>x</p>", "x"));
        await FluentActions.Awaiting(() => smtp.SendAsync(mail, CancellationToken.None)).Should().ThrowAsync<SandboxRefusedException>("sem tenant no e-mail");
        await FluentActions.Awaiting(() => smtp.SendAsync(mail with { TenantId = sandbox.Id }, CancellationToken.None)).Should().ThrowAsync<SandboxRefusedException>("não liberado pela guarda");
    }

    /// <summary>CA 9 (P7b) e 14: CPF só da lista; convite só para o endereço do Proprietário, o domínio do contato técnico ou endereço aprovado.</summary>
    [Fact]
    public async Task Cpf_e_convite_seguem_as_travas_da_empresa_de_teste()
    {
        var sandbox = await SandboxAsync();
        await using var scope = await ScopeAsync(sandbox);
        var sp = scope.ServiceProvider;
        var parties = sp.GetRequiredService<PartyService>();
        CreatePartyRequest Pf(string cpf) => new(PartyKind.PF, cpf, "Pessoa Teste", null, [PartyRoleKind.Customer]);
        (await parties.CreateAsync(Pf("390.533.447-05"))).Error!.Code.Should().Be(SandboxErrors.TestDocumentRequiredCode);
        (await parties.CreateAsync(Pf(SandboxDocuments.TestCpfs[0]))).IsSuccess.Should().BeTrue();

        // M2: o padrão é o endereço exato; o domínio do Proprietário não abre o domínio.
        var gate = sp.GetRequiredService<SandboxInviteGate>();
        (await gate.RefusalAsync("dev@parceiro.test", newUser: true)).Should().BeNull();
        (await gate.RefusalAsync("colega@parceiro.test", newUser: true))!.Code.Should().Be(SandboxErrors.InviteNeedsApprovalCode);
        (await gate.RefusalAsync("alguem@outro.test", newUser: true))!.Code.Should().Be(SandboxErrors.InviteNeedsApprovalCode);
    }

    private static List<string> PersonalDataScan(IEnumerable<string?> texts)
    {
        var found = new List<string>();
        foreach (var text in texts.OfType<string>())
        {
            var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length == 11 && BrazilianDocuments.IsValidCpf(digits))
            {
                found.Add("CPF: " + text);
            }

            if (text.Contains('@', StringComparison.Ordinal) && !text.EndsWith("@exemplo.invalid", StringComparison.Ordinal))
            {
                found.Add("e-mail: " + text);
            }

            if (digits.Length is >= 10 and <= 13 && !BrazilianDocuments.IsValidCpf(digits))
            {
                found.Add("telefone?: " + text);
            }
        }

        return found;
    }

    /// <summary>Corpo que conta os bytes lidos e lança se passar de zero.</summary>
    private sealed class TrapStream : Stream
    {
        public int BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Trap();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Trap());
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Trap());
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Trap()
        {
            BytesRead++;
            throw new InvalidOperationException("O corpo do certificado foi lido.");
        }
    }

    /// <summary>Formulário com um arquivo de certificado fictício.</summary>
    private sealed class CertificateContent : HttpContent
    {
        public CertificateContent() => Headers.ContentType = new MediaTypeHeaderValue("multipart/form-data") { Parameters = { new NameValueHeaderValue("boundary", "x") } };

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync("--x\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.pfx\"\r\n\r\nABC\r\n--x--\r\n"u8.ToArray()).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }
}
