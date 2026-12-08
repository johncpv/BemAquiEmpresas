using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Marketplaces;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Platform.Application.Marketplaces;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>Leitor da página oficial de teste: devolve o que o teste mandar (recusa ou página), sem rede.</summary>
public sealed class FakeNoticeSourceFetcher : INoticeSourceFetcher
{
    public NoticeSourceFetch Next { get; set; } = NoticeSourceFetch.Refused(403);

    public Uri? LastUrl { get; private set; }

    public Task<NoticeSourceFetch> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        LastUrl = url;
        return Task.FromResult(Next);
    }
}

/// <summary>
/// MKT-00c3: Plataforma → Canais de venda → Origens confiáveis. Só o operador da plataforma lê e edita (sem sessão, com token de empresa ou com o cookie no
/// host da empresa: recusado); a prévia mostra o que entra e o que sai sem gravar; salvar pede o 2FA, confere a lista antes, recusa versão velha e audita no
/// catálogo; "Sincronizar" recusado pelo canal vira mensagem clara e a página lida vira prévia.
/// </summary>
public partial class PlatformAuthTests
{
    private const string NoticeSources = "/api/v1/platform/marketplaces/notice-sources";

    private WebApplicationFactory<Program> NoticeSourcesFactory => tenancy.Shared("mkt00c3-origens", b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new TestConnector("test", "partner_apps"));
        s.RemoveAll<INoticeSourceFetcher>();
        s.AddSingleton<INoticeSourceFetcher>(tenancy.State<FakeNoticeSourceFetcher>());
    }));

    private static object SaveSources(string text, uint version, string? totp, string? syncToken = null) => new { text, syncToken, totpCode = totp, version };

    [Fact]
    public async Task Origens_confiaveis_so_para_o_operador_da_plataforma()
    {
        // Sem sessão.
        (await Client(factory: NoticeSourcesFactory).GetAsync(NoticeSources)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Client(factory: NoticeSourcesFactory).PutAsJsonAsync(NoticeSources + "/test", SaveSources("203.0.113.7", 0, "123456")))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Usuário de empresa (mesmo o Proprietário), com o token dele, no host da plataforma.
        var tenantToken = await tenancy.TokenAsync(tenancy.TenantA, "a.localhost");
        var asTenant = Client(factory: NoticeSourcesFactory);
        asTenant.DefaultRequestHeaders.Authorization = new("Bearer", tenantToken);
        (await asTenant.GetAsync(NoticeSources)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await asTenant.PostAsJsonAsync(NoticeSources + "/test/preview", new { text = "203.0.113.7" })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // A rota não existe no host da empresa, nem com o cookie do operador.
        var admin = await AdminWithSessionAsync();
        var onTenantHost = WithCookie(Client("a.localhost", NoticeSourcesFactory), admin.Cookie);
        (await onTenantHost.GetAsync(NoticeSources)).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Salvar_origens_pede_2FA_confere_a_lista_mostra_a_previa_e_audita_no_catalogo()
    {
        var admin = await AdminWithSessionAsync();
        var client = WithCookie(Client(factory: NoticeSourcesFactory), admin.Cookie);

        var list = await OkAsync(await client.GetAsync(NoticeSources));
        var row = list.EnumerateArray().Single(r => r.GetProperty("channel").GetString() == "test");
        row.GetProperty("entries").GetArrayLength().Should().Be(0);
        row.GetProperty("canSync").GetBoolean().Should().BeTrue();

        // Prévia: normaliza, recusa o inválido e não grava.
        var preview = await OkAsync(await client.PostAsJsonAsync(NoticeSources + "/test/preview", new { text = "203.0.113.7\n198.51.100.0/24\n10.0.0.1\nip-9\nEndereços IP" }));
        preview.GetProperty("added").EnumerateArray().Select(e => e.GetString()).Should().Equal("198.51.100.0/24", "203.0.113.7");
        preview.GetProperty("problems").GetArrayLength().Should().Be(2);

        // Lista inválida: recusada antes do 2FA. Sem 2FA: nada gravado.
        (await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("203.0.113.7\n10.0.0.1", 0, await FreshCodeAsync(admin))))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("203.0.113.7", 0, "000000"))).StatusCode.Should().NotBe(HttpStatusCode.OK);
        await ResetStepUpFailuresAsync(admin.Email);
        (await AnySourcesAsync()).Should().BeFalse("sem 2FA válido, nada gravado");

        var saved = await OkAsync(await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("203.0.113.7\n198.51.100.0/24", 0, await FreshCodeAsync(admin))));
        saved.GetProperty("entries").EnumerateArray().Select(e => e.GetString()).Should().Equal("198.51.100.0/24", "203.0.113.7");
        var version = saved.GetProperty("version").GetUInt32();

        // A prévia seguinte compara com o gravado: o que entra e o que sai.
        var next = await OkAsync(await client.PostAsJsonAsync(NoticeSources + "/test/preview", new { text = "203.0.113.7\n2804:14c::1" }));
        next.GetProperty("added").EnumerateArray().Select(e => e.GetString()).Should().Equal("2804:14c::1");
        next.GetProperty("removed").EnumerateArray().Select(e => e.GetString()).Should().Equal("198.51.100.0/24");
        next.GetProperty("kept").GetInt32().Should().Be(1);

        // Igual à gravada: nada a salvar. Versão velha: conflito.
        (await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("198.51.100.0/24 203.0.113.7", version, await FreshCodeAsync(admin))))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("203.0.113.7", 0, await FreshCodeAsync(admin))))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Lista vazia é aceita (desliga a recepção do canal), com o 2FA.
        var emptied = await OkAsync(await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("", version, await FreshCodeAsync(admin))));
        version = emptied.GetProperty("version").GetUInt32();

        // "Como chegou" na auditoria vem do servidor: com o selo do "Sincronizar", mas lista diferente da lida, é "colada"; idêntica, é "sincronizada".
        var fetcher = tenancy.State<FakeNoticeSourceFetcher>();
        fetcher.Next = NoticeSourceFetch.Ok("<td>203.0.113.7</td><td>198.51.100.0/24</td>");
        var synced = await OkAsync(await client.PostAsync(NoticeSources + "/test/sync", null));
        var seal = synced.GetProperty("syncToken").GetString();
        seal.Should().NotBeNullOrEmpty();
        var edited = await OkAsync(await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("203.0.113.7", version, await FreshCodeAsync(admin), seal)));
        edited.GetProperty("method").GetString().Should().Be("pasted");
        version = edited.GetProperty("version").GetUInt32();
        var exact = await OkAsync(await client.PutAsJsonAsync(NoticeSources + "/test", SaveSources("198.51.100.0/24\n203.0.113.7", version, await FreshCodeAsync(admin), seal)));
        exact.GetProperty("method").GetString().Should().Be("synced");

        await using var scope = NoticeSourcesFactory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>();
        (await db.MarketplaceNoticeSources.AsNoTracking().SingleAsync(s => s.Channel == "test")).Method.Should().Be("synced");
        var audit = await db.AuditEntries.AsNoTracking().Where(e => e.Entity == "MarketplaceNoticeSources" && e.EntityId == "test").OrderBy(e => e.At).ToListAsync();
        audit.Should().HaveCount(4);
        audit[0].Action.Should().Be("MarketplaceNoticeSourcesCreated");
        audit[0].Changes.Should().Contain("203.0.113.7").And.Contain("pasted");
        audit[1].Changes.Should().Contain("removed");
        // O catálogo grava em jsonb (que normaliza os espaços): confere o campo, não o texto.
        using var editedAudit = System.Text.Json.JsonDocument.Parse(audit[2].Changes);
        using var exactAudit = System.Text.Json.JsonDocument.Parse(audit[3].Changes);
        editedAudit.RootElement.GetProperty("method").GetString().Should().Be("pasted", "selo de outra lista não vale");
        exactAudit.RootElement.GetProperty("method").GetString().Should().Be("synced");
        audit.Should().OnlyContain(e => e.Origin == "Plataforma");
    }

    [Fact]
    public async Task Sincronizar_recusado_pelo_canal_explica_e_a_pagina_lida_vira_previa_sem_gravar()
    {
        var admin = await AdminWithSessionAsync();
        var client = WithCookie(Client(factory: NoticeSourcesFactory), admin.Cookie);
        var fetcher = tenancy.State<FakeNoticeSourceFetcher>();

        fetcher.Next = NoticeSourceFetch.Refused(403);
        var refused = await client.PostAsync(NoticeSources + "/test/sync", null);
        refused.IsSuccessStatusCode.Should().BeFalse();
        (await ProblemCodeAsync(refused)).Should().Be("notice_sources_sync_refused");
        fetcher.LastUrl.Should().Be(TestConnector.OfficialSourcesUrl, "o endereço vem só do conector");

        fetcher.Next = NoticeSourceFetch.Ok("<table><tr><td>203.0.113.7</td></tr><tr><td>127.0.0.1</td></tr><tr><td>198.51.100.0/24</td></tr></table>");
        var preview = await OkAsync(await client.PostAsync(NoticeSources + "/test/sync", null));
        preview.GetProperty("method").GetString().Should().Be("synced");
        preview.GetProperty("entries").EnumerateArray().Select(e => e.GetString()).Should().Equal("198.51.100.0/24", "203.0.113.7");

        fetcher.Next = NoticeSourceFetch.Ok("<p>sem endereços</p>");
        (await ProblemCodeAsync(await client.PostAsync(NoticeSources + "/test/sync", null))).Should().Be("notice_sources_sync_empty");

        // Canal sem conector: não existe.
        (await client.PostAsync(NoticeSources + "/naoexiste/sync", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Limite por operador: 5 leituras da página por minuto (3 já foram); a sexta é recusada com 429, antes de sair para a internet.
        fetcher.Next = NoticeSourceFetch.Ok("<td>203.0.113.7</td>");
        await OkAsync(await client.PostAsync(NoticeSources + "/test/sync", null));
        await OkAsync(await client.PostAsync(NoticeSources + "/test/sync", null));
        var limited = await client.PostAsync(NoticeSources + "/test/sync", null);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await ProblemCodeAsync(limited)).Should().Be("notice_sources_sync_limit");
    }

    private async Task<bool> AnySourcesAsync()
    {
        await using var scope = NoticeSourcesFactory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>().MarketplaceNoticeSources.AnyAsync(s => s.Channel == "test");
    }
}
