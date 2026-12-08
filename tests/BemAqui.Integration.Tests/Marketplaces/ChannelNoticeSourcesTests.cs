using System.Net;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Health;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00c3: as origens confiáveis gravadas no catálogo valem na rota de avisos de todas as empresas do canal. Com a lista obrigatória, canal sem lista fica com a
/// recepção desligada (aviso recusado e contado, aviso informativo na Saúde da empresa); com a lista, só endereço dentro dela é aceito; o recusado é contado e
/// nunca deixa o endereço no log. Salvar invalida a leitura em memória na hora.
/// </summary>
public class ChannelNoticeSourcesTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string IntegrationsHost = "integracoes.bemaquiapp.com.br";
    private const string SourceHeader = "X-Teste-Origem";
    private const string Inside = "203.0.113.40";
    private const string Outside = "198.51.100.77";

    private readonly MarketplacesHarness _h = new(tenancy, nameof(ChannelNoticeSourcesTests), releaseModules: true, b =>
    {
        b.UseSetting("Marketplaces:Notices:Enabled", "true");
        b.UseSetting("Marketplaces:Notices:MinResponseMilliseconds", "0");
        b.UseSetting("Marketplaces:Notices:RequireAllowedSources", "true");
        b.UseSetting("Marketplaces:Notices:PerSourcePerMinute", "10000");
        b.UseSetting("Marketplaces:Notices:PerSellerPerMinute", "10000");
        b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IStartupFilter, SourceFromHeader>();
            s.AddSingleton<Hangfire.IBackgroundJobClient>(tenancy.State<BemAqui.Integration.Tests.Messaging.CapturingJobClient>());
        });
    });

    /// <summary>O servidor de teste não tem endereço de origem: o teste o informa num cabeçalho, lido antes de todo o resto.</summary>
    private sealed class SourceFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext context, RequestDelegate inner) =>
            {
                if (context.Request.Headers.TryGetValue(SourceHeader, out var value) && IPAddress.TryParse(value.ToString(), out var ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }

                return inner(context);
            });
            next(app);
        };
    }

    private static string Seller() => "S" + Guid.NewGuid().ToString("N")[..12];

    private static string Resource() => Random.Shared.NextInt64(1, 999_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<HttpResponseMessage> PostAsync(string seller, string source)
    {
        var client = _h.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Host = IntegrationsHost;
        client.DefaultRequestHeaders.Add(SourceHeader, source);
        var body = JsonSerializer.Serialize(new { user_id = seller, application_id = "cliente-test", topic = "orders", resource = "/orders/" + Resource() });
        return await client.PostAsync("/webhooks/" + MarketplacesHarness.TestChannel, new StringContent(body, Encoding.UTF8, "application/json"));
    }

    private Task<int> InboxCountAsync(string seller) => _h.WithCatalogAsync(db => db.MarketplaceNoticeInbox.CountAsync(e => e.SellerId == seller));

    private async Task SetSourcesAsync(params string[] entries)
    {
        await _h.WithCatalogAsync(async db =>
        {
            var list = await db.MarketplaceNoticeSources.FirstOrDefaultAsync(s => s.Channel == MarketplacesHarness.TestChannel);
            if (list is null)
            {
                list = new MarketplaceNoticeSourceList { Channel = MarketplacesHarness.TestChannel, CreatedAt = DateTimeOffset.UtcNow };
                db.MarketplaceNoticeSources.Add(list);
            }

            list.Entries = entries;
            list.UpdatedAt = DateTimeOffset.UtcNow;
            return await db.SaveChangesAsync();
        });
        _h.Factory.Services.GetRequiredService<MarketplaceNoticeSourceCache>().Invalidate();
    }

    private async Task<IReadOnlyList<HealthFailureItem>> TenantFailuresAsync()
    {
        var info = (await _h.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using var scope = await _h.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await scope.ServiceProvider.GetRequiredService<ChannelHealthReader>().FailuresAsync();
    }

    [Fact]
    public async Task Lista_vazia_mantem_a_recepcao_desligada_e_a_lista_libera_so_as_origens_dela()
    {
        await _h.ReadyAsync();
        await _h.AppAsync(MarketplacesHarness.TestChannel, MarketplaceAppStatus.Active);
        await SetSourcesAsync();
        var seller = Seller();
        var accountId = await _h.WithDbAsync(tenancy.TenantA, async db =>
        {
            var account = ChannelAccount.Connect(MarketplacesHarness.TestChannel, seller, "Loja Teste", null, DateTimeOffset.UtcNow).Value!;
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        await _h.WithCatalogAsync(async db =>
        {
            db.MarketplaceSellerIndex.Add(new MarketplaceSellerIndexEntry
            {
                Channel = MarketplacesHarness.TestChannel, SellerId = seller, TenantId = tenancy.TenantA.Id, AccountId = accountId,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        var monitor = _h.Factory.Services.GetRequiredService<MarketplaceNoticeMonitor>();
        var blockedBefore = monitor.Today(MarketplacesHarness.TestChannel, NoticeDiscardReasons.SourcesMissing).Count;
        var refusedBefore = monitor.Today(MarketplacesHarness.TestChannel, NoticeDiscardReasons.SourceNotAllowed).Count;

        // Lista vazia: 503 sem corpo (o canal reenvia em vez de dar o aviso por entregue), nada gravado, contado como "recepção desligada" e a Saúde avisa.
        var blocked = await PostAsync(seller, Inside);
        blocked.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await blocked.Content.ReadAsByteArrayAsync()).Should().BeEmpty();
        (await InboxCountAsync(seller)).Should().Be(0);
        monitor.Today(MarketplacesHarness.TestChannel, NoticeDiscardReasons.SourcesMissing).Count.Should().Be(blockedBefore + 1);
        (await TenantFailuresAsync()).Should().Contain(f => f.AccountId == accountId && f.Cause == FailureCauses.NoticesOff);

        // Com a lista: de fora é recusado e contado; de dentro entra na caixa. A Saúde da empresa não avisa mais.
        await SetSourcesAsync("203.0.113.0/24");
        (await PostAsync(seller, Outside)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await InboxCountAsync(seller)).Should().Be(0);
        monitor.Today(MarketplacesHarness.TestChannel, NoticeDiscardReasons.SourceNotAllowed).Count.Should().Be(refusedBefore + 1);

        (await PostAsync(seller, Inside)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await InboxCountAsync(seller)).Should().Be(1, "origem dentro da lista: o aviso entra na caixa de entrada");
        (await TenantFailuresAsync()).Should().NotContain(f => f.Cause == FailureCauses.NoticesOff);

        // Nenhum endereço de origem vai para o log.
        _h.RenderedLogs().Should().NotContain(Outside).And.NotContain(Inside);
    }
}
