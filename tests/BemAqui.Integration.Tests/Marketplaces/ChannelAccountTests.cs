using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Domain;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Pos.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00a CA 14 a 18: conta do canal com PostgreSQL real e o conector de teste. O tenant A e o B têm o módulo <c>marketplaces</c> liberado por exceção
/// manual; o conector <c>test</c> exige <c>partner_apps</c> (liberado) e o <c>testoff</c> exige <c>conecta</c> (nunca liberado nesta classe).
/// </summary>
public class ChannelAccountTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string NotReleasedMessage = "Funcionalidade não liberada nessa versão do sistema.";

    private readonly MarketplacesHarness _harness = new(tenancy, nameof(ChannelAccountTests), releaseModules: true);

    private static string Seller() => "S" + Guid.NewGuid().ToString("N")[..12];

    private async Task<Guid> AddAccountAsync(Tenant tenant, string channel = MarketplacesHarness.TestChannel, string? seller = null, Action<ChannelAccount>? change = null)
    {
        await _harness.ReadyAsync();
        return await _harness.WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(channel, seller ?? Seller(), "Loja Teste", null, DateTimeOffset.UtcNow).Value;
            change?.Invoke(account);
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("code").GetString()!;
    }

    private async Task<(Guid Location, Guid Store)> LocationAndStoreAsync(Tenant tenant)
    {
        await _harness.ReadyAsync();
        return await _harness.WithDbAsync(tenant, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            var location = new Location { Code = "L" + suffix, Name = "Local " + suffix, CreatedAt = DateTimeOffset.UtcNow };
            var store = new Store { Code = "S" + suffix[..5], Name = "Loja " + suffix, StockLocationId = location.Id, DefaultPriceListId = Guid.CreateVersion7(), CreatedAt = DateTimeOffset.UtcNow };
            db.Locations.Add(location);
            db.Stores.Add(store);
            await db.SaveChangesAsync();
            return (location.Id, store.Id);
        });
    }

    [Fact]
    public async Task Duas_contas_do_mesmo_canal_convivem_e_o_mesmo_vendedor_ativo_e_recusado()
    {
        var seller = Seller();
        await AddAccountAsync(tenancy.TenantA, seller: seller);
        await AddAccountAsync(tenancy.TenantA);
        await AddAccountAsync(tenancy.TenantA, MarketplacesHarness.OffChannel, seller);

        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => AddAccountAsync(tenancy.TenantA, seller: seller));
        DbErrors.IsUniqueViolation(duplicate, ChannelAccount.SellerIndex).Should().BeTrue();

        // Desconectar libera o vendedor para uma conta nova; a desconectada nunca é apagada.
        await _harness.WithDbAsync(tenancy.TenantA, async db =>
        {
            (await db.ChannelAccounts.SingleAsync(a => a.Channel == MarketplacesHarness.TestChannel && a.SellerId == seller)).Disconnect(Guid.CreateVersion7(), DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            return 0;
        });
        await AddAccountAsync(tenancy.TenantA, seller: seller);
        (await _harness.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.CountAsync(a => a.Channel == MarketplacesHarness.TestChannel && a.SellerId == seller))).Should().Be(2);
        (await _harness.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.CountAsync(a => a.Status == ChannelAccountStatus.Disconnected && a.SellerId == seller))).Should().Be(1);
    }

    [Fact]
    public async Task Cursor_de_varredura_e_unico_por_conta_e_tipo_e_fica_fora_da_auditoria_da_conta()
    {
        var accountId = await AddAccountAsync(tenancy.TenantA);
        await _harness.WithDbAsync(tenancy.TenantA, async db =>
        {
            var cursor = SyncCursor.Create(accountId, "orders");
            db.SyncCursors.Add(cursor);
            await db.SaveChangesAsync();
            var before = await db.AuditEntries.CountAsync(a => a.Entity == "ChannelAccount" && a.EntityId == accountId.ToString());
            cursor.Advance("2026-12-04T10:00:00Z", DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            (await db.AuditEntries.CountAsync(a => a.Entity == "ChannelAccount" && a.EntityId == accountId.ToString())).Should().Be(before, "o cursor muda a cada varredura e não é a linha auditada da conta");
            (await db.AuditEntries.CountAsync(a => a.Entity == nameof(SyncCursor))).Should().Be(0);
            return 0;
        });

        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => _harness.WithDbAsync(tenancy.TenantA, async db =>
        {
            db.SyncCursors.Add(SyncCursor.Create(accountId, "orders"));
            await db.SaveChangesAsync();
            return 0;
        }));
        DbErrors.IsUniqueViolation(duplicate, SyncCursor.AccountKindIndex).Should().BeTrue();
    }

    [Fact]
    public async Task Parametros_sugerem_o_local_principal_validam_loja_e_local_e_sao_auditados()
    {
        var (owner, client) = await _harness.OwnerAsync(tenancy.TenantA);
        var id = await AddAccountAsync(tenancy.TenantA);
        var (location, store) = await LocationAndStoreAsync(tenancy.TenantA);
        var defaultLocation = await _harness.WithDbAsync(tenancy.TenantA, db => db.Locations.Where(l => l.IsDefault && l.IsActive).Select(l => l.Id).SingleAsync());

        var options = await OkAsync(await client.GetAsync("/api/v1/marketplaces/accounts/options"));
        options.GetProperty("suggestedStockLocationId").GetGuid().Should().Be(defaultLocation, "o padrão sugerido é o local principal");
        options.GetProperty("stores").EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Contain(store);
        options.GetProperty("stockLocations").EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Contain(location);

        var detail = await OkAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{id}"));
        var version = detail.GetProperty("version").GetUInt32();
        detail.GetProperty("importOrdersEnabled").GetBoolean().Should().BeFalse();
        detail.GetProperty("channelReleased").GetBoolean().Should().BeTrue();

        // Loja ou local que não existe: 422 por campo, sem dizer nada além disso.
        var bad = await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/parameters", new { label = "Minha loja", storeId = Guid.NewGuid(), stockLocationId = Guid.NewGuid(), version });
        bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var fields = JsonDocument.Parse(await bad.Content.ReadAsStringAsync()).RootElement.GetProperty("errors");
        fields.TryGetProperty("storeId", out _).Should().BeTrue();
        fields.TryGetProperty("stockLocationId", out _).Should().BeTrue();

        var saved = await OkAsync(await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/parameters", new { label = "Minha loja", storeId = store, stockLocationId = location, version }));
        saved.GetProperty("label").GetString().Should().Be("Minha loja");
        saved.GetProperty("name").GetString().Should().Be("Minha loja");
        saved.GetProperty("storeId").GetGuid().Should().Be(store);
        saved.GetProperty("stockLocationName").GetString().Should().StartWith("Local ");
        saved.GetProperty("version").GetUInt32().Should().NotBe(version);
        saved.GetProperty("importOrdersEnabled").GetBoolean().Should().BeFalse("nenhuma rota desta história liga as chaves");
        saved.GetProperty("publishStockEnabled").GetBoolean().Should().BeFalse();
        saved.GetProperty("publishPriceEnabled").GetBoolean().Should().BeFalse();

        var history = await OkAsync(await client.GetAsync($"/api/v1/audit/ChannelAccount/{id}"));
        var update = history.GetProperty("items").EnumerateArray().First(e => e.GetProperty("action").GetString() == "Updated");
        update.GetProperty("userId").GetGuid().Should().Be(owner);
        update.GetProperty("changes").GetRawText().Should().Contain("Minha loja");
    }

    [Fact]
    public async Task Duas_gravacoes_juntas_na_mesma_versao_uma_vence_e_a_outra_leva_409()
    {
        var (_, client) = await _harness.OwnerAsync(tenancy.TenantA);
        var id = await AddAccountAsync(tenancy.TenantA);
        var version = (await OkAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{id}"))).GetProperty("version").GetUInt32();

        var responses = await Task.WhenAll(
            client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/parameters", new { label = "Primeira", version }),
            client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/parameters", new { label = "Segunda", version }));
        responses.Select(r => r.StatusCode).Order().Should().Equal(HttpStatusCode.OK, HttpStatusCode.Conflict);
        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        JsonDocument.Parse(await loser.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString().Should().Be("concurrency_conflict");
    }

    [Fact]
    public async Task Pausar_e_retomar_mudam_a_situacao_auditam_e_publicam_o_evento_so_com_ids()
    {
        var (owner, client) = await _harness.OwnerAsync(tenancy.TenantA);
        var id = await AddAccountAsync(tenancy.TenantA);
        var v0 = (await OkAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{id}"))).GetProperty("version").GetUInt32();

        var paused = await OkAsync(await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/pause", new { version = v0 }));
        paused.GetProperty("status").GetString().Should().Be("Paused");
        paused.GetProperty("pausedAt").ValueKind.Should().Be(JsonValueKind.String);
        var v1 = paused.GetProperty("version").GetUInt32();

        // Pausar de novo (já pausada) e retomar com a versão velha recusam, sem mudar nada.
        (await CodeAsync(await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/pause", new { version = v1 }), HttpStatusCode.Conflict)).Should().Be("invalid_status_transition");
        (await CodeAsync(await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/resume", new { version = v0 }), HttpStatusCode.Conflict)).Should().Be("concurrency_conflict");

        var resumed = await OkAsync(await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{id}/resume", new { version = v1 }));
        resumed.GetProperty("status").GetString().Should().Be("Connected");
        resumed.GetProperty("pausedAt").ValueKind.Should().Be(JsonValueKind.Null);

        var history = (await OkAsync(await client.GetAsync($"/api/v1/audit/ChannelAccount/{id}"))).GetProperty("items").EnumerateArray().ToList();
        var statusChanges = history.Where(e => e.GetProperty("action").GetString() == "Updated" && e.GetProperty("changes").GetRawText().Contains("tatus", StringComparison.Ordinal)).ToList();
        statusChanges.Should().HaveCount(2, "pausar e retomar");
        statusChanges.Select(e => e.GetProperty("userId").GetGuid()).Should().OnlyContain(u => u == owner);

        var all = await _harness.WithDbAsync(tenancy.TenantA, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("ChannelAccountStatusChanged")).OrderBy(m => m.OccurredAt).Select(m => m.Payload).ToListAsync());
        var messages = all.Where(p => p.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
        messages.Should().HaveCount(2);
        messages[0].Should().Contain("Paused").And.NotContain("Loja Teste");
        messages[1].Should().Contain("Connected");
        JsonDocument.Parse(messages[0]).RootElement.EnumerateObject().Select(p => p.Name.ToLowerInvariant()).Should().BeEquivalentTo("accountid", "channel", "status");
    }

    [Fact]
    public async Task Canal_nao_liberado_aparece_somente_leitura_sem_mudar_a_situacao_e_os_outros_canais_seguem()
    {
        var (_, client) = await _harness.OwnerAsync(tenancy.TenantA);
        var off = await AddAccountAsync(tenancy.TenantA, MarketplacesHarness.OffChannel, change: a => a.Pause(Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        var on = await AddAccountAsync(tenancy.TenantA);

        var list = await OkAsync(await client.GetAsync("/api/v1/marketplaces/accounts"));
        var offRow = list.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == off);
        offRow.GetProperty("channelReleased").GetBoolean().Should().BeFalse();
        offRow.GetProperty("status").GetString().Should().Be("Paused", "a situação gravada não muda: \"Canal não liberado\" é marca, não situação");
        list.EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == on).GetProperty("channelReleased").GetBoolean().Should().BeTrue();

        var detail = await OkAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{off}"));
        detail.GetProperty("channelReleased").GetBoolean().Should().BeFalse();
        var version = detail.GetProperty("version").GetUInt32();

        foreach (var response in new[]
        {
            await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{off}/parameters", new { label = "Novo", version }),
            await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{off}/pause", new { version }),
            await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{off}/resume", new { version }),
        })
        {
            (await CodeAsync(response, HttpStatusCode.Forbidden)).Should().Be("module_not_released");
            (await response.Content.ReadAsStringAsync()).Should().Contain(NotReleasedMessage);
        }

        var stored = await _harness.WithDbAsync(tenancy.TenantA, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == off));
        stored.Status.Should().Be(ChannelAccountStatus.Paused);
        stored.Label.Should().BeNull();
    }

    [Fact]
    public async Task Conta_de_outro_tenant_e_404_e_loja_ou_local_de_outra_empresa_responde_como_inexistente()
    {
        var (_, clientA) = await _harness.OwnerAsync(tenancy.TenantA);
        var (_, clientB) = await _harness.OwnerAsync(tenancy.TenantB);
        var accountB = await AddAccountAsync(tenancy.TenantB);
        var accountA = await AddAccountAsync(tenancy.TenantA);
        var (locationB, storeB) = await LocationAndStoreAsync(tenancy.TenantB);

        (await clientB.GetAsync($"/api/v1/marketplaces/accounts/{accountB}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await clientA.GetAsync($"/api/v1/marketplaces/accounts/{accountB}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientA.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{accountB}/parameters", new { label = "x", version = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientA.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{accountB}/pause", new { version = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientA.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{accountB}/resume", new { version = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await OkAsync(await clientA.GetAsync("/api/v1/marketplaces/accounts"))).EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).Should().NotContain(accountB);

        // Loja e local que existem só na empresa B respondem como se não existissem na A: o mesmo 422 de um id aleatório.
        var version = (await OkAsync(await clientA.GetAsync($"/api/v1/marketplaces/accounts/{accountA}"))).GetProperty("version").GetUInt32();
        async Task<string> BodyAsync(Guid store, Guid location)
        {
            var response = await clientA.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{accountA}/parameters", new { storeId = store, stockLocationId = location, version });
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").GetRawText();
        }

        (await BodyAsync(storeB, locationB)).Should().Be(await BodyAsync(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public async Task Liberado_por_excecao_so_o_Proprietario_recebe_as_acoes_do_modulo_inclusive_dados_do_comprador_e_ship()
    {
        await _harness.ReadyAsync();
        var tenant = tenancy.TenantA;
        var groups = await _harness.WithDbAsync(tenant, db => db.Groups.Where(g => g.SeedKey != null).OrderBy(g => g.SeedKey).Select(g => g.SeedKey!).ToListAsync());
        groups.Should().Contain("owner");
        foreach (var group in groups)
        {
            var (id, stamp) = await tenancy.SeedUserAsync(tenant, "g" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
            await using (var scope = await _harness.ScopeAsync(tenant))
            {
                var identity = scope.ServiceProvider.GetRequiredService<BemAqui.Identity.Application.IIdentityDb>();
                identity.UserGroups.Add(new BemAqui.Identity.Domain.UserGroup { UserId = id, GroupId = await identity.Groups.Where(g => g.SeedKey == group).Select(g => g.Id).SingleAsync() });
                await identity.SaveChangesAsync();
                await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
            }

            var client = _harness.Factory.CreateClient();
            client.DefaultRequestHeaders.Host = tenant.Domains.First().Host;
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", BemAqui.Integration.Tests.Tenancy.TestTokens.Create(tenant.Id, tenant.Domains.First().Host, userId: id, stamp: stamp));
            var granted = (await client.GetFromJsonAsync<JsonElement>("/api/v1/me/permissions")).GetProperty("permissions").EnumerateArray()
                .Select(p => p.GetString()!).Where(p => p.StartsWith("marketplaces.", StringComparison.Ordinal)).ToList();
            if (group == "owner")
            {
                granted.Should().BeEquivalentTo(["marketplaces.view", "marketplaces.create", "marketplaces.edit", "marketplaces.approve", "marketplaces.delete", "marketplaces.view_buyer_data", "marketplaces.publish", "marketplaces.ship"]);
            }
            else
            {
                granted.Should().BeEmpty($"o grupo {group} não recebe nada do módulo novo (sem seed patch)");
            }
        }
    }

    [Fact]
    public async Task So_nascem_o_schema_marketplaces_com_as_tabelas_do_modulo_e_o_modulo_fica_fora_dos_planos()
    {
        await _harness.ReadyAsync();
        var tables = await _harness.WithDbAsync(tenancy.TenantA, db => db.Database.SqlQuery<string>(
            $"SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'marketplaces' ORDER BY table_name").ToListAsync());
        tables.Should().BeEquivalentTo(["adoption_batches", "category_memory", "channel_account_tokens", "channel_accounts", "channel_fee_accounts", "channel_order_fees", "channel_order_incidents", "channel_order_lines", "channel_order_members", "channel_order_pendings", "channel_order_shortages", "channel_orders", "channel_pictures", "channel_shipments", "channel_throttle", "health_events", "link_stock_items", "listing_adoptions", "listing_batch_sends", "listing_batches", "listing_draft_attributes", "listing_draft_channel_reads", "listing_draft_issues", "listing_draft_pictures", "listing_draft_variations", "listing_drafts", "listing_link_issues", "listing_links", "listing_status_requests", "listing_variations", "listings", "oauth_states", "order_settings", "payout_imports", "payout_releases", "published_states", "safety_stock_overrides", "stock_send_logs", "sync_cursors", "sync_requests", "variation_memory"]);

        await using var scope = _harness.Factory.Services.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>();
        (await catalog.PlanModules.AsNoTracking().CountAsync(p => p.ModuleCode == "marketplaces")).Should().Be(0, "o módulo não entra em plan_modules");
    }
}
