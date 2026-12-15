using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>O que o "canal" de teste responde para um vendedor (MKT-00j1): pedidos montados, falhas e a lista da varredura. Nenhum dado real.</summary>
internal sealed class OrderScript
{
    public ConcurrentDictionary<string, ChannelOrderData> Orders { get; } = new(StringComparer.Ordinal);

    public List<string> ListIds { get; } = [];

    public Func<string, ConnectorError?>? Fail { get; set; }

    public int GetCalls;

    public int ListCalls;

    /// <summary>MKT-00l: as tarifas montadas por pedido (sem a chave, o canal "não informa" as tarifas) e a falha injetada na leitura delas.</summary>
    public ConcurrentDictionary<string, ChannelFeesData> Fees { get; } = new(StringComparer.Ordinal);

    public Func<string, ConnectorError?>? FeesFail { get; set; }

    public int FeesCalls;

    /// <summary>MKT-00p: as notas que o "canal" recebeu (pedido, chave e tamanho do XML; o conteúdo não fica guardado) e a resposta injetada na entrega.</summary>
    public ConcurrentQueue<(string OrderId, string AccessKey, int Length)> InvoicesSent { get; } = new();

    public Func<string, ConnectorResult<ChannelInvoiceReceipt>?>? InvoiceResponse { get; set; }

    /// <summary>MKT-00m1: o relatório de repasses de cada dia (sem a chave, o canal devolve um relatório vazio) e quantas leituras houve.</summary>
    public ConcurrentDictionary<DateOnly, PayoutReportRaw> Payouts { get; } = new();

    public int PayoutCalls;

    /// <summary>MKT-01h CA 7: quantos passos o relatório ainda fica "gerando" e as marcas que o executor devolveu a cada passo (vazio = primeiro passo).</summary>
    public int GeneratingSteps;

    public ConcurrentQueue<string> PendingSeen { get; } = new();
}

/// <summary>Conector de teste dos pedidos: só lê o que o roteiro do vendedor manda; nunca cancela, fatura nem muda nada.</summary>
internal sealed class OrderTestConnector(string channel) : IMarketplaceConnector
{
    public static ConcurrentDictionary<string, OrderScript> Scripts { get; } = new();

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste de pedidos";

    public string RequiredModule => "partner_apps";

    /// <summary>MKT-00p: só o canal principal recebe a nota (<c>InvoiceUpload</c>); o segundo fica "não precisa".</summary>
    public ConnectorCapabilities Capabilities => Channel == ChannelOrderHarness.Channel
        ? ConnectorCapabilities.Variations | ConnectorCapabilities.InvoiceUpload | ConnectorCapabilities.PayoutReport
        : ConnectorCapabilities.Variations;

    public ConnectorLimits Limits { get; } = new(1000, null, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados")
    {
        InvoiceNotReadyMaxWaits = 1,
        InvoiceAcceptanceWait = TimeSpan.FromHours(2),
    };

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public IReadOnlyCollection<string> ChannelHosts { get; } = ["vendas.canal-teste.invalid"];

    public string? OrderPanelUrlTemplate => "https://vendas.canal-teste.invalid/pedidos/{order}";

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja", null)));

    public async Task<ConnectorResult<ChannelOrderData>> GetOrderAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var script = Scripts.GetOrAdd(call.Account.SellerId, _ => new OrderScript());
        Interlocked.Increment(ref script.GetCalls);
        if (script.Fail?.Invoke(orderId) is { } error)
        {
            return ConnectorResult<ChannelOrderData>.Fail(error);
        }

        return script.Orders.TryGetValue(orderId, out var data) ? ConnectorResult<ChannelOrderData>.Ok(data) : ConnectorResult<ChannelOrderData>.Fail(ConnectorError.NotFound());
    }

    public async Task<ConnectorResult<ChannelFeesData>> GetOrderFeesAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var script = Scripts.GetOrAdd(call.Account.SellerId, _ => new OrderScript());
        Interlocked.Increment(ref script.FeesCalls);
        if (script.FeesFail?.Invoke(orderId) is { } error)
        {
            return ConnectorResult<ChannelFeesData>.Fail(error);
        }

