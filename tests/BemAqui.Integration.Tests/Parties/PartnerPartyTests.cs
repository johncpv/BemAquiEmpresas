using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Parties;

/// <summary>
/// INT-07a: cliente pagador pela API dos aplicativos parceiros (<c>PUT/GET /api/v1/integration/parties/{externalId}</c>, contrato <c>partner-finance-v1</c>), com
/// parceiros do catálogo de verdade e token gravado pelo hash. Cada teste prova um grupo de critérios: criar e reler (CA 1, 5, 6, 7), ligar sem sobrescrever contato
/// nem devolvê-lo (CA 2), documento (CA 3 e 4), isolamento entre dois aplicativos (CA 5), prestador e cadastro inativo (CA 8), escopo por operação, limite de consultas
/// e ausência de dado pessoal em evento e na ligação.
/// </summary>
public class PartnerPartyTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string ConectaSecret = "segredo-do-conecta";
    private const string Base = "/api/v1/integration/parties/";

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros-clientes", b =>
    {
        b.UseSetting("Integrations:Conecta:StartUrl", "https://conecta.test/conectar");
        b.UseSetting("Integrations:Conecta:RedirectUris:0", "https://conecta.test/oauth/callback");
        b.UseSetting("Integrations:Conecta:ClientSecretHash", Sha(ConectaSecret));
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.UseSetting("Integrations:PartnerApps:StaleGrace", "00:00:00");
    });

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> QueryAsync<T>(Func<TenantDbContext, Task<T>> query)
    {
        await using var scope = await ScopeAsync();
        return await query(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task SetModulesAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id,
            [new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, true), new ModuleReleaseChange("parties", true)], null, null)).IsSuccess.Should().BeTrue();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private static string NewId(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task AddPartnerAsync(string clientId)
    {
        var app = new PartnerApp
        {
            ClientId = clientId, Name = "Parceiro " + clientId, StartUrl = "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"],
            AllowedScopes = ["parties.view", "parties.create", "parties.edit"], EventTypes = [], Status = PartnerAppStatus.Homologated, CreatedAt = DateTimeOffset.UtcNow,
            WebhookUrl = string.Empty, UpdatedAt = DateTimeOffset.UtcNow,
        };
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            db.PartnerApps.Add(app);
            db.PartnerAppSecrets.Add(new PartnerAppSecret
            {
                PartnerAppId = app.Id, Environment = PartnerAppEnvironment.Production, SecretHash = Sha(clientId + "-s"), CreatedAt = DateTimeOffset.UtcNow,
            });
            db.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantA.Id, PartnerAppId = app.Id, ReleasedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await Factory.Services.GetRequiredService<IPartnerAppCatalog>().RefreshAsync();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private async Task<Guid> OwnerIdAsync()
    {
        var (id, _) = await tenancy.SeedUserAsync(tenancy.TenantA, "par" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
        db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        return id;
    }

    /// <summary>Aplicativo parceiro novo, conectado com os escopos dados (conexão e token gravados como a troca do código grava).</summary>
    private async Task<HttpClient> AppAsync(string clientId, params string[] scopes)
    {
        await SetModulesAsync();
        await AddPartnerAsync(clientId);
        var grantor = await OwnerIdAsync();
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
        var connection = AppConnection.Create(app.Id, grantor, scopes, "Empresa de teste", now);
        db.AppConnections.Add(connection);
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        await db.SaveChangesAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static readonly string[] AllScopes = ["parties.view", "parties.create", "parties.edit"];

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string externalId, object body, Guid? key = null, bool withKey = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, Base + externalId) { Content = JsonContent.Create(body) };
        if (withKey)
        {
            request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        }

        return client.SendAsync(request);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string NewCnpj()
    {
        var digits = Guid.NewGuid().ToString("N").Where(char.IsAsciiDigit).Concat("12345678").Take(8).Select(c => c - '0').Concat([0, 0, 0, 1]).ToList();
        int Dv(int[] weights) { var r = digits.Select((x, i) => x * weights[i]).Sum() % 11; return r < 2 ? 0 : 11 - r; }
        digits.Add(Dv([5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]));
        digits.Add(Dv([6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]));
        return string.Concat(digits);
    }

    private static string NewCpf()
    {
        var d = Enumerable.Range(0, 9).Select(_ => RandomNumberGenerator.GetInt32(10)).ToList();
        d[0] = d.Distinct().Count() == 1 ? (d[0] + 1) % 10 : d[0];
        int Dv(int length)
        {
            var sum = 0;
            for (var i = 0; i < length; i++)
            {
                sum += d[i] * (length + 1 - i);
            }

            return sum % 11 < 2 ? 0 : 11 - (sum % 11);
        }

        d.Add(Dv(9));
        d.Add(Dv(10));
        return string.Concat(d);
    }

    private async Task<Guid> SeedPartyAsync(string document, PartyKind kind, string name, string? email, bool active, params PartyRoleKind[] roles)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var party = new Party { Kind = kind, Document = document, LegalName = name, Email = email, IsActive = active, CreatedAt = DateTimeOffset.UtcNow };
        foreach (var role in roles)
        {
            party.Roles.Add(new PartyRole { PartyId = party.Id, Role = role });
        }

        db.Parties.Add(party);
        await db.SaveChangesAsync();
        return party.Id;
    }

    [Fact]
    public async Task Cria_PJ_e_PF_como_cliente_e_le_pelo_externalId_com_CPF_mascarado_e_contato_marcado()
    {
        var app = await AppAsync(NewId("cria"), AllScopes);
        var (cnpj, cpf) = (NewCnpj(), NewCpf());
        var (pj, pf) = (NewId("pj"), NewId("pf"));

        var created = await BodyAsync(await PutAsync(app, pj, new { document = cnpj, legalName = "Empresa Pagadora Ltda", email = "financeiro@pagadora.com.br", phone = "+5511988887777" }), HttpStatusCode.Created);
        created.GetProperty("status").GetString().Should().Be("created", "CA 1");
        created.GetProperty("kind").GetString().Should().Be("PJ");
        created.TryGetProperty("id", out _).Should().BeFalse("o aplicativo nunca recebe o id do ERP");
        created.TryGetProperty("email", out _).Should().BeFalse();
        var person = await BodyAsync(await PutAsync(app, pf, new { document = cpf, legalName = "Maria da Silva Oliveira", email = "maria@exemplo.com.br" }), HttpStatusCode.Created);
        person.GetProperty("status").GetString().Should().Be("created");

        var read = await BodyAsync(await app.GetAsync(Base + pf), HttpStatusCode.OK);
        read.GetProperty("document").GetString().Should().Be($"***.{cpf[3..6]}.{cpf[6..9]}-**", "CA 7: CPF mascarado");
        read.GetProperty("name").GetString().Should().Be("Maria S. O.", "pessoa física abreviada, como na busca por documento");
        read.TryGetProperty("status", out _).Should().BeFalse("o GET não traz o status do PUT");
        var readPj = await BodyAsync(await app.GetAsync(Base + pj), HttpStatusCode.OK);
        readPj.GetProperty("name").GetString().Should().Be("Empresa Pagadora Ltda");

        var saved = await QueryAsync(db => db.Parties.Include(p => p.Roles).SingleAsync(p => p.Document == cnpj));
        saved.Roles.Select(r => r.Role).Should().Equal(PartyRoleKind.Customer);
        saved.EmailSetByApp.Should().BeTrue("CA 6: contato gravado por aplicativo fica marcado");
        saved.PhoneSetByApp.Should().BeTrue();
    }

    [Fact]
    public async Task Documento_invalido_responde_422_e_outro_documento_no_mesmo_externalId_responde_409()
    {
        var app = await AppAsync(NewId("doc"), AllScopes);
        var id = NewId("cli");
        var invalid = await BodyAsync(await PutAsync(app, id, new { document = "12345678900", legalName = "Alguém" }), HttpStatusCode.UnprocessableEntity);
        invalid.GetProperty("code").GetString().Should().Be("validation", "CA 3");
        (await app.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.NotFound, "documento inválido não cria nada");

        var cnpj = NewCnpj();
        (await PutAsync(app, id, new { document = cnpj, legalName = "Cliente Fixo SA" })).StatusCode.Should().Be(HttpStatusCode.Created);
        var other = await BodyAsync(await PutAsync(app, id, new { document = NewCnpj(), legalName = "Cliente Fixo SA" }), HttpStatusCode.Conflict);
        other.GetProperty("code").GetString().Should().Be("field_change_requires_backoffice", "CA 4");
        (await QueryAsync(db => db.Parties.CountAsync(p => p.Document == cnpj))).Should().Be(1);

        var again = await BodyAsync(await PutAsync(app, id, new { document = cnpj, legalName = "Outro Nome Ltda" }), HttpStatusCode.OK);
        again.GetProperty("status").GetString().Should().Be("updated");
        again.GetProperty("name").GetString().Should().Be("Cliente Fixo SA", "o nome só muda no ERP");
    }

    [Fact]
    public async Task Documento_que_ja_existe_liga_ao_cadastro_sem_gravar_nem_devolver_contato()
    {
        var app = await AppAsync(NewId("liga"), AllScopes);
        var cnpj = NewCnpj();
        var partyId = await SeedPartyAsync(cnpj, PartyKind.PJ, "Cadastro do ERP Ltda", "financeiro@erp-original.com.br", true, PartyRoleKind.Customer, PartyRoleKind.Supplier);

        var matched = await PutAsync(app, NewId("cli"), new { document = cnpj, legalName = "Nome do Aplicativo", email = "outro@aplicativo.com", phone = "11977776666" });
        var text = await matched.Content.ReadAsStringAsync();
        matched.StatusCode.Should().Be(HttpStatusCode.OK, text);
        JsonDocument.Parse(text).RootElement.GetProperty("status").GetString().Should().Be("matched", "CA 2");
        text.Should().NotContain("erp-original", "o contato do cadastro nunca volta").And.NotContain(partyId.ToString());

        var party = await QueryAsync(db => db.Parties.AsNoTracking().SingleAsync(p => p.Id == partyId));
        party.Email.Should().Be("financeiro@erp-original.com.br", "contato preenchido não é sobrescrito, e sem erro");
        party.LegalName.Should().Be("Cadastro do ERP Ltda");
        party.Phone.Should().BeNull("revisão de segurança: no matched o contato do aplicativo é ignorado, sem erro");
        party.PhoneSetByApp.Should().BeFalse();
        party.EmailSetByApp.Should().BeFalse();
        (await QueryAsync(db => db.Parties.CountAsync(p => p.Document == cnpj))).Should().Be(1, "liga, não duplica");
    }

    [Fact]
    public async Task ExternalId_de_outro_aplicativo_responde_404_e_cada_aplicativo_tem_a_sua_ligacao()
    {
        var one = await AppAsync(NewId("um"), AllScopes);
        var two = await AppAsync(NewId("dois"), AllScopes);
        var (id, cnpj) = (NewId("compartilhado"), NewCnpj());
        (await PutAsync(one, id, new { document = cnpj, legalName = "Cliente do Um Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);

        (await two.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.NotFound, "CA 5: nunca diz que o externalId existe em outro aplicativo");
        var own = await BodyAsync(await PutAsync(two, id, new { document = cnpj, legalName = "Cliente do Dois Ltda" }), HttpStatusCode.OK);
        own.GetProperty("status").GetString().Should().Be("matched", "o segundo aplicativo liga o que já existe, sem enxergar a ligação do primeiro");
        (await two.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await QueryAsync(db => db.PartyExternalRefs.CountAsync(r => r.ExternalId == id))).Should().Be(2);

        // O segundo aplicativo não muda o documento do externalId dele, e o do primeiro continua o mesmo.
        (await PutAsync(two, id, new { document = NewCnpj(), legalName = "X Ltda" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await one.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await two.GetAsync(Base + "nao-existe")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Cadastro_que_nao_e_so_cliente_ou_esta_inativo_nao_e_ligado_e_o_409_nao_leva_id_nem_motivo()
    {
        var app = await AppAsync(NewId("papel"), AllScopes);
        var (prestador, fornecedor, inativo, comum) = (NewCpf(), NewCnpj(), NewCnpj(), NewCnpj());
        await SeedPartyAsync(prestador, PartyKind.PF, "Prestador de Obra", null, true, PartyRoleKind.Customer, PartyRoleKind.Installer);
        var supplier = await SeedPartyAsync(fornecedor, PartyKind.PJ, "Fornecedor Ltda", null, true, PartyRoleKind.Supplier);
        await SeedPartyAsync(inativo, PartyKind.PJ, "Cliente Inativo Ltda", null, false, PartyRoleKind.Customer);
        await SeedPartyAsync(comum, PartyKind.PJ, "Cliente Comum Ltda", null, true, PartyRoleKind.Customer, PartyRoleKind.Installer);

        foreach (var document in new[] { prestador, fornecedor, inativo })
        {
            var response = await PutAsync(app, NewId("x"), new { document, legalName = "Qualquer Nome" });
            var text = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.Conflict, text);
            JsonDocument.Parse(text).RootElement.GetProperty("code").GetString().Should().Be("party_exists");
            text.Should().NotContain("existingId").And.NotContain(supplier.ToString());
        }

        (await PutAsync(app, NewId("pj"), new { document = comum, legalName = "Cliente Comum Ltda" })).StatusCode.Should().Be(HttpStatusCode.OK, "PJ com outro papel além de cliente é ligada");
        (await QueryAsync(db => db.PartyExternalRefs.CountAsync(r => r.ExternalId.StartsWith("x-")))).Should().Be(0, "nenhuma ligação foi gravada nos casos recusados");
    }

    [Fact]
    public async Task Escopo_e_por_operacao_criar_pede_create_e_ligar_ou_completar_pede_edit()
    {
        var viewOnly = await AppAsync(NewId("vista"), "parties.view");
        var createOnly = await AppAsync(NewId("cria"), "parties.view", "parties.create");
        var doc = NewCnpj();
        var body = new { document = doc, legalName = "Cliente Escopo Ltda" };

        var refused = await BodyAsync(await PutAsync(viewOnly, NewId("a"), body), HttpStatusCode.Forbidden);
        refused.GetProperty("code").GetString().Should().BeOneOf("insufficient_scope", "forbidden");

        var id = NewId("novo");
        (await PutAsync(createOnly, id, body)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await createOnly.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.OK, "view conferido");
        var noEdit = await BodyAsync(await PutAsync(createOnly, id, new { document = doc, legalName = "Cliente Escopo Ltda", email = "a@b.com" }), HttpStatusCode.Forbidden);
        noEdit.GetProperty("code").GetString().Should().Be("insufficient_scope");
        noEdit.GetProperty("scope").GetString().Should().Be("parties.edit", "completar contato pede parties.edit");

        var cnpj = NewCnpj();
        await SeedPartyAsync(cnpj, PartyKind.PJ, "Já Existe Ltda", null, true, PartyRoleKind.Customer);
        var link = await BodyAsync(await PutAsync(createOnly, NewId("b"), new { document = cnpj, legalName = "Já Existe Ltda" }), HttpStatusCode.Forbidden);
        link.GetProperty("scope").GetString().Should().Be("parties.edit", "ligar a cadastro existente pede parties.edit");
        (await viewOnly.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.NotFound, "outro aplicativo");
    }

    [Fact]
    public async Task Sem_Idempotency_Key_responde_400_e_a_mesma_chave_devolve_a_resposta_original()
    {
        var app = await AppAsync(NewId("idem"), AllScopes);
        var (id, body) = (NewId("cli"), new { document = NewCnpj(), legalName = "Cliente Idempotente Ltda" });
        var missing = await BodyAsync(await PutAsync(app, id, body, withKey: false), HttpStatusCode.BadRequest);
        missing.GetProperty("code").GetString().Should().Be("idempotency_key_required");

        var key = Guid.NewGuid();
        var first = await PutAsync(app, id, body, key);
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        var replay = await PutAsync(app, id, body, key);
        replay.StatusCode.Should().Be(HttpStatusCode.Created, "a resposta original, não um 'updated'");
        (await replay.Content.ReadAsStringAsync()).Should().Contain("\"created\"");
    }

    [Fact]
    public async Task Campo_fora_do_contrato_como_chave_pix_papel_ou_banco_e_recusado()
    {
        var app = await AppAsync(NewId("lgpd"), AllScopes);
        var document = NewCpf();
        foreach (var extra in new[] { "pixKey", "role", "bankAccount", "roles" })
        {
            var response = await PutAsync(app, NewId("x"), new Dictionary<string, object?> { ["document"] = document, ["legalName"] = "Pessoa Pagadora", [extra] = "valor" });
            ((int)response.StatusCode).Should().BeInRange(400, 422, extra);
        }

        (await QueryAsync(db => db.Parties.CountAsync(p => p.Document == document))).Should().Be(0, "nada foi criado");
    }

    [Fact]
    public async Task Ligar_por_documento_gasta_o_limite_de_consultas_e_ler_ou_validar_nao()
    {
        // O limite por minuto (30 por conexão, o mesmo das buscas de cliente) vale para cada ligação nova por documento; a 31ª recebe 429 com Retry-After.
        var app = await AppAsync(NewId("limite"), AllScopes);
        var first = NewId("primeiro");
        (await PutAsync(app, first, new { document = NewCnpj(), legalName = "Cliente Limite Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        for (var i = 1; i < 30; i++)
        {
            (await PutAsync(app, NewId("l"), new { document = NewCnpj(), legalName = "Cliente Limite Ltda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var limited = await PutAsync(app, NewId("l"), new { document = NewCnpj(), legalName = "Cliente Limite Ltda" });
        (await BodyAsync(limited, HttpStatusCode.TooManyRequests)).GetProperty("code").GetString().Should().Be("rate_limited");
        limited.Headers.Contains("Retry-After").Should().BeTrue();
        (await PutAsync(app, first, new { document = (string?)null, legalName = "Cliente Limite Ltda" })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "validação não gasta consulta");
        (await app.GetAsync(Base + first)).StatusCode.Should().Be(HttpStatusCode.OK, "ler não gasta consulta");
    }

    [Fact]
    public async Task Nenhum_aviso_nem_auditoria_da_ligacao_leva_nome_documento_ou_contato()
    {
        var app = await AppAsync(NewId("aviso"), AllScopes);
        var (id, cpf) = (NewId("cli"), NewCpf());
        (await PutAsync(app, id, new { document = cpf, legalName = "Joana Pagadora Sobrenome", email = "joana.pagadora@exemplo.com.br", phone = "11955554444" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await app.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.OK);

        var sensitive = new[] { cpf, "Joana", "Pagadora", "joana.pagadora@exemplo.com.br", "11955554444" };
        var outbox = await QueryAsync(db => db.OutboxMessages.AsNoTracking().Select(m => m.Payload).ToListAsync());
        outbox.Should().NotContain(p => sensitive.Any(s => p.Contains(s, StringComparison.Ordinal)), "CA 7: nenhum evento leva dado pessoal do cliente");
        var refEntries = await QueryAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == nameof(PartyExternalRef)).ToListAsync());
        refEntries.Should().NotBeEmpty("a ligação é auditada");
        refEntries.Should().OnlyContain(a => a.Origin != null && a.Origin.StartsWith("Integração "), "com a origem do aplicativo");
        refEntries.Should().NotContain(a => sensitive.Any(s => a.Changes.Contains(s, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Dois_PUT_simultaneos_do_mesmo_externalId_deixam_um_cadastro_e_um_vinculo()
    {
        var app = await AppAsync(NewId("conc"), AllScopes);
        var (id, cnpj) = (NewId("cli"), NewCnpj());
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PutAsync(app, id, new { document = cnpj, legalName = "Cliente Concorrente Ltda" })));

        responses.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created || s == HttpStatusCode.OK || s == HttpStatusCode.Conflict);
        responses.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);
        (await QueryAsync(db => db.Parties.CountAsync(p => p.Document == cnpj))).Should().Be(1, "nenhum cadastro órfão");
        (await QueryAsync(db => db.PartyExternalRefs.CountAsync(r => r.ExternalId == id))).Should().Be(1);
    }

    [Fact]
    public async Task ExternalId_que_e_CPF_ou_CNPJ_valido_e_recusado_com_422()
    {
        var app = await AppAsync(NewId("pii"), AllScopes);
        foreach (var bad in new[] { NewCpf(), NewCnpj() })
        {
            var response = await PutAsync(app, bad, new { document = NewCnpj(), legalName = "Cliente Qualquer Ltda" });
            (await BodyAsync(response, HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be("validation");
        }
    }

    [Fact]
    public async Task Anonimizar_a_pessoa_fisica_apaga_a_ligacao_e_o_aplicativo_nao_enxerga_mais_o_cadastro()
    {
        var app = await AppAsync(NewId("anon"), AllScopes);
        var (id, cpf) = (NewId("cli"), NewCpf());
        (await PutAsync(app, id, new { document = cpf, legalName = "Pessoa Anonimizada" })).StatusCode.Should().Be(HttpStatusCode.Created);
        var partyId = await QueryAsync(db => db.Parties.Where(p => p.Document == cpf).Select(p => p.Id).SingleAsync());

        await using (var scope = await ScopeAsync())
        {
            var provider = scope.ServiceProvider.GetServices<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider>().Single(p => p.Module == "parties");
            var subject = new BemAqui.BuildingBlocks.Privacy.PersonalDataSubject(BemAqui.SharedKernel.PersonalDataSubjectKind.Party, partyId, "Pessoa Anonimizada", [], cpf, PartyId: partyId);
            var context = new BemAqui.BuildingBlocks.Privacy.PersonalDataAnonymizationContext(subject, "LGPD-9", DateOnly.FromDateTime(DateTime.UtcNow),
                BemAqui.BuildingBlocks.Privacy.PersonalDataRetention.Defaults, new Dictionary<string, DateOnly>());
            var plan = await provider.PlanAnonymizationAsync(context);
            plan!.Items.Should().Contain(i => i.Label.StartsWith("Ligações com aplicativos") && i.Count == 1);
            (await provider.AnonymizeAsync(context))!.Items.Should().NotBeEmpty();
        }

        (await QueryAsync(db => db.PartyExternalRefs.CountAsync(r => r.PartyId == partyId))).Should().Be(0, "a ligação some com a anonimização");
        (await app.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Pessoa_fisica_ligada_que_ganha_papel_de_prestador_deixa_de_ser_visivel_e_atualizavel()
    {
        var app = await AppAsync(NewId("papel2"), AllScopes);
        var (id, cpf) = (NewId("cli"), NewCpf());
        (await PutAsync(app, id, new { document = cpf, legalName = "Pessoa Que Muda" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await app.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.OK);

        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var partyId = await db.Parties.Where(p => p.Document == cpf).Select(p => p.Id).SingleAsync();
            db.PartyRoles.Add(new PartyRole { PartyId = partyId, Role = PartyRoleKind.Installer });
            await db.SaveChangesAsync();
        }

        (await app.GetAsync(Base + id)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var refused = await BodyAsync(await PutAsync(app, id, new { document = cpf, legalName = "Pessoa Que Muda" }), HttpStatusCode.Conflict);
        refused.GetProperty("code").GetString().Should().Be("party_unavailable");
    }
}
