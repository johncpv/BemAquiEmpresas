using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Privacy;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Finance;
using BemAqui.Platform.Application.Modules;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.AppApi;

/// <summary>
/// ATD-03b, integração (Testcontainers): <c>POST /api/v1/integration/quote-requests</c> com o token de aplicativo de verdade. Orçamento em rascunho
/// com a trilha do aplicativo e do atendente, aviso ao Comercial, idempotência (chave e id externo), limites por cliente e por empresa, 403 sem escopo
/// e sem módulo, IDOR e texto puro.
/// </summary>
public sealed class IntegrationQuoteRequestTests(BillingSlipFixture fixture) : IClassFixture<BillingSlipFixture>
{
    private const string Route = "/api/v1/integration/quote-requests";

    private sealed record Setup(HttpClient Owner, Guid OwnerId, Guid EditorId);

    private Setup? _setup;

    /// <summary>Perfil Fábrica (módulo <c>quotes</c>), <c>conecta</c> por exceção, o Proprietário (autorizador) e um usuário com <c>quotes.edit</c>.</summary>
    private async Task<Setup> SetupAsync()
    {
        if (_setup is not null)
        {
            return _setup;
        }

        await ReleaseAsync(quotes: true);
        var (ownerId, owner) = await fixture.ActorAsync(owner: true);
        var (editorId, _) = await fixture.ActorAsync(false, "quotes.view", "quotes.edit");
        _setup = new Setup(owner, ownerId, editorId);
        return _setup;
    }

    private async Task ReleaseAsync(bool quotes)
    {
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var modules = scope.ServiceProvider.GetRequiredService<TenantModuleService>();
            (await modules.ApplyProfileAsync(fixture.TenantA.Id, BusinessProfileCatalog.Factory, null, null)).IsSuccess.Should().BeTrue();
            (await modules.SaveAsync(fixture.TenantA.Id, [new ModuleReleaseChange("conecta", true), new ModuleReleaseChange("quotes", quotes)], null, null)).IsSuccess.Should().BeTrue();
        }

        fixture.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    /// <summary>Conexão ativa do aplicativo com os escopos dados (só o hash do token no banco); <c>conecta</c> revoga a conexão aberta anterior.</summary>
    private async Task<HttpClient> AppAsync(Guid grantor, IEnumerable<string> scopes, string clientId = "conecta", Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? factory = null)
    {
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var app = await db.ConnectedApps.FirstOrDefaultAsync(a => a.ClientId == clientId);
            if (app is null)
            {
                app = new ConnectedApp { ClientId = clientId, Name = clientId == "conecta" ? "Conecta" : clientId, RequiredModule = "conecta", CreatedAt = now };
                db.ConnectedApps.Add(app);
            }
            else
            {
                foreach (var open in await db.AppConnections.Where(c => c.AppId == app.Id && c.Status != AppConnectionStatus.Revoked).ToListAsync())
                {
                    open.Revoke(AppConnectionReason.Replaced, "teste", null, now);
                }
            }

            await db.SaveChangesAsync();
            var connection = AppConnection.Create(app.Id, grantor, scopes, "Fábrica de teste", now);
            db.AppConnections.Add(connection);
            db.AppTokens.Add(new AppToken
            {
                TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now,
                ExpiresAt = now + AppToken.AccessLifetime,
            });
            await db.SaveChangesAsync();
        }

        var client = (factory ?? fixture.Factory).CreateClient();
        client.DefaultRequestHeaders.Host = BillingSlipFixture.HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static readonly string[] Scopes = ["quotes.create", "parties.view"];

    private static HttpRequestMessage Request(Guid customer, string externalId, string text, Guid? key = null, string? attendant = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(new { customerId = customer, externalId, request = text }) };
        message.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        if (attendant is not null)
        {
            message.Headers.Add(OnBehalfOf.Header, attendant);
        }

        return message;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string Ext() => "atd-orc-" + Guid.NewGuid().ToString("N");

    private Task<Quote> QuoteAsync(Guid id) => fixture.QueryAsync(db => db.Quotes.AsNoTracking().SingleAsync(q => q.Id == id));

    [Fact]
    public async Task Cria_rascunho_com_origem_trilha_aviso_e_texto_puro()
    {
        var s = await SetupAsync();
        var customer = await BillingSlipFixture.CustomerAsync(s.Owner);
        var app = await AppAsync(s.OwnerId, Scopes);
        var text = "Quero um elevador <b>de 4 paradas</b>\u0007 para o prédio" + (char)0x202E + ".\r\n\r\n\r\n<script>alert(1)</script>Obrigado";

        var body = await Json(await app.SendAsync(Request(customer, Ext(), text, attendant: "att-77;Ana")), HttpStatusCode.Created);
        var id = body.GetProperty("id").GetGuid();
        body.GetProperty("number").GetString().Should().StartWith("ORC-");
        body.GetProperty("status").GetString().Should().Be("Draft");
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "number", "status", "createdAt");