        return script.Fees.TryGetValue(orderId, out var fees)
            ? ConnectorResult<ChannelFeesData>.Ok(fees)
            : ConnectorResult<ChannelFeesData>.Fail(ConnectorError.Rejected("fees_not_supported", "Este canal ainda não informa as tarifas do pedido."));
    }

    public async Task<ConnectorResult<ChannelInvoiceReceipt>> SendInvoiceAsync(ChannelCall call, string orderId, ReadOnlyMemory<byte> xml, string accessKey,
        CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var script = Scripts.GetOrAdd(call.Account.SellerId, _ => new OrderScript());
        if (script.InvoiceResponse?.Invoke(orderId) is { } response)
        {
            return response;
        }

        script.InvoicesSent.Enqueue((orderId, accessKey, xml.Length));
        return ConnectorResult<ChannelInvoiceReceipt>.Ok(new ChannelInvoiceReceipt(true));
    }

    public async Task<ConnectorResult<ChannelOrderPage>> ListOrdersAsync(ChannelCall call, DateTimeOffset since, string? cursor, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var script = Scripts.GetOrAdd(call.Account.SellerId, _ => new OrderScript());
        Interlocked.Increment(ref script.ListCalls);
        return ConnectorResult<ChannelOrderPage>.Ok(new ChannelOrderPage([.. script.ListIds], null));
    }

    public async Task<ConnectorResult<PayoutReportRaw>> GetPayoutReportAsync(ChannelCall call, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var script = Scripts.GetOrAdd(call.Account.SellerId, _ => new OrderScript());
        Interlocked.Increment(ref script.PayoutCalls);
        return ConnectorResult<PayoutReportRaw>.Ok(script.Payouts.TryGetValue(from, out var report) ? report : new PayoutReportRaw(call.Account.SellerId, "BRL", from, to, []));
    }

    /// <summary>
    /// MKT-01h CA 7: relatório gerado sob pedido. Enquanto <see cref="OrderScript.GeneratingSteps"/> for positivo, o passo devolve "ainda gerando" com uma marca nova
    /// (e guarda a marca recebida); depois, a leitura de uma vez.
    /// </summary>
    public async Task<ConnectorResult<PayoutReportStep>> GetPayoutReportStepAsync(ChannelCall call, DateOnly from, DateOnly to, string? pending, CancellationToken cancellationToken = default)
    {
        var script = Scripts.GetOrAdd(call.Account.SellerId, _ => new OrderScript());
        script.PendingSeen.Enqueue(pending ?? string.Empty);
        if (Interlocked.Decrement(ref script.GeneratingSteps) >= 0)
        {
            await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
            Interlocked.Increment(ref script.PayoutCalls);
            return ConnectorResult<PayoutReportStep>.Ok(PayoutReportStep.Generating("gerando-" + script.PendingSeen.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        var report = await GetPayoutReportAsync(call, from, to, cancellationToken);
        return report.IsSuccess ? ConnectorResult<PayoutReportStep>.Ok(PayoutReportStep.Ready(report.Value)) : ConnectorResult<PayoutReportStep>.Fail(report.Error!);
    }

    /// <summary>
    /// Layout de teste do relatório (texto): <c>#repasses;vendedor;moeda;de;até</c> e uma linha por liberação <c>ref;tipo;tarifa;pedido;bruto;tarifa;líquido;data</c>.
    /// Outro começo é layout desconhecido (nulo); número ou data inválida derruba a leitura (o leitor do núcleo trata como ilegível).
    /// </summary>
    public PayoutReportRaw? ParsePayoutFile(ReadOnlyMemory<byte> content)
    {
        var lines = System.Text.Encoding.UTF8.GetString(content.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0 || !lines[0].StartsWith("#repasses;", StringComparison.Ordinal))
        {
            return null;
        }

        var head = lines[0].Split(';');
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var rows = lines.Skip(1).Select(l => l.Split(';')).Select(c => new PayoutLineRaw(c[0], c[1], c[2].Length == 0 ? null : c[2], c[3].Length == 0 ? null : c[3],
            decimal.Parse(c[4], inv), decimal.Parse(c[5], inv), decimal.Parse(c[6], inv), DateOnly.Parse(c[7], inv))).ToList();
        // MKT-01h CA 11: vendedor vazio = o relatório não diz de quem é (a base confere a conta pelos pedidos).
        return new PayoutReportRaw(head[1].Length == 0 ? null : head[1], head[2], DateOnly.Parse(head[3], inv), DateOnly.Parse(head[4], inv), rows);
    }
}

/// <summary>Falha injetada num passo da importação (CA 16): quantas vezes ainda falhar por passo; negativo = sempre.</summary>
internal sealed class FailingCheckpoint : IChannelOrderImportCheckpoint
{
    public ConcurrentDictionary<string, int> Failures { get; } = new(StringComparer.Ordinal);

    public Task ReachedAsync(string step, CancellationToken cancellationToken)
    {
        if (Failures.TryGetValue(step, out var left) && left != 0)
        {
            Failures[step] = left < 0 ? left : left - 1;
            throw new InvalidOperationException("Falha injetada no passo " + step);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Estado do preparo da classe: módulos e perfil Comércio liberados uma vez, local de estoque e dono por empresa.</summary>
/// <summary>Falha a eliminação depois de limpar a entrega no Vendas e antes de gravar o espelho (MKT-00o CA 11).</summary>
internal sealed class FailingPurgeCheckpoint : IBuyerDataPurgeCheckpoint
{
    public ConcurrentDictionary<Guid, bool> Fail { get; } = new();

    public Task ReachedAsync(string step, Guid orderId, CancellationToken cancellationToken) =>
        step is "sales_purged" or "parties_minimize" && Fail.ContainsKey(orderId) ? throw new InvalidOperationException("falha injetada") : Task.CompletedTask;
}

public sealed class ChannelOrderReadyState
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public Dictionary<Guid, (Guid Location, Guid OwnerId, HttpClient Owner)> Tenants { get; } = [];
}

/// <summary>
/// Apoio da importação de pedidos (MKT-00j1): host derivado com dois conectores de teste (<c>ord</c> e <c>ord2</c>), relógio controlado, porta de tokens e
/// despachante de teste, a falha injetável por passo e os tenants A e B no perfil Comércio com Canais de venda liberado, conta de caixa (a venda paga fora
/// precisa de conta ativa) e a política de preço com margem mínima (custo 40 → mínimo 50).
/// </summary>
internal sealed class ChannelOrderHarness(TenancyFixture tenancy)
{
    public const string Channel = "ord";
    public const string OtherChannel = "ord2";

    public QueueClock Clock { get; } = tenancy.State<QueueHarness.QueueClockHolder>().Clock;

    public FailingCheckpoint Checkpoint { get; } = tenancy.State<FailingCheckpoint>();

    /// <summary>MKT-00o CA 11: falha injetada na eliminação do dado do comprador (pedidos listados em <c>Fail</c>).</summary>
    public FailingPurgeCheckpoint PurgeCheckpoint { get; } = tenancy.State<FailingPurgeCheckpoint>();

    public WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(ChannelOrderHarness), b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new OrderTestConnector(Channel));
        s.AddSingleton<IMarketplaceConnector>(new OrderTestConnector(OtherChannel));
        // MKT-01e: o conector real do Mercado Livre (registrado pelo módulo) fala só com o canal falso desta classe.
        s.AddHttpClient(BemAqui.Marketplaces.Infrastructure.Connectors.ChannelConnectors.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => tenancy.State<MercadoLivreOrderHostState>().Channel.Handler());
        s.AddSingleton<TimeProvider>(Clock);
        s.AddSingleton<BemAqui.BuildingBlocks.Attachments.IVirusScanner>(new BemAqui.Integration.Tests.Attachments.FakeScanner());
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddSingleton<IChannelQueueDispatcher>(tenancy.State<QueueHarness.QueueDispatcherHolder>().Dispatcher);
        s.AddSingleton(Checkpoint);
        s.AddScoped<IChannelOrderImportCheckpoint>(sp => sp.GetRequiredService<FailingCheckpoint>());
        s.AddSingleton(PurgeCheckpoint);
        s.AddScoped<IBuyerDataPurgeCheckpoint>(sp => sp.GetRequiredService<FailingPurgeCheckpoint>());
        s.Configure<ChannelQueueOptions>(o => { o.BatchSize = 50; o.MaxRunSeconds = 20; o.MaxAttempts = 3; });
        // MKT-00p: a emissão em conjunto e o XML da nota vêm de um Fiscal de teste (o fluxo real está nos testes do Vendas).
        s.AddSingleton<ScriptedSalesOrderInvoicing>();
        s.AddScoped<BemAqui.Fiscal.Contracts.ISalesOrderInvoicing>(sp => sp.GetRequiredService<ScriptedSalesOrderInvoicing>());
        // MKT-00p3: o XML da nota de fora é assinado no teste pela raiz de teste (no lugar da cadeia ICP-Brasil).
        s.AddSingleton<BemAqui.Fiscal.Application.Incoming.INfeTrustAnchors>(BemAqui.Integration.Tests.Fiscal.NfeSamples.Anchors);
    }));

    public async Task<(Guid Location, Guid OwnerId, HttpClient Owner)> ReadyAsync(Tenant tenant)
    {
        var state = tenancy.State<ChannelOrderReadyState>();
        await state.Gate.WaitAsync();
        try
        {
            if (state.Tenants.TryGetValue(tenant.Id, out var ready))
            {
                return ready;
            }

            await using (var scope = Factory.Services.CreateAsyncScope())
            {
                var modules = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>();
                (await modules.ApplyProfileAsync(tenant.Id, BusinessProfileCatalog.Retail, null, null)).IsSuccess.Should().BeTrue();
                (await modules.SaveAsync(tenant.Id, [new BemAqui.Platform.Application.Modules.ModuleReleaseChange("marketplaces", true),
                    new BemAqui.Platform.Application.Modules.ModuleReleaseChange("partner_apps", true)], null, null)).IsSuccess.Should().BeTrue();
            }

            Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            var (ownerId, owner) = await OwnerAsync(tenant);
            var cash = await owner.PostAsJsonAsync("/api/v1/finance/bank-accounts", new { name = "Caixa canais " + Guid.NewGuid().ToString("N")[..4], kind = "Cash" });
            cash.StatusCode.Should().Be(HttpStatusCode.Created, await cash.Content.ReadAsStringAsync());
            var policy = await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
            {
                costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 20m,
                costAlertPct = 5m, version = (uint?)null,
            });
            policy.StatusCode.Should().Be(HttpStatusCode.OK, await policy.Content.ReadAsStringAsync());
            var location = await WithDbAsync(tenant, async db =>
            {
                var l = new Location { Code = "CN-" + Guid.NewGuid().ToString("N")[..10], Name = "Estoque dos canais", CreatedAt = DateTimeOffset.UtcNow };
                db.Locations.Add(l);
                await db.SaveChangesAsync();
                return l.Id;
            });
            ready = (location, ownerId, owner);
            state.Tenants[tenant.Id] = ready;
            return ready;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    public async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    public async Task<T> WithDbAsync<T>(Tenant tenant, Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync(tenant);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    public static string Seller() => "S" + Guid.NewGuid().ToString("N")[..12];

    public static string Number() => Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Conta conectada com o local de estoque e, por padrão, "Importar pedidos" ligada há uma hora.</summary>
    public async Task<(Guid AccountId, string SellerId, OrderScript Script)> AccountAsync(Tenant tenant, string channel = Channel, bool importOrders = true, string? seller = null)
    {
        var (location, _, _) = await ReadyAsync(tenant);
        seller ??= Seller();
        var script = OrderTestConnector.Scripts.GetOrAdd(seller, _ => new OrderScript());
        var id = await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(channel, seller, "Loja Teste", null, Clock.GetUtcNow().AddDays(-1)).Value;
            account.SetParameters(null, null, location).IsSuccess.Should().BeTrue();
            if (importOrders)
            {
                account.SetImportOrders(true, Guid.NewGuid(), Clock.GetUtcNow().AddHours(-1)).IsSuccess.Should().BeTrue();
            }

            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        return (id, seller, script);
    }

    /// <summary>Produto vendável com preço de tabela, custo 40 e <paramref name="stock"/> no local dos canais; devolve (produto, item).</summary>
    public async Task<(Guid Product, Guid Item)> ProductAsync(Tenant tenant, decimal stock, decimal price = 100m)
    {
        var (location, _, _) = await ReadyAsync(tenant);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var item = new Item { Type = ItemType.Merchandise, Code = "CNI-" + Guid.NewGuid().ToString("N")[..10], Name = "Peça " + Guid.NewGuid().ToString("N")[..4], UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        var defaults = scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>();
        var product = new BemAqui.Catalog.Domain.Product { ItemId = item.Id, CategoryId = (await defaults.GeneralCategoryAsync()).Id, SaleName = item.Name, CreatedAt = DateTimeOffset.UtcNow };
        db.Products.Add(product);
        db.PriceListItems.Add(new BemAqui.Catalog.Domain.PriceListItem { PriceListId = (await defaults.DefaultPriceListAsync()).Id, ProductId = product.Id, Price = price, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        // Entrada com custo 40: o mínimo da política sai do custo médio (40 com margem mínima de 20% = 50).
        if (stock > 0)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                .PostAsync(new StockPosting(StockMovementType.Receipt, item.Id, location, null, stock, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
            await transaction.CommitAsync();
        }

        return (product.Id, item.Id);
    }

    /// <summary>Anúncio importado com vínculo confirmado ao produto (sem variação).</summary>
    public Task<Guid> LinkAsync(Tenant tenant, Guid accountId, string listingId, Guid product, int unitsPerSale = 1) => WithDbAsync(tenant, async db =>
    {
        var now = Clock.GetUtcNow();
        var listing = Listing.Create(accountId, new ListingSnapshot(listingId, "Mesa de jantar", null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 100m, 5m, null, null, []), "h", false, now);
        db.Listings.Add(listing);
        db.ListingLinks.Add(ListingLink.Confirm(accountId, listing.Id, null, product, unitsPerSale, ListingLinkSource.Manual, Guid.NewGuid(), now));
        await db.SaveChangesAsync();
        return listing.Id;
    });

    public static ChannelOrderLineData Line(string listing, decimal quantity, decimal unitPrice, string? title = "Mesa de jantar") =>
        new(listing, null, title, quantity, unitPrice, quantity * unitPrice);

    public ChannelOrderData Order(
        string id, string seller, IReadOnlyList<ChannelOrderLineData> lines, ChannelOrderStatus status = ChannelOrderStatus.Paid, decimal shipping = 0m,
        DateTimeOffset? orderedAt = null, ChannelBuyerData? buyer = null, string currency = "BRL", ChannelOrderFulfillment fulfillment = ChannelOrderFulfillment.Seller,
        string? cartId = null)
    {
        var at = orderedAt ?? Clock.GetUtcNow().AddMinutes(-5);
        return new ChannelOrderData(id, seller, status, fulfillment, currency, buyer ?? new ChannelBuyerData("B" + id, "COMPRADOR" + id[..4]), lines, shipping,
            lines.Sum(l => l.LineTotal) + shipping, at, status == ChannelOrderStatus.PendingPayment ? null : at, CartId: cartId);
    }

    public async Task<SyncEnqueueOutcome> EnqueueAsync(Tenant tenant, Guid accountId, string kind, string key, SyncRequestOrigin origin = SyncRequestOrigin.Manual)
    {
        await using var scope = await ScopeAsync(tenant);
        var result = await scope.ServiceProvider.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(accountId, kind, key, origin));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    public async Task RunAsync(Tenant tenant, Guid accountId)
    {
        for (var round = 0; round < 3; round++)
        {
            await using var scope = await ScopeAsync(tenant);
            await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(accountId);
        }
    }

    /// <summary>Enfileira a releitura do pedido e roda a fila da conta.</summary>
    public async Task FetchAsync(Tenant tenant, Guid accountId, string orderId, SyncRequestOrigin origin = SyncRequestOrigin.Manual)
    {
        await EnqueueAsync(tenant, accountId, OrderSyncKinds.Fetch, orderId, origin);
        await RunAsync(tenant, accountId);
    }

    public Task<ChannelOrder?> MirrorAsync(Tenant tenant, Guid accountId, string orderId) => WithDbAsync(tenant, db => db.ChannelOrders.AsNoTracking()
        .Include(o => o.Lines).Include(o => o.Pendings).Include(o => o.Members).Include(o => o.Fees).AsSplitQuery().SingleOrDefaultAsync(o => o.AccountId == accountId && o.ExternalId == orderId));

    /// <summary>Produto de serviço (sem estoque), para o produto genérico (MKT-00j2 CA 9).</summary>
    public async Task<Guid> ServiceProductAsync(Tenant tenant)
    {
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var item = new Item { Type = ItemType.Service, Code = "CNS-" + Guid.NewGuid().ToString("N")[..10], Name = "Produto genérico", UnitId = unit, CreatedAt = DateTimeOffset.UtcNow };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        var defaults = scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>();
        var product = new BemAqui.Catalog.Domain.Product { ItemId = item.Id, CategoryId = (await defaults.GeneralCategoryAsync()).Id, SaleName = item.Name, CreatedAt = DateTimeOffset.UtcNow };
        db.Products.Add(product);
        db.PriceListItems.Add(new BemAqui.Catalog.Domain.PriceListItem { PriceListId = (await defaults.DefaultPriceListAsync()).Id, ProductId = product.Id, Price = 1m, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return product.Id;
    }

    /// <summary>Entrada de saldo no local dos canais (custo 40).</summary>
    public async Task ReceiveAsync(Tenant tenant, Guid item, decimal quantity)
    {
        var (location, _, _) = await ReadyAsync(tenant);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
            .PostAsync(new StockPosting(StockMovementType.Receipt, item, location, null, quantity, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        await transaction.CommitAsync();
    }

    /// <summary>Reservado em nome do espelho (A-6) para o item.</summary>
    public Task<decimal> MirrorReservedAsync(Tenant tenant, Guid mirrorId, Guid item) => WithDbAsync(tenant, db => db.Reservations.IgnoreQueryFilters().AsNoTracking()
        .Where(r => r.SourceType == ChannelOrderImporter.MirrorSourceType && r.SourceId == mirrorId && r.ItemId == item && r.Status == BemAqui.Inventory.Contracts.ReservationState.Active).SumAsync(r => r.Quantity));

    public Task<BemAqui.Sales.Domain.SalesOrder?> SalesOrderAsync(Tenant tenant, string key) =>
        WithDbAsync(tenant, db => db.SalesOrders.AsNoTracking().SingleOrDefaultAsync(o => o.ExternalId == key));

    public Task<List<SyncRequest>> RequestsAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == accountId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync());

    public Task<decimal> ReservedAsync(Tenant tenant, Guid item, Guid location) =>
        WithDbAsync(tenant, db => db.StockPositions.AsNoTracking().Where(p => p.ItemId == item && p.LocationId == location).Select(p => p.QuantityReserved).FirstOrDefaultAsync());

    /// <summary>Usuário do tenant no grupo Proprietário, com o cliente HTTP do host derivado.</summary>
    public async Task<(Guid UserId, HttpClient Client)> OwnerAsync(Tenant tenant, bool recentTwoFactor = false)
    {
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "o" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Identity.Application.IIdentityDb>();
            db.UserGroups.Add(new BemAqui.Identity.Domain.UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == BemAqui.Identity.Domain.Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp, otpAt: recentTwoFactor ? Clock.GetUtcNow() : null));
        return (id, client);
    }

    /// <summary>Usuário num grupo novo só com as ações dadas (<c>modulo.acao,modulo.acao</c>), com o cliente HTTP do host derivado.</summary>
    public async Task<HttpClient> UserAsync(Tenant tenant, string grants, bool recentTwoFactor = false)
    {
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "u" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Identity.Application.IIdentityDb>();
            var group = new BemAqui.Identity.Domain.Group { Name = "Canais " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
            db.Groups.Add(group);
            var pairs = grants.Split(',').Select(g => g.Split('.')).ToList();
            db.GroupModules.AddRange(pairs.Select(p => p[0]).Distinct().Select(m => new BemAqui.Identity.Domain.GroupModule { GroupId = group.Id, ModuleCode = m, Enabled = true }));
            db.GroupPermissions.AddRange(pairs.Select(p => new BemAqui.Identity.Domain.GroupGrant { GroupId = group.Id, ModuleCode = p[0], Action = p[1] }));
            db.UserGroups.Add(new BemAqui.Identity.Domain.UserGroup { UserId = id, GroupId = group.Id });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp, otpAt: recentTwoFactor ? Clock.GetUtcNow() : null));
        return client;
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}
