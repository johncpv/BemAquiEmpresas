using System.Net;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// A varredura única "módulo desligado, nada muda" (MKT-00a CA 1, A-13): uma tabela de casos, cada um com a regra "sem <c>marketplaces</c> liberado, o
/// sistema se comporta como antes". Nasce aqui com os casos desta história; <b>as histórias seguintes só acrescentam casos à tabela</b> (job que não
/// enfileira, aviso ignorado, consumidor que não reage), sem retrato "antes e depois" próprio. As telas <c>/app/canais/*</c> são varridas no Vitest
/// (<c>marketplacesDisabledSweep.test.tsx</c>), que lista as rotas do front.
/// </summary>
public partial class MarketplacesDisabledSweepTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string RetailKey = "mkt-varejo";
    private const string RetailHost = "mkt-varejo.localhost";

    // MKT-00c1: o host da varredura tem o roteador da volta ligado (o caso "roteador_..." confere a volta de empresa sem o módulo); o host base da fixture
    // fica com a configuração padrão (roteador desligado).
    private readonly MarketplacesHarness _harness = new(tenancy, nameof(MarketplacesDisabledSweepTests), releaseModules: false,
        b => b.UseSetting("Marketplaces:CallbackRouterEnabled", "true"));

    private delegate Task SweepCase(MarketplacesDisabledSweepTests sweep, Tenant factory, Tenant retail);

    /// <summary>A tabela: nome do caso → verificação, feita nos dois perfis (Fábrica e Comércio). Acrescente casos aqui, nas histórias seguintes.</summary>
    private static readonly Dictionary<string, SweepCase> Table = new(StringComparer.Ordinal)
    {
        ["rotas_de_api_respondem_403_module_not_released"] = (s, factory, _) => s.AllMarketplacesRoutesAreClosedAsync(factory),
        ["menu_e_permissoes_so_mudam_em_hidden"] = (s, factory, retail) => s.MenuAndPermissionsAsync(factory, retail),
        ["ajuda_nao_cita_o_modulo"] = (s, factory, retail) => s.HelpAsync(factory, retail),
        ["registro_de_conectores_nao_resolve_para_o_tenant"] = (s, factory, retail) => s.RegistryDoesNotResolveAsync(factory, retail),
        ["fila_de_chamadas_nao_enfileira_nem_executa"] = (s, factory, retail) => s.ChannelQueueDoesNothingAsync(factory, retail),
        ["conectar_nao_grava_state_nem_email"] = (s, factory, retail) => s.ConnectDoesNothingAsync(factory, retail),
        ["anuncios_nao_importam_nem_avisam"] = (s, factory, retail) => s.ListingsDoNothingAsync(factory, retail),
        ["saude_nao_avisa_no_sino_nem_enfileira_email"] = (s, factory, retail) => s.HealthDoesNotNotifyAsync(factory, retail),
        ["roteador_desligado_por_padrao_nao_existe_em_host_algum"] = (s, factory, retail) => s.RouterOffByDefaultAsync(factory, retail),
        ["roteador_redireciona_e_a_conclusao_recusa_sem_o_modulo"] = (s, factory, retail) => s.RouterRedirectsAndCompleteRefusesAsync(factory, retail),
        ["avisos_desligados_por_padrao_nao_existem_em_host_algum"] = (s, factory, retail) => s.NoticesOffByDefaultAsync(factory, retail),
        ["aviso_entregue_fica_ignorado_sem_o_modulo"] = (s, factory, retail) => s.NoticeIgnoredWithoutModuleAsync(factory, retail),
        ["produto_alterado_nao_mexe_em_vinculo"] = (s, factory, retail) => s.ProductChangedDoesNothingAsync(factory, retail),
        ["modulo_do_canal_desligado_cadeado_403_e_canal_nao_liberado"] = (s, _, retail) => s.ChannelModuleOffAsync(retail),
        // MKT-00f CA 1: a bateria de movimentos de hoje, sem interessado no aviso de disponível, não publica nenhum StockAvailabilityChanged.
        ["estoque_sem_interessado"] = (s, factory, retail) => s.StockWithoutInterestAsync(factory, retail),
        // MKT-00i1 CA 1: o pedido pago fora ausente (ninguém chama o contrato): nenhum pedido externo, nenhuma forma "Pago fora", caixa e pagamento como antes.
        ["pedido_pago_fora_ausente"] = (s, factory, retail) => s.ExternallyPaidAbsentAsync(factory, retail),
        // MKT-00i2 CA 1: reserva tudo ou nada, expiração de hoje, nenhum frete, entrega ou venda sem baixa sem quem chame o contrato.
        ["reserva_e_expiracao_de_hoje"] = (s, factory, retail) => s.ReservationAndExpiryAsTodayAsync(factory, retail),
        // MKT-00j1 CA 1: aviso de pedido sem o módulo fica "Módulo não liberado"; nenhum job, espelho nem comprador provisório.
        ["aviso_de_pedido_sem_modulo"] = (s, factory, retail) => s.OrderNoticeIgnoredWithoutModuleAsync(factory, retail),
        // MKT-00j2 CA 1: cadastro de terceiros intocado (mesma resposta e mesma trilha; nada de comprador de canal, parâmetro ou pendência).
        ["cadastro_de_terceiros_intocado"] = (s, factory, retail) => s.PartiesUntouchedAsync(factory, retail),
        // MKT-00g1 CA 1: produto desativado e movimento de estoque não gravam alvo de estoque publicado nem enfileiram nada.
        ["estoque_publicado_sem_alvo"] = (s, factory, retail) => s.PublishedStockDoesNothingAsync(factory, retail),
        // MKT-00h CA 1: aviso de preço e de tabela não desligam chave nem enfileiram conferência; a tabela do canal Marketplace não pode ser criada.
        ["preco_publicado_sem_envio"] = (s, factory, retail) => s.PublishedPriceDoesNothingAsync(factory, retail),
        // MKT-00l CA 1: sem o módulo, nenhuma tarifa lida, nenhum título contra o canal e o Financeiro como hoje.
        ["titulo_contra_o_canal_ausente"] = (s, factory, retail) => s.ChannelReceivableAbsentAsync(factory, retail),
        // MKT-00n CA 1: sem o módulo, a nota não grava imposto em pedido do canal e o resultado não vira fonte do DRE nem do Painel.
        ["resultado_do_canal_fora_do_dre_e_do_painel"] = (s, factory, retail) => s.ChannelResultAbsentAsync(factory, retail),
        // MKT-00k1 CA 1: sem o módulo, o cancelamento de hoje segue igual; nada do cancelamento vindo do canal acontece.
        ["cancelamento_de_hoje"] = (s, factory, retail) => s.ChannelCancellationAsTodayAsync(factory, retail),
        // MKT-00k2 CA 1: sem o módulo, a devolução do caixa segue igual; nada fecha tarefa e nenhuma devolução fora do caixa existe.
        ["devolucao_do_caixa"] = (s, factory, retail) => s.CashReturnAsTodayAsync(factory, retail),
        // MKT-00o CA 1: sem o módulo, nenhum terceiro que não veio de canal é mascarado (detalhe, lista, busca, exportação e opções do pedido).
        ["terceiro_comum_sem_mascara"] = (s, factory, retail) => s.CommonPartyUnmaskedAsync(factory, retail),
        // MKT-00p CA 1: sem o módulo, nenhum intermediador nem bloqueio vem do canal, e a nota autorizada não vai a pedido do canal nem à fila.
        ["nota_do_pedido_do_canal_ausente"] = (s, factory, retail) => s.ChannelInvoiceAbsentAsync(factory, retail),
        // MKT-01f CA 1: sem o módulo, a nota de pedido do Mercado Livre não vai à fila nem ao canal.
        ["nota_ao_mercado_livre_sem_chamada"] = (s, factory, retail) => s.MercadoLivreInvoiceAbsentAsync(factory, retail),
        // MKT-00m1 CA 1: sem o módulo, nenhum job de repasse enfileira nem importa; contas a receber, conciliação e DRE seguem como hoje.
        ["repasse_sem_importacao"] = (s, factory, retail) => s.PayoutAbsentAsync(factory, retail),
        // MKT-06a CA 2: sem o módulo, os avisos de produto, preço e disponível não recalculam ficha, o item da ficha não quer aviso e o anúncio importado fica como está.
        ["ficha_do_anuncio_sem_recalculo"] = (s, factory, retail) => s.ListingDraftDoesNothingAsync(factory, retail),
    };

    /// <summary>
    /// MKT-01a CA 1: com <c>marketplaces</c> liberado e <b>sem</b> o módulo do canal, o Mercado Livre aparece com cadeado no passo 1, a chamada direta responde 403
    /// <c>module_not_released</c> e a conta já existente do canal mostra "Canal não liberado" (<c>channelReleased</c> falso), sem renovar nem enfileirar. Liga o
    /// módulo base só durante o caso e desfaz no fim; sem <c>marketplaces</c>, os outros casos da tabela já cobrem o canal (rotas fechadas e nada resolvido).
    /// </summary>
    private async Task ChannelModuleOffAsync(Tenant retail)
    {
        const string Channel = BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre.MercadoLivreConnector.ChannelCode;
        await using (var scope = _harness.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(retail.Id, [new ModuleReleaseChange("marketplaces", true)], null, null)).IsSuccess.Should().BeTrue();
            _harness.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }

        var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect(Channel, FakeMercadoLivre.NewSeller(), "LOJAEXEMPLO", null, DateTimeOffset.UtcNow).Value;
        try
        {
            await _harness.WithDbAsync(retail, async db =>
            {
                db.ChannelAccounts.Add(account);
                return await db.SaveChangesAsync();
            });
            var (_, client) = await _harness.OwnerAsync(retail, recentTwoFactor: true);
            var channels = (await client.GetFromJsonAsync<JsonElement>("/api/v1/marketplaces/connect/channels")).EnumerateArray()
                .ToDictionary(c => c.GetProperty("channel").GetString()!);
            channels[Channel].GetProperty("released").GetBoolean().Should().BeFalse("o módulo do canal não está liberado: cadeado");
            channels[Channel].GetProperty("name").GetString().Should().Be("Mercado Livre");

            var start = await client.PostAsJsonAsync("/api/v1/marketplaces/oauth/start", new { channel = Channel });
            start.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("module_not_released");

            var listed = (await client.GetFromJsonAsync<JsonElement>("/api/v1/marketplaces/accounts")).EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == account.Id);
            listed.GetProperty("channelReleased").GetBoolean().Should().BeFalse("a tela mostra \"Canal não liberado\", e não \"Pausada\"");
            listed.GetProperty("status").GetString().Should().Be("Connected", "a situação gravada não muda");

            await using var scope = await _harness.ScopeAsync(retail);
            var renewal = scope.ServiceProvider.GetRequiredService<BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewal>();
            (await renewal.RenewAsync(account.Id)).Should().Be(BemAqui.Marketplaces.Application.Queue.TokenRenewal.AccessExpired, "canal não liberado: o acesso não é usado nem renovado");
            (await renewal.RenewDueAsync()).Should().Be(0);
        }
        finally
        {
            await _harness.WithDbAsync(retail, async db =>
            {
                db.ChannelAccounts.Remove(await db.ChannelAccounts.SingleAsync(a => a.Id == account.Id));
                return await db.SaveChangesAsync();
            });
            await using var scope = _harness.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(retail.Id, [new ModuleReleaseChange("marketplaces", false)], null, null);
            _harness.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }
    }

    public static IEnumerable<string> Cases => Table.Keys;

    public static TheoryData<string> CaseNames => new(Cases);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Com_o_modulo_desligado_nada_muda(string name)
    {
        await _harness.ReadyAsync();
        var factory = tenancy.TenantA;
        var retail = await RetailTenantAsync();
        await Table[name](this, factory, retail);
    }

    [Fact]
    public void A_tabela_tem_os_casos_desta_historia()
    {
        Cases.Should().Contain(["rotas_de_api_respondem_403_module_not_released", "menu_e_permissoes_so_mudam_em_hidden", "ajuda_nao_cita_o_modulo", "registro_de_conectores_nao_resolve_para_o_tenant", "fila_de_chamadas_nao_enfileira_nem_executa", "conectar_nao_grava_state_nem_email", "saude_nao_avisa_no_sino_nem_enfileira_email",
            "roteador_desligado_por_padrao_nao_existe_em_host_algum", "roteador_redireciona_e_a_conclusao_recusa_sem_o_modulo",
            "avisos_desligados_por_padrao_nao_existem_em_host_algum", "aviso_entregue_fica_ignorado_sem_o_modulo", "produto_alterado_nao_mexe_em_vinculo",
            "modulo_do_canal_desligado_cadeado_403_e_canal_nao_liberado", "estoque_sem_interessado"]);
    }

    /// <summary>MKT-00c2 CA 2: com a configuração padrão (recepção desligada), <c>POST /webhooks/{canal}</c> não existe em host algum.</summary>
    private async Task NoticesOffByDefaultAsync(Tenant factory, Tenant retail)
    {
        foreach (var host in new[] { "integracoes.bemaquiapp.com.br", "plataforma.bemaquiapp.com.br", factory.Domains.First().Host, retail.Domains.First().Host })
        {
            var client = tenancy.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
            client.DefaultRequestHeaders.Host = host;
            var response = await client.PostAsync("/webhooks/" + MarketplacesHarness.TestChannel, new StringContent("{}", Encoding.UTF8, "application/json"));
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, host);
        }
    }

    /// <summary>
    /// MKT-00e2: sem o módulo, o consumidor de <c>ProductChanged</c> não abre pendência nem apaga sugestão (produto que não existe mais abriria a pendência com o módulo
    /// ligado). As rotas <c>/links</c> e <c>/products</c> entram na varredura de rotas acima.
    /// </summary>
    private async Task ProductChangedDoesNothingAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            Guid linkId;
            Guid suggestionId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
                var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect("test", "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                var listings = new[] { "L1", "L2" }.Select(id => BemAqui.Marketplaces.Domain.Listing.Create(account.Id,
                    new BemAqui.Marketplaces.Domain.ListingSnapshot(id, "Mesa", "X", null, BemAqui.Marketplaces.Domain.ListingStatus.Active,
                        BemAqui.Marketplaces.Domain.ListingFulfillment.Seller, false, 10m, 1m, null, null, []), "h" + id, true, DateTimeOffset.UtcNow)).ToList();
                db.Listings.AddRange(listings);
                var product = Guid.NewGuid();
                var link = BemAqui.Marketplaces.Domain.ListingLink.Confirm(account.Id, listings[0].Id, null, product, 1,
                    BemAqui.Marketplaces.Domain.ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow);
                var suggestion = BemAqui.Marketplaces.Domain.ListingLink.Suggest(account.Id, listings[1].Id, null, product,
                    BemAqui.Marketplaces.Domain.ListingLinkSource.SkuMatch);
                db.ListingLinks.AddRange(link, suggestion);
                await db.SaveChangesAsync();
                linkId = link.Id;
                suggestionId = suggestion.Id;

                await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Links.ProductLinkConsumer>(scope.ServiceProvider)
                    .HandleAsync(new BemAqui.Catalog.Contracts.ProductChanged(product), CancellationToken.None);
            }

            await using var check = await _harness.ScopeAsync(tenant);
            var checkDb = check.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            (await checkDb.ListingLinkIssues.AsNoTracking().AnyAsync(i => i.LinkId == linkId)).Should().BeFalse("nenhuma pendência nasceu");
            (await checkDb.ListingLinks.AsNoTracking().AnyAsync(k => k.Id == suggestionId)).Should().BeTrue("a sugestão continua lá");
        }
    }

    /// <summary>
    /// MKT-00c2 CA 1: aviso entregue a empresa sem <c>marketplaces</c> nem o módulo do canal fica <c>Ignored</c> com o motivo; nada vai à reconsulta (a
    /// porta nem é chamada) e nenhum token é decifrado (o evento nem chega ao handler).
    /// </summary>
    private async Task NoticeIgnoredWithoutModuleAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var seller = "S" + Guid.NewGuid().ToString("N")[..12];
            var accountId = await _harness.WithDbAsync(tenant, async db =>
            {
                var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect(MarketplacesHarness.TestChannel, seller, "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                await db.SaveChangesAsync();
                return account.Id;
            });
            Guid eventId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Webhooks.WebhookProviderRegistry>().TryGet(MarketplacesHarness.TestChannel, out var provider).Should().BeTrue();
                var entry = new MarketplaceNoticeInboxEntry { Channel = MarketplacesHarness.TestChannel, SellerId = seller, Topic = "order", ResourceId = "123" };
                var outcome = await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Webhooks.WebhookReceiver>().ReceiveRoutedAsync(provider!,
                    BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDelivery.ExternalIdPrefix + entry.Id.ToString("N"), "order", accountId,
                    BemAqui.Platform.Application.Marketplaces.MarketplaceNoticeDelivery.Payload(entry), DateTimeOffset.UtcNow);
                eventId = outcome.EventId!.Value;
            }

            var job = ActivatorUtilities.CreateInstance<BemAqui.BuildingBlocks.Webhooks.ProcessWebhookEventJob>(_harness.Factory.Services);
            await job.ExecuteAsync(tenant.Id, new BemAqui.BuildingBlocks.Webhooks.WebhookEventJobArgs(eventId), CancellationToken.None);
            var evt = await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.WebhookEvents, e => e.Id == eventId));
            evt.Status.Should().Be(BemAqui.BuildingBlocks.Webhooks.WebhookEventStatus.Ignored);
            evt.LastError.Should().Be(BemAqui.BuildingBlocks.Webhooks.ProcessWebhookEventJob.ModuleNotReleased);
        }
    }

    /// <summary>
    /// MKT-00c1 CA 1: com a configuração padrão (sem ligar o roteador), a volta não existe em host algum, nem no de integrações; o host base da fixture não
    /// tem a chave. A rota de webhooks de hoje fica como está (a suíte <c>WebhookTests</c> passa sem alteração).
    /// </summary>
    private async Task RouterOffByDefaultAsync(Tenant factory, Tenant retail)
    {
        var state = _harness.Factory.Services.GetRequiredService<BemAqui.Marketplaces.Application.Authorization.OAuthStateCodec>()
            .Create(factory.Id, Guid.CreateVersion7(), MarketplacesHarness.TestChannel, DateTimeOffset.UtcNow.AddMinutes(10));
        foreach (var host in new[] { "integracoes.bemaquiapp.com.br", "plataforma.bemaquiapp.com.br", factory.Domains.First().Host, retail.Domains.First().Host })
        {
            var client = tenancy.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
            client.DefaultRequestHeaders.Host = host;
            var response = await client.GetAsync("/oauth/test/callback?code=ok%3AS1&state=" + Uri.EscapeDataString(state));
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, host);
            response.Headers.Location.Should().BeNull();
        }
    }

    /// <summary>
    /// MKT-00c1 CA 2: empresa sem <c>marketplaces</c>. O roteador não consulta módulo nem banco de empresa: redireciona para a tela de retorno (que mostra
    /// <c>ModuleNotReleased</c>), e é a conclusão que recusa com 403 <c>module_not_released</c>, sem gravar <c>oauth_state</c> nem conta.
    /// </summary>
    private async Task RouterRedirectsAndCompleteRefusesAsync(Tenant factory, Tenant retail)
    {
        var codec = _harness.Factory.Services.GetRequiredService<BemAqui.Marketplaces.Application.Authorization.OAuthStateCodec>();
        foreach (var tenant in new[] { factory, retail })
        {
            await _harness.EnsurePlatformHostAsync(tenant);
            var state = codec.Create(tenant.Id, Guid.CreateVersion7(), MarketplacesHarness.TestChannel, DateTimeOffset.UtcNow.AddMinutes(10));
            var router = _harness.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
            router.DefaultRequestHeaders.Host = "integracoes.bemaquiapp.com.br";
            var response = await router.GetAsync("/oauth/test/callback?code=ok%3AS1&state=" + Uri.EscapeDataString(state));
            response.StatusCode.Should().Be(HttpStatusCode.Found);
            response.Headers.Location!.Host.Should().Be(MarketplacesHarness.PlatformHostOf(tenant));
            response.Headers.Location.AbsolutePath.Should().Be("/app/canais/contas/retorno");

            var (_, client) = await _harness.OwnerAsync(tenant);
            var states = await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.OAuthStates));
            var accounts = await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.ChannelAccounts));
            var complete = await client.PostAsJsonAsync("/api/v1/marketplaces/oauth/complete", new { channel = MarketplacesHarness.TestChannel, code = "ok:S1", state });
            complete.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await complete.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("module_not_released");
            (await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.OAuthStates))).Should().Be(states);
            (await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.ChannelAccounts))).Should().Be(accounts);
        }
    }

    private async Task<Tenant> RetailTenantAsync()
    {
        var state = tenancy.State<RetailState>();
        await state.Gate.WaitAsync();
        try
        {
            if (state.Tenant is null)
            {
                var tenant = await tenancy.ProvisionAsync(RetailKey, "Varejo Canais Ltda", RetailHost, _harness.Factory.Services);
                await using var scope = _harness.Factory.Services.CreateAsyncScope();
                (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().ApplyProfileAsync(tenant.Id, BusinessProfileCatalog.Retail, null, null)).IsSuccess.Should().BeTrue();
                _harness.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
                state.Tenant = tenant;
            }

            return state.Tenant;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>MKT-00b1: com o módulo desligado, iniciar e concluir a conexão respondem 403 mesmo com o 2FA recente; nada de <c>oauth_state</c> nem de e-mail.</summary>
    private async Task ConnectDoesNothingAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var (_, client) = await _harness.OwnerAsync(tenant, recentTwoFactor: true);
            var states = await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.OAuthStates));
            foreach (var (url, body) in new (string, object)[] { ("/api/v1/marketplaces/oauth/start", new { channel = MarketplacesHarness.TestChannel }), ("/api/v1/marketplaces/oauth/complete", new { channel = MarketplacesHarness.TestChannel, code = "ok:X1", state = "x" }) })
            {
                var response = await client.PostAsJsonAsync(url, body);
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("module_not_released");
                response.Headers.Contains("Set-Cookie").Should().BeFalse("sem cookie de início");
            }

            (await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.OAuthStates))).Should().Be(states);
            (await _harness.WithDbAsync(tenant, db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(db.EmailLogs, m => m.Template.StartsWith("marketplace-")))).Should().Be(0);
        }
    }

    private sealed class RetailState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public Tenant? Tenant { get; set; }
    }

    /// <summary>
    /// A fila de chamadas (MKT-00d1 CA 1): os recorrentes não enfileiram nada para tenant sem o módulo; um job já enfileirado confere de novo e sai sem chamar o canal
    /// nem reservar cota; o pedido pendente fica como está; e nenhum pedido nasce (enfileirar responde 403 <c>module_not_released</c>).
    /// </summary>
    private async Task ChannelQueueDoesNothingAsync(Tenant factory, Tenant retail)
    {
        var services = _harness.Factory.Services;
        var jobs = new BemAqui.Integration.Tests.Messaging.CapturingJobClient();
        var directory = services.GetRequiredService<ITenantDirectory>();
        var resolver = services.GetRequiredService<ITenantResolver>();
        (await new BemAqui.Marketplaces.Application.Queue.ChannelQueueWakeRecurringJob(directory, jobs, resolver).ExecuteAsync(CancellationToken.None)).Should().Be(0);
        (await new BemAqui.Marketplaces.Application.Queue.ChannelQueuePurgeRecurringJob(directory, jobs, resolver).ExecuteAsync(CancellationToken.None)).Should().Be(0);
        (await new BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalRecurringJob(directory, jobs, resolver).ExecuteAsync(CancellationToken.None)).Should().Be(0, "MKT-00b2: a renovação não é enfileirada sem o módulo");
        (await new BemAqui.Marketplaces.Application.Stock.StockSweepRecurringJob(directory, jobs, resolver).ExecuteAsync(CancellationToken.None)).Should().Be(0, "MKT-00g2: a conferência do estoque não é enfileirada sem o módulo");
        jobs.Created.Should().BeEmpty();

        foreach (var tenant in new[] { factory, retail })
        {
            Guid accountId;
            Guid requestId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
                var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect("test", "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                var request = BemAqui.Marketplaces.Domain.SyncRequest.Create(
                    account.Id, "test.stock", "k1", "{}", BemAqui.Marketplaces.Domain.SyncPriority.Stock, BemAqui.Marketplaces.Domain.SyncRequestOrigin.System, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                db.SyncRequests.Add(request);
                await db.SaveChangesAsync();
                (accountId, requestId) = (account.Id, request.Id);
            }

            await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Queue.ChannelQueueJob>(services)
                .ExecuteAsync(tenant.Id, new BemAqui.Marketplaces.Application.Queue.ChannelQueueArgs(accountId, DateTimeOffset.UtcNow.AddMinutes(5)), CancellationToken.None);
            await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Queue.ChannelQueueWakeJob>(services)
                .ExecuteAsync(tenant.Id, new BemAqui.Marketplaces.Application.Queue.ChannelQueueWakeArgs(), CancellationToken.None);
            // MKT-00b2: a renovação enfileirada e depois desligada sai sem decifrar token nem chamar o canal.
            await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalJob>(services)
                .ExecuteAsync(tenant.Id, new BemAqui.Marketplaces.Application.Authorization.ChannelTokenRenewalArgs(), CancellationToken.None);

            await using var check = await _harness.ScopeAsync(tenant);
            var checkDb = check.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            var stored = await checkDb.SyncRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
            stored.Status.Should().Be(BemAqui.Marketplaces.Domain.SyncRequestStatus.Pending);
            stored.Attempts.Should().Be(0);
            (await checkDb.ChannelThrottles.AnyAsync(t => t.AccountId == accountId)).Should().BeFalse("o job saiu antes de tocar no orçamento");
            var enqueue = await check.ServiceProvider.GetRequiredService<BemAqui.Marketplaces.Application.Queue.ISyncQueue>()
                .EnqueueAsync(new BemAqui.Marketplaces.Application.Queue.SyncEnqueueRequest(accountId, "sweep", "orders"));
            enqueue.IsFailure.Should().BeTrue();
            enqueue.Error!.Code.Should().Be("module_not_released");
        }

        await using var catalog = services.CreateAsyncScope();
        (await catalog.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>().MarketplaceAppQuotas.AnyAsync(q => q.Channel == "test")).Should().BeFalse("nenhuma cota foi reservada");
    }

    /// <summary>
    /// Anúncios (MKT-00e1 CA 1): a importação diária não enfileira nada para o tenant sem o módulo, o job por tenant que já estava na fila sai sem pedir importação, a conta
    /// conectada (evento) não gera pedido, a releitura de anúncio pedida por aviso é recusada (403 <c>module_not_released</c>) e nenhum aviso de "anúncio novo" nasce. As
    /// rotas de anúncios respondem 403 pela varredura de rotas.
    /// </summary>
    private async Task ListingsDoNothingAsync(Tenant factory, Tenant retail)
    {
        var services = _harness.Factory.Services;
        var jobs = new BemAqui.Integration.Tests.Messaging.CapturingJobClient();
        (await new BemAqui.Marketplaces.Application.Listings.ListingImportRecurringJob(
            services.GetRequiredService<ITenantDirectory>(), jobs, services.GetRequiredService<ITenantResolver>()).ExecuteAsync(CancellationToken.None)).Should().Be(0);
        jobs.Created.Should().BeEmpty();

        foreach (var tenant in new[] { factory, retail })
        {
            Guid accountId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
                var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect("test", "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                await db.SaveChangesAsync();
                accountId = account.Id;
            }

            await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Listings.ListingImportJob>(services)
                .ExecuteAsync(tenant.Id, new BemAqui.Marketplaces.Application.Listings.ListingImportArgs(), CancellationToken.None);

            await using var check = await _harness.ScopeAsync(tenant);
            var consumer = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Listings.ListingImportConsumer>(check.ServiceProvider);
            await consumer.HandleAsync(new BemAqui.Marketplaces.Contracts.ChannelAccountConnected(accountId, "test"), CancellationToken.None);
            var listings = check.ServiceProvider.GetRequiredService<BemAqui.Marketplaces.Application.Listings.ListingService>();
            var fetch = await listings.RequestFetchAsync(accountId, "L1");
            fetch.IsFailure.Should().BeTrue();
            fetch.Error!.Code.Should().Be("module_not_released");
            (await listings.ImportAsync(accountId)).Error!.Code.Should().Be("module_not_released");

            var checkDb = check.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            (await checkDb.SyncRequests.AsNoTracking().AnyAsync(r => r.AccountId == accountId)).Should().BeFalse("nenhum pedido de importação nasceu");
            (await checkDb.Listings.AsNoTracking().AnyAsync(l => l.AccountId == accountId)).Should().BeFalse();
        }
    }

    /// <summary>
    /// A saúde (MKT-00d2 CA 1): com eventos urgentes antigos gravados, o recorrente não enfileira nada, o job confere o módulo e sai, e nem sino nem e-mail são criados
    /// (as rotas <c>/api/v1/marketplaces/health*</c> entram na varredura de rotas acima).
    /// </summary>
    private async Task HealthDoesNotNotifyAsync(Tenant factory, Tenant retail)
    {
        var services = _harness.Factory.Services;
        var jobs = new BemAqui.Integration.Tests.Messaging.CapturingJobClient();
        (await new BemAqui.Marketplaces.Application.Health.UrgentEventRecurringJob(services.GetRequiredService<ITenantDirectory>(), jobs, services.GetRequiredService<ITenantResolver>())
            .ExecuteAsync(CancellationToken.None)).Should().Be(0);
        jobs.Created.Should().BeEmpty();

        foreach (var tenant in new[] { factory, retail })
        {
            Guid accountId;
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
                var account = BemAqui.Marketplaces.Domain.ChannelAccount.Connect("test", "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
                db.ChannelAccounts.Add(account);
                db.HealthEvents.Add(BemAqui.Marketplaces.Domain.HealthEvent.Open(account.Id, BemAqui.Marketplaces.Domain.HealthKinds.SoldWithoutStock, "2000012", BemAqui.Marketplaces.Domain.HealthSeverity.Warning, "Pedido precisa de atenção.", DateTimeOffset.UtcNow.AddHours(-2)));
                await db.SaveChangesAsync();
                accountId = account.Id;
            }

            await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Health.UrgentEventJob>(services)
                .ExecuteAsync(tenant.Id, new BemAqui.Marketplaces.Application.Health.UrgentNoticeArgs(), CancellationToken.None);

            await using var check = await _harness.ScopeAsync(tenant);
            var checkDb = check.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            (await checkDb.EmailLogs.AnyAsync(e => e.Template == BemAqui.Marketplaces.Application.Health.UrgentEventNotifier.Template)).Should().BeFalse("nenhum e-mail enfileirado");
            (await checkDb.Notifications.AnyAsync(n => n.Type == BemAqui.Marketplaces.Application.Health.UrgentEventNotifier.NotificationType)).Should().BeFalse("nenhum aviso no sino");
            (await checkDb.HealthEvents.AsNoTracking().Where(h => h.AccountId == accountId).SingleAsync()).EmailedAt.Should().BeNull("o evento fica como está");
            (await check.ServiceProvider.GetRequiredService<BemAqui.Marketplaces.Application.Health.UrgentEventNotifier>().RunAsync()).Should().Be(0);
        }
    }


    /// <summary>Toda rota de <c>/api/v1/marketplaces/*</c>, de qualquer verbo, responde 403 <c>module_not_released</c> com a mensagem padrão (a lista vem do próprio mapa de rotas).</summary>
    private async Task AllMarketplacesRoutesAreClosedAsync(Tenant tenant)
    {
        var (_, client) = await _harness.OwnerAsync(tenant);
        var routes = _harness.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/v1/marketplaces", StringComparison.Ordinal) == true).ToList();
        routes.Should().NotBeEmpty("o módulo tem rotas de conta do canal");
        foreach (var route in routes)
        {
            var url = System.Text.RegularExpressions.Regex.Replace(route.RoutePattern.RawText!, @"\{[^}]+\}", Guid.NewGuid().ToString());
            foreach (var verb in route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods)
            {
                // Rota de upload (IFormFile) lê o formulário antes do filtro do módulo; só um corpo multipart chega até o 403.
                HttpContent content = route.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IAcceptsMetadata>()?.ContentTypes.Contains("multipart/form-data") == true
                    ? new MultipartFormDataContent { { new ByteArrayContent([0]), "file", "x.xlsx" } }
                    : new StringContent("{\"version\":0}", Encoding.UTF8, "application/json");
                using var request = new HttpRequestMessage(new HttpMethod(verb), url) { Content = content };
                var response = await client.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{verb} {url}: {body}");
                JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be("module_not_released", $"{verb} {url}");
                body.Should().Contain("Funcionalidade não liberada nessa versão do sistema.");
            }
        }
    }

    /// <summary>
    /// <c>/me/permissions</c>: o módulo novo entra em <c>hidden</c> e sem nenhuma ação; o conjunto de ocultos é exatamente o que o catálogo prevê para os perfis do
    /// tenant (a única diferença em relação a antes é a entrada do módulo novo), e nenhum módulo de antes muda de situação.
    /// </summary>
    private async Task MenuAndPermissionsAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var (_, client) = await _harness.OwnerAsync(tenant);
            var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions");
            var profiles = me.GetProperty("profiles").EnumerateArray().Select(p => p.GetString()!).ToList();
            var modules = me.GetProperty("modules").EnumerateArray().ToDictionary(m => m.GetProperty("code").GetString()!);
            modules["marketplaces"].GetProperty("hidden").GetBoolean().Should().BeTrue();
            modules["marketplaces"].GetProperty("released").GetBoolean().Should().BeFalse();
            me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).Should().NotContain(p => p!.StartsWith("marketplaces.", StringComparison.Ordinal));

            var released = modules.Where(m => m.Value.GetProperty("released").GetBoolean()).Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
            var hidden = modules.Where(m => m.Value.GetProperty("hidden").GetBoolean()).Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
            hidden.Should().BeEquivalentTo(BusinessProfileCatalog.Hidden(profiles, released), $"perfil {string.Join('+', profiles)}: só o catálogo decide o que fica oculto");
            released.Should().NotContain("marketplaces").And.NotContain("partner_apps");
        }
    }

    /// <summary>A ajuda e o "Pergunte ao BemAqui" não citam o módulo oculto (as três páginas do módulo têm <c>modulo: marketplaces</c>).</summary>
    private async Task HelpAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            var (_, client) = await _harness.OwnerAsync(tenant);
            (await client.GetFromJsonAsync<JsonElement>("/api/v1/ajuda")).EnumerateArray()
                .Should().NotContain(d => d.GetProperty("module").GetString() == "marketplaces");
        }
    }

    /// <summary>O registro de conectores não resolve conector para o tenant sem o módulo base, nem quando o módulo do canal está liberado sozinho.</summary>
    private async Task RegistryDoesNotResolveAsync(Tenant factory, Tenant retail)
    {
        foreach (var tenant in new[] { factory, retail })
        {
            await using var scope = await _harness.ScopeAsync(tenant);
            var resolver = scope.ServiceProvider.GetRequiredService<ConnectorResolver>();
            var result = resolver.Resolve(MarketplacesHarness.TestChannel);
            result.IsFailure.Should().BeTrue();
            result.Error!.Code.Should().Be("module_not_released");
            resolver.Resolve(MarketplacesHarness.OffChannel).IsFailure.Should().BeTrue();
            resolver.Resolve("desconhecido").IsFailure.Should().BeTrue();
        }

        // Só o módulo do canal liberado, sem o base: continua sem resolver.
        await using (var scope = _harness.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(retail.Id, [new ModuleReleaseChange("partner_apps", true)], null, null)).IsSuccess.Should().BeTrue();
            _harness.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }

        try
        {
            await using var scope = await _harness.ScopeAsync(retail);
            scope.ServiceProvider.GetRequiredService<ConnectorResolver>().Resolve(MarketplacesHarness.TestChannel).IsFailure.Should().BeTrue("o módulo base está desligado");
        }
        finally
        {
            await using var scope = _harness.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(retail.Id, [new ModuleReleaseChange("partner_apps", false)], null, null);
            _harness.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }
    }
}