        var quote = await QuoteAsync(id);
        quote.Status.Should().Be(QuoteStatus.Draft);
        quote.PartyId.Should().Be(customer);
        quote.Origin.Should().Be(QuoteOrigin.Conecta);
        quote.SourceAppId.Should().NotBeNull();
        quote.CreatedBy.Should().Be(s.OwnerId, "o autor é quem autorizou o aplicativo");
        quote.TotalPrice.Should().Be(0m);
        quote.Notes.Should().Be("Pedido de orçamento pelo Conecta:\nQuero um elevador de 4 paradas para o prédio.\n\nalert(1) Obrigado");
        (await fixture.QueryAsync(db => db.QuoteItems.CountAsync(i => i.QuoteId == id))).Should().Be(0);

        var origin = await fixture.QueryAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == "Quote" && a.EntityId == id.ToString()).Select(a => a.Origin).FirstAsync());
        origin.Should().StartWith("Integração Conecta (autorizada por ").And.EndWith(" · atendente Ana");

        var titles = await fixture.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == s.EditorId && n.Type == QuoteRequestService.NotificationType)
            .Select(n => new { n.Title, n.Link }).ToListAsync());
        titles.Should().ContainSingle(n => n.Link == "/app/orcamentos/" + id).Which.Title.Should().StartWith("Novo pedido de orçamento pelo Conecta: Cliente Boleto");

        // A lista do Comercial mostra a origem (chip "Pelo Conecta") e o texto segue editável.
        var list = await Json(await s.Owner.GetAsync($"/api/v1/quotes?q={quote.Number}"), HttpStatusCode.OK);
        list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id).GetProperty("origin").GetString().Should().Be("Conecta");
        var edited = await s.Owner.PutAsJsonAsync($"/api/v1/quotes/{id}", new { contactId = quote.ContactId, siteAddressId = quote.SiteAddressId, deliveryDays = (int?)null, notes = "Editado pelo Comercial", version = quote.Version });
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Idempotente_pela_chave_e_pelo_id_externo()
    {
        var s = await SetupAsync();
        var customer = await BillingSlipFixture.CustomerAsync(s.Owner);
        var app = await AppAsync(s.OwnerId, Scopes);
        var key = Guid.NewGuid();
        var ext = Ext();

        var first = await Json(await app.SendAsync(Request(customer, ext, "Portão de garagem", key)), HttpStatusCode.Created);
        var again = await Json(await app.SendAsync(Request(customer, ext, "Portão de garagem", key)), HttpStatusCode.Created);
        again.GetProperty("id").GetGuid().Should().Be(first.GetProperty("id").GetGuid(), "a mesma chave devolve a mesma resposta");

        var replay = await Json(await app.SendAsync(Request(customer, ext, "Portão de garagem")), HttpStatusCode.OK);
        replay.GetProperty("id").GetGuid().Should().Be(first.GetProperty("id").GetGuid(), "o mesmo id externo com o mesmo corpo não duplica");

        Code(await Json(await app.SendAsync(Request(customer, ext, "Outro texto", key)), HttpStatusCode.Conflict)).Should().Be("idempotency_key_reused");
        Code(await Json(await app.SendAsync(Request(customer, ext, "Outro texto")), HttpStatusCode.Conflict)).Should().Be("external_id_conflict");
        (await fixture.QueryAsync(db => db.Quotes.CountAsync(q => q.ExternalId == ext))).Should().Be(1);

        // Dono = aplicativo + empresa (INT-04 CA 6): reconectar mantém a idempotência.
        var reconnected = await AppAsync(s.OwnerId, Scopes);
        (await Json(await reconnected.SendAsync(Request(customer, ext, "Portão de garagem")), HttpStatusCode.OK)).GetProperty("id").GetGuid()
            .Should().Be(first.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Limite_de_3_por_cliente_em_24h_e_teto_diario_da_empresa()
    {
        var s = await SetupAsync();
        var customer = await BillingSlipFixture.CustomerAsync(s.Owner);
        var app = await AppAsync(s.OwnerId, Scopes);
        for (var i = 0; i < 3; i++)
        {
            await Json(await app.SendAsync(Request(customer, Ext(), "Pedido " + i)), HttpStatusCode.Created);
        }

        var limited = await app.SendAsync(Request(customer, Ext(), "Pedido 4"));
        Code(await Json(limited, HttpStatusCode.TooManyRequests)).Should().Be("rate_limited");
        limited.Headers.RetryAfter!.Delta!.Value.Should().BePositive();

        // M2: primeiro a cota do aplicativo no dia; depois o teto da empresa (segunda barreira). O Proprietário é avisado uma vez por dia.
        var start = BemAqui.BuildingBlocks.Time.BusinessTime.StartOfDayUtc(BemAqui.BuildingBlocks.Time.BusinessTime.Today(TimeProvider.System));
        var appId = await fixture.QueryAsync(db => db.Quotes.AsNoTracking().Where(q => q.PartyId == customer && q.SourceAppId != null).Select(q => q.SourceAppId!.Value).FirstAsync());
        var ofApp = await fixture.QueryAsync(db => db.Quotes.IgnoreQueryFilters().CountAsync(q => q.SourceAppId == appId && q.CreatedAt >= start));
        var all = await fixture.QueryAsync(db => db.Quotes.IgnoreQueryFilters().CountAsync(q => q.SourceAppId != null && q.CreatedAt >= start));
        var invariant = System.Globalization.CultureInfo.InvariantCulture;

        await using (var perApp = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Integrations:QuoteRequestDailyCapPerApp", ofApp.ToString(invariant))))
        {
            var cappedApp = await AppAsync(s.OwnerId, Scopes, factory: perApp);
            for (var i = 0; i < 2; i++)
            {
                var hit = await cappedApp.SendAsync(Request(await BillingSlipFixture.CustomerAsync(s.Owner), Ext(), "Pedido do aplicativo"));
                (await Json(hit, HttpStatusCode.TooManyRequests)).GetProperty("title").GetString().Should().Be(QuoteRequestService.AppLimitMessage);
                hit.Headers.RetryAfter!.Delta!.Value.Should().BePositive();
            }
        }

        await using (var company = fixture.Factory.WithWebHostBuilder(b => b.UseSetting("Integrations:QuoteRequestDailyCap", all.ToString(invariant))))
        {
            var cappedApp = await AppAsync(s.OwnerId, Scopes, factory: company);
            var daily = await cappedApp.SendAsync(Request(await BillingSlipFixture.CustomerAsync(s.Owner), Ext(), "Pedido da empresa"));
            (await Json(daily, HttpStatusCode.TooManyRequests)).GetProperty("title").GetString().Should().Be(QuoteRequestService.DailyLimitMessage);
            daily.Headers.RetryAfter!.Delta!.Value.Should().BePositive();
        }

        var warnings = await fixture.QueryAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == s.OwnerId && n.Type == QuoteRequestService.LimitNotificationType)
            .Select(n => n.Title).ToListAsync());
        warnings.Should().ContainSingle(t => t.StartsWith("O aplicativo ", StringComparison.Ordinal), "uma vez por dia, mesmo com dois estouros");
        warnings.Should().ContainSingle(t => t.StartsWith("A empresa ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pedidos_simultaneos_do_mesmo_cliente_nao_passam_do_limite()
    {
        var s = await SetupAsync();
        var customer = await BillingSlipFixture.CustomerAsync(s.Owner);
        var app = await AppAsync(s.OwnerId, Scopes);
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => app.SendAsync(Request(customer, Ext(), "Pedido paralelo " + i))));
        responses.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(3, "a trava por cliente serializa a contagem");
        responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests).Should().Be(3);
        (await fixture.QueryAsync(db => db.Quotes.CountAsync(q => q.PartyId == customer && q.SourceAppId != null))).Should().Be(3);
    }

    [Fact]
    public async Task Lgpd_exporta_o_texto_e_anonimiza_original_e_copia()
    {
        var s = await SetupAsync();
        var customer = await BillingSlipFixture.CustomerAsync(s.Owner);
        var app = await AppAsync(s.OwnerId, Scopes);
        var id = (await Json(await app.SendAsync(Request(customer, Ext(), "Elevador para minha casa, meu CPF é 123")), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        using var copyRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/quotes/{id}/copy")
        {
            Content = JsonContent.Create(new { partyId = (Guid?)null, contactId = (Guid?)null, siteAddressId = (Guid?)null }),
        };
        copyRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var copy = await s.Owner.SendAsync(copyRequest);
        var copyBody = await copy.Content.ReadAsStringAsync();
        copy.IsSuccessStatusCode.Should().BeTrue(copyBody);
        var copyId = JsonDocument.Parse(copyBody).RootElement.GetProperty("id").GetGuid();

        await using (var scope = await fixture.ScopeAsync())
        {
            var provider = scope.ServiceProvider.GetServices<IPersonalDataProvider>().OfType<CommercialPersonalDataProvider>().Single();
            var subject = new PersonalDataSubject(PersonalDataSubjectKind.Party, customer, "Cliente Boleto", [], PartyId: customer);
            var export = await provider.ExportAsync(new PersonalDataExportContext(subject, "LGPD-9", new HashSet<string>()));
            export!.Blocks.Single(b => b.Title == "Pedidos de orçamento enviados pelo aplicativo").Records.Should().ContainSingle()
                .Which.Fields.Should().Contain(f => f.Name == "Pedido" && f.Value == "Elevador para minha casa, meu CPF é 123");

            var plan = await provider.AnonymizeAsync(new PersonalDataAnonymizationContext(
                subject, "LGPD-9", DateOnly.FromDateTime(DateTime.UtcNow), PersonalDataRetention.Defaults, new Dictionary<string, DateOnly>()));
            plan!.Items.Should().Contain(i => i.Label == "Texto do pedido de orçamento enviado pelo aplicativo" && i.Count == 2);
        }

        var marker = PersonalDataMarker.Text("LGPD-9");
        foreach (var quoteId in new[] { id, copyId })
        {
            (await QuoteAsync(quoteId)).Notes.Should().Be("Pedido de orçamento pelo Conecta:\n" + marker);
        }
    }

    [Fact]
    public async Task Recusa_sem_escopo_IDOR_texto_vazio_e_campo_do_corpo()
    {
        var s = await SetupAsync();
        var customer = await BillingSlipFixture.CustomerAsync(s.Owner);
        var noScope = await AppAsync(s.OwnerId, ["parties.view"]);
        Code(await Json(await noScope.SendAsync(Request(customer, Ext(), "Texto")), HttpStatusCode.Forbidden)).Should().Be("insufficient_scope");

        var app = await AppAsync(s.OwnerId, Scopes);
        Code(await Json(await app.SendAsync(Request(Guid.NewGuid(), Ext(), "Texto")), HttpStatusCode.NotFound)).Should().Be("not_found");
        var supplier = await Json(await s.Owner.PostAsJsonAsync("/api/v1/parties", new
        {
            kind = "PJ", document = BillingSlipFixture.NewCnpj(), legalName = "Fornecedor " + Guid.NewGuid().ToString("N")[..6], tradeName = (string?)null, roles = new[] { "Supplier" },
        }), HttpStatusCode.Created);
        Code(await Json(await app.SendAsync(Request(supplier.GetProperty("id").GetGuid(), Ext(), "Texto")), HttpStatusCode.NotFound))
            .Should().Be("not_found", "sem o papel Cliente é o mesmo 404");

        Code(await Json(await app.SendAsync(Request(customer, Ext(), "<p> \u0007 </p>")), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        Code(await Json(await app.SendAsync(Request(customer, Ext(), new string('a', 2001))), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        Code(await Json(await app.SendAsync(Request(customer, "atd orc/1", "Texto")), HttpStatusCode.UnprocessableEntity)).Should().Be("validation", "B2: id externo fora de [A-Za-z0-9._:-]");
        using var extra = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = JsonContent.Create(new { customerId = customer, externalId = Ext(), request = "Texto", origin = "Backoffice" }),
        };
        extra.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await app.SendAsync(extra)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "origem nunca vem do corpo");
        using var noKey = new HttpRequestMessage(HttpMethod.Post, Route) { Content = JsonContent.Create(new { customerId = customer, externalId = Ext(), request = "Texto" }) };
        Code(await Json(await app.SendAsync(noKey), HttpStatusCode.BadRequest)).Should().Be("idempotency_key_required");
    }

    [Fact]
    public async Task Sem_o_modulo_de_orcamentos_responde_module_not_released()
    {
        var s = await SetupAsync();
        var customer = await BillingSlipFixture.CustomerAsync(s.Owner);
        var app = await AppAsync(s.OwnerId, Scopes);
        await ReleaseAsync(quotes: false);
        try
        {
            Code(await Json(await app.SendAsync(Request(customer, Ext(), "Texto")), HttpStatusCode.Forbidden)).Should().Be("module_not_released");
        }
        finally
        {
            await ReleaseAsync(quotes: true);
        }
    }
}
