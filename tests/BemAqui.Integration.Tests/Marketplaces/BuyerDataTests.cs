using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00o, integração (Testcontainers e conector de teste, nenhum dado real): o dado do comprador por permissão (CA 3 a 5), o prazo da empresa (CA 6), a
/// marcação do dia (CA 7), a eliminação com o terceiro criado, compartilhado e preexistente (CA 8 e 9), a trilha sem o dado (CA 10), falha e repetição com o
/// módulo desligado (CA 11), o titular da LGPD (CA 12) e o isolamento entre empresas (CA 13).
/// </summary>
public class BuyerDataTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string FiscalStreet = "Rua Fiscal Canario";
    private const string DeliveryStreet = "Rua Entrega Canario";
    private const string Recipient = "Destinatario Canario Teste";

    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static ChannelBuyerData Buyer(string externalId, string name, string document) =>
        new(externalId, "APELIDO" + externalId[..4], name, document, new ChannelBuyerAddressData("01001000", FiscalStreet, "100", "Ap 1", "Centro", "São Paulo", "SP", "3550308"),
            null, null);

    private static string CanaryName() => "Canario " + Guid.NewGuid().ToString("N")[..8] + " Silva";

    private async Task<(Guid Account, string Seller, OrderScript Script, string Listing)> LinkedAsync(Tenant tenant)
    {
        await _h.ReadyAsync(tenant);
        var (account, seller, script) = await _h.AccountAsync(tenant);
        var (product, _) = await _h.ProductAsync(tenant, 50);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(tenant, account, listing, product);
        return (account, seller, script, listing);
    }

    private async Task<ChannelOrder> ImportAsync(Tenant tenant, (Guid Account, string Seller, OrderScript Script, string Listing) ctx, ChannelBuyerData buyer, string? id = null)
    {
        id ??= ChannelOrderHarness.Number();
        ctx.Script.Orders[id] = _h.Order(id, ctx.Seller, [ChannelOrderHarness.Line(ctx.Listing, 1m, 100m)], buyer: buyer);
        await _h.FetchAsync(tenant, ctx.Account, id);
        var mirror = (await _h.MirrorAsync(tenant, ctx.Account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        return mirror;
    }

    private async Task StatusAsync(Tenant tenant, (Guid Account, string Seller, OrderScript Script, string Listing) ctx, string id, ChannelOrderStatus status)
    {
        ctx.Script.Orders[id] = ctx.Script.Orders[id] with { Status = status };
        await _h.FetchAsync(tenant, ctx.Account, id);
    }

    private static async Task SetDeliveryAsync(HttpClient client, Guid orderId)
    {
        var put = await client.PutAsJsonAsync($"/api/v1/marketplaces/orders/{orderId}/delivery", new
        {
            recipient = Recipient, zip = "01001000", street = DeliveryStreet, number = "200", complement = "Casa 2", district = "Centro", city = "São Paulo", state = "SP",
            ibgeCode = "3550308", notes = (string?)null,
        });
        await ChannelOrderHarness.JsonAsync(put);
    }

    private static async Task RetentionAsync(HttpClient owner, int days) =>
        await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync("/api/v1/marketplaces/buyer-data-retention", new { days, version = (uint?)null }));

    /// <summary>Faz o fato (a última leitura) ficar 40 dias atrás: com prazo de 30 dias, o pedido vence na próxima rodada.</summary>
    private Task<int> DueAsync(Tenant tenant, Guid orderId) => _h.WithDbAsync(tenant, db =>
        db.ChannelOrders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.LastFetchedAt, _h.Clock.GetUtcNow().AddDays(-40))));

    /// <summary>Nota de saída de produção autorizada do pedido de venda, sem imposto (o Fiscal decide a guarda na hora da eliminação, revisão M3).</summary>
    private async Task InvoiceAsync(Tenant tenant, ChannelOrder order, DateOnly issuedOn)
    {
        await using var scope = await _h.ScopeAsync(tenant);
        var fiscal = scope.ServiceProvider.GetRequiredService<IFiscalDb>();
        var now = _h.Clock.GetUtcNow();
        var invoice = new OutgoingInvoice
        {
            SalesOrderId = order.SalesOrderId, PartyId = order.BuyerPartyId, Environment = FiscalEnvironment.Production, TotalAmount = 100m, CreatedAt = now, UpdatedAt = now,
        };
        fiscal.OutgoingInvoices.Add(invoice);
        var entry = fiscal.Entry(invoice);
        entry.Property(i => i.Status).CurrentValue = OutgoingInvoiceStatus.Authorized;
        entry.Property(i => i.IssuedOn).CurrentValue = issuedOn;
        await fiscal.SaveChangesAsync();
    }

    private DateOnly Today => BemAqui.BuildingBlocks.Time.BusinessTime.Today(_h.Clock);

    private async Task<BuyerDataPurgeRun> PurgeAsync(Tenant tenant)
    {
        await using var scope = await _h.ScopeAsync(tenant);
        return await scope.ServiceProvider.GetRequiredService<BuyerDataPurger>().RunAsync();
    }

    private Task<string> PartyStateAsync(Tenant tenant, Guid id) => _h.WithDbAsync(tenant, async db =>
    {
        var p = await db.Parties.IgnoreQueryFilters().AsNoTracking().Include(x => x.Roles).Include(x => x.Addresses).Include(x => x.Contacts).SingleAsync(x => x.Id == id);
        return JsonSerializer.Serialize(new
        {
            p.Kind, p.Document, p.LegalName, p.TradeName, p.Email, p.Phone, p.Notes, p.IsActive, p.Origin, p.OriginChannel, p.OriginExternalId, p.AnonymizedAt,
            Roles = p.Roles.Select(r => r.Role.ToString()).Order().ToList(),
            Addresses = p.Addresses.Select(a => a.ZipCode + "|" + a.Street + "|" + a.Number + "|" + a.District + "|" + a.City).Order().ToList(), Contacts = p.Contacts.Count,
        });
    });

    /// <summary>A trilha inteira do tenant como texto (a coluna é jsonb): quantas linhas trazem algum dos canários.</summary>
    private async Task<int> AuditHitsAsync(Tenant tenant, params string[] canaries)
    {
        var rows = await _h.WithDbAsync(tenant, db => db.AuditEntries.AsNoTracking().Select(a => a.Changes).ToListAsync());
        return rows.Count(r => r is not null && canaries.Any(c => r.Contains(c, StringComparison.Ordinal)));
    }

    /// <summary>Todos os textos de um JSON, já sem o escape do serializador (o • da máscara sai escapado no corpo).</summary>
    private static string AllStrings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.Object => string.Join(" | ", element.EnumerateObject().Select(p => AllStrings(p.Value))),
        JsonValueKind.Array => string.Join(" | ", element.EnumerateArray().Select(AllStrings)),
        _ => string.Empty,
    };

    /// <summary>Texto de todas as células de uma exportação xlsx (200 obrigatório).</summary>
    internal static async Task<string> XlsxTextAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var workbook = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        return string.Join(" | ", workbook.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetString()));
    }

    // ---- CA 3, 4 e 5: a resposta por perfil.

    [Fact]
    public async Task Cada_perfil_recebe_da_api_so_o_que_pode_e_cada_leitura_fica_registrada()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var name = CanaryName();
        var cpf = BuyerDocs.Cpf();
        var mirror = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), name, cpf));
        var partyId = mirror.BuyerPartyId!.Value;
        await SetDeliveryAsync(owner, mirror.Id);
        var formatted = BrazilianDocuments.Format(cpf);
        string[] secrets = [name, cpf, formatted, FiscalStreet, DeliveryStreet, Recipient];

        var viewer = await _h.UserAsync(A, "marketplaces.view,sales.view,sales.edit,parties.view,parties.create,parties.edit");
        var shipper = await _h.UserAsync(A, "marketplaces.view,marketplaces.ship,sales.view,parties.view");
        var reader = await _h.UserAsync(A, "marketplaces.view,marketplaces.view_buyer_data,sales.view,parties.view");

        // Revisão B3: corrigir o endereço é só de quem despacha; ver o dado inteiro não basta.
        (await reader.PutAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/delivery", new { recipient = "X" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Sem as duas ações: tudo mascarado na API, cidade e UF visíveis; etiqueta e correção 403 forbidden.
        foreach (var route in new[] { "buyer", "delivery" })
        {
            var refused = await viewer.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/{route}");
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        var label = await viewer.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/label", null);
        label.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await label.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("forbidden");
        (await viewer.PutAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/delivery", new { recipient = "X" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // A busca usa só um pedaço do nome: a exportação repete o termo buscado no cabeçalho, e o termo é de quem buscou, não um vazamento.
        var term = name.Split(' ')[1];
        var readable = new List<string>
        {
            await viewer.GetStringAsync($"/api/v1/marketplaces/orders/{mirror.Id}"),
            await viewer.GetStringAsync("/api/v1/marketplaces/orders?q=" + mirror.ExternalId),
            await viewer.GetStringAsync($"/api/v1/sales/orders/{mirror.SalesOrderId}"),
            await viewer.GetStringAsync("/api/v1/sales/orders?q=" + term),
            await viewer.GetStringAsync("/api/v1/parties?q=" + term),
            await viewer.GetStringAsync("/api/v1/parties/search?q=" + term),
            await XlsxTextAsync(await viewer.GetAsync("/api/v1/parties/export?format=xlsx&q=" + term)),
            // Revisão A1: a prévia dos termos do pedido de venda (só sales.view) mascara o cliente e o documento.
            AllStrings(await ChannelOrderHarness.JsonAsync(await viewer.PostAsJsonAsync($"/api/v1/sales/orders/{mirror.SalesOrderId}/terms/preview", new { text = "{cliente} | {cnpj}" }))),
            await (await viewer.GetAsync($"/api/v1/sales/orders/{mirror.SalesOrderId}/terms")).Content.ReadAsStringAsync(),
        };
        var party = await ChannelOrderHarness.JsonAsync(await viewer.GetAsync($"/api/v1/parties/{partyId}"));
        readable.Add(party.ToString());
        foreach (var body in readable)
        {
            body.Should().NotContainAny(secrets);
        }

        readable[7].Should().Contain(BuyerDataMask.Name(name)).And.Contain(BuyerDataMask.Document(cpf), "a prévia dos termos sai com o cliente mascarado");

        // Revisão M2: sem a ação, o comprador não é achado por um pedaço do nome nem pelo CPF exato; a conferência do documento não devolve o id nem o nome.
        var id = partyId.ToString();
        foreach (var q in new[] { term, cpf, formatted })
        {
            (await viewer.GetStringAsync("/api/v1/parties?q=" + Uri.EscapeDataString(q))).Should().NotContain(id);
            (await viewer.GetStringAsync("/api/v1/parties/search?q=" + Uri.EscapeDataString(q))).Should().NotContain(id);
            (await viewer.GetStringAsync("/api/v1/sales/orders/customer-options?q=" + Uri.EscapeDataString(q))).Should().NotContain(id);
        }

        (await XlsxTextAsync(await viewer.GetAsync("/api/v1/parties/export?format=xlsx&q=" + term))).Should().NotContain(BuyerDataMask.Document(cpf));
        var check = await ChannelOrderHarness.JsonAsync(await viewer.GetAsync("/api/v1/parties/document-check?document=" + cpf));
        (check.GetProperty("exists").GetBoolean(), check.GetProperty("id").ValueKind, check.GetProperty("name").ValueKind).Should().Be((true, JsonValueKind.Null, JsonValueKind.Null));
        var duplicate = await viewer.PostAsJsonAsync("/api/v1/parties", new { kind = "PF", document = cpf, legalName = "Outro Cadastro", roles = new[] { "Customer" } });
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicate.Content.ReadAsStringAsync()).Should().NotContain(id).And.NotContain(name);
        (await reader.GetStringAsync("/api/v1/parties?q=" + cpf)).Should().Contain(id, "quem tem a ação acha o comprador");
        party.GetProperty("buyerDataProtected").GetBoolean().Should().BeTrue();
        party.GetProperty("legalName").GetString().Should().Be(BuyerDataMask.Name(name));
        party.GetProperty("document").GetString().Should().Be(BuyerDataMask.Document(cpf));
        party.GetProperty("addresses").EnumerateArray().Select(a => (a.GetProperty("city").GetString(), a.GetProperty("state").GetString())).Should().Contain(("São Paulo", "SP"), "cidade e UF ficam visíveis");
        var sales = await ChannelOrderHarness.JsonAsync(await viewer.GetAsync($"/api/v1/sales/orders/{mirror.SalesOrderId}"));
        sales.GetProperty("customerProtected").GetBoolean().Should().BeTrue();
        var edit = await viewer.PutAsJsonAsync($"/api/v1/parties/{partyId}", new
        {
            kind = "PF", document = cpf, legalName = "Outro Nome", tradeName = (string?)null, roles = new[] { "Customer" }, stateRegistration = (string?)null,
            municipalRegistration = (string?)null, taxRegime = "NotInformed",
        });
        edit.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await edit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("buyer_data_protected");

        // Expedição (U-3): entrega completa, documento mascarado, sem o endereço fiscal; etiqueta passa da permissão (a busca no canal é da MKT-01g).
        (await shipper.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/buyer")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var reads = await SensitiveReadsAsync(mirror.Id);
        var delivery = await ChannelOrderHarness.JsonAsync(await shipper.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/delivery"));
        delivery.GetProperty("recipient").GetString().Should().Be(Recipient);
        delivery.GetProperty("address").GetProperty("street").GetString().Should().Be(DeliveryStreet);
        delivery.GetProperty("documentMasked").GetString().Should().Be(BuyerDataMask.Document(cpf));
        delivery.ToString().Should().NotContainAny(cpf, formatted, FiscalStreet, name);
        (await SensitiveReadsAsync(mirror.Id)).Should().Be(reads + 1);
        var shipperLabel = await shipper.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/label", null);
        shipperLabel.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await shipperLabel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(BuyerDataService.LabelNotAvailableCode);
        reads = await SensitiveReadsAsync(mirror.Id);
        await SetDeliveryAsync(shipper, mirror.Id);
        (await SensitiveReadsAsync(mirror.Id)).Should().Be(reads + 1, "revisão B2: a resposta do PUT devolve a entrega inteira e a leitura fica registrada");

        // Proprietário: o comprador completo por rota própria, uma linha SensitiveRead por leitura; a lista continua mascarada.
        reads = await SensitiveReadsAsync(mirror.Id);
        var buyer = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/buyer"));
        await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/buyer"));
        (buyer.GetProperty("name").GetString(), buyer.GetProperty("document").GetString(), buyer.GetProperty("fiscalAddress").GetProperty("street").GetString())
            .Should().Be((name, formatted, FiscalStreet));
        (await SensitiveReadsAsync(mirror.Id)).Should().Be(reads + 2);
        (await owner.GetStringAsync("/api/v1/marketplaces/orders?q=" + mirror.ExternalId)).Should().NotContainAny(name, cpf, formatted);
        (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/parties/{partyId}"))).GetProperty("legalName").GetString().Should().Be(name);

        // A trilha: gravado, corrigido e lido, nenhum valor em claro (CA 10).
        (await AuditHitsAsync(A, secrets)).Should().Be(0);
    }

    private Task<int> SensitiveReadsAsync(Guid orderId) => _h.WithDbAsync(A, db =>
        db.AuditEntries.AsNoTracking().CountAsync(a => a.EntityId == orderId.ToString() && a.Action == AuditActions.SensitiveRead));

    // ---- CA 6: o prazo da empresa.

    [Fact]
    public async Task Prazo_e_um_por_empresa_de_30_a_365_dias_auditado_e_com_o_efeito()
    {
        await _h.ReadyAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var view = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/buyer-data-retention"));
        (view.GetProperty("minDays").GetInt32(), view.GetProperty("maxDays").GetInt32(), view.GetProperty("defaultDays").GetInt32()).Should().Be((30, 365, 90));

        foreach (var days in new[] { 29, 366 })
        {
            var refused = await owner.PutAsJsonAsync("/api/v1/marketplaces/buyer-data-retention", new { days, version = (uint?)null });
            refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await refused.Content.ReadAsStringAsync()).Should().Contain(BuyerDataRetention.RangeMessage);
        }

        var saved = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync("/api/v1/marketplaces/buyer-data-retention", new { days = 120, version = (uint?)null }));
        (saved.GetProperty("days").GetInt32(), saved.GetProperty("configured").GetBoolean()).Should().Be((120, true));
        saved.GetProperty("effect").GetString().Should().Contain("120 dias");
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().AnyAsync(a => a.Entity == nameof(ChannelOrderSettings)))).Should().BeTrue("o prazo é auditado");

        var viewer = await _h.UserAsync(A, "marketplaces.view");
        (await viewer.PutAsJsonAsync("/api/v1/marketplaces/buyer-data-retention", new { days = 60, version = (uint?)null })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.GetAsync("/api/v1/marketplaces/buyer-data-retention")).StatusCode.Should().Be(HttpStatusCode.OK);
        await RetentionAsync(owner, 30);
    }

    // ---- CA 7: o dia da eliminação; ocorrência aberta espera.

    [Fact]
    public async Task Pedido_final_ganha_o_dia_e_ocorrencia_aberta_espera()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        await RetentionAsync(owner, 30);
        var delivered = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        var cancelled = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        var paid = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        await StatusAsync(A, ctx, delivered.ExternalId, ChannelOrderStatus.Delivered);
        // MKT-00k1: o devolvido no canal com o pedido de venda pago abre "Confirmar cancelamento" (a pessoa confere a devolução); a tarefa aberta suspende.
        await StatusAsync(A, ctx, cancelled.ExternalId, ChannelOrderStatus.Returned);

        await PurgeAsync(A);
        var d = (await _h.MirrorAsync(A, ctx.Account, delivered.ExternalId))!;
        d.BuyerDataPurgeAfter.Should().Be(BuyerDataRetention.PurgeAfter(DateOnly.FromDateTime(BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(d.LastFetchedAt).DateTime), 30));
        d.BuyerDataPurgedAt.Should().BeNull("ainda não venceu");
        var p = (await _h.MirrorAsync(A, ctx.Account, paid.ExternalId))!;
        p.BuyerDataPurgeAfter.Should().Be(BuyerDataRetention.PurgeAfter(DateOnly.FromDateTime(BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(p.LastFetchedAt.AddDays(BuyerDataRetention.StalledClosesAfterDays)).DateTime), 30),
            "pedido parado conta como encerrado 180 dias depois do último movimento (revisão M5)");

        var c = (await _h.MirrorAsync(A, ctx.Account, cancelled.ExternalId))!;
        c.Pendings.Should().Contain(p => p.Kind == ChannelOrderPendingKinds.ConfirmCancellation && p.ResolvedAt == null);
        c.BuyerDataPurgeAfter.Should().BeNull("devolvido no canal depois do pedido de venda: a tarefa aberta suspende");
        await DueAsync(A, c.Id);
        await PurgeAsync(A);
        (await _h.MirrorAsync(A, ctx.Account, cancelled.ExternalId))!.BuyerDataPurgedAt.Should().BeNull("a ocorrência continua aberta");
    }

    // ---- CA 8, 9 e 10: a eliminação, o terceiro criado, compartilhado e preexistente e a trilha.

    [Fact]
    public async Task Eliminacao_limpa_cada_coluna_so_minimiza_o_terceiro_criado_e_livre_e_a_trilha_nao_guarda_o_dado()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        await RetentionAsync(owner, 30);

        // Criado pelo módulo e livre.
        var name = CanaryName();
        var cpf = BuyerDocs.Cpf();
        var created = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), name, cpf));
        await SetDeliveryAsync(owner, created.Id);
        await StatusAsync(A, ctx, created.ExternalId, ChannelOrderStatus.Delivered);

        // Criado e compartilhado: o mesmo comprador tem outro pedido em andamento.
        var sharedBuyer = Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf());
        var shared = await ImportAsync(A, ctx, sharedBuyer);
        var sharedOpen = await ImportAsync(A, ctx, sharedBuyer);
        sharedOpen.BuyerPartyId.Should().Be(shared.BuyerPartyId);
        await StatusAsync(A, ctx, shared.ExternalId, ChannelOrderStatus.Delivered);

        // Preexistente: o cadastro já existia e foi só referenciado.
        var preCpf = BuyerDocs.Cpf();
        var pre = await owner.PostAsJsonAsync("/api/v1/parties", new { kind = "PF", document = preCpf, legalName = "Cadastro Preexistente", roles = new[] { "Supplier" } });
        pre.StatusCode.Should().Be(HttpStatusCode.Created, await pre.Content.ReadAsStringAsync());
        var prePartyId = (await pre.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var preOrder = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), preCpf));
        preOrder.BuyerPartyId.Should().Be(prePartyId);
        await StatusAsync(A, ctx, preOrder.ExternalId, ChannelOrderStatus.Delivered);

        // Com nota: sai só apelido, id e entrega.
        var invoicedName = CanaryName();
        var invoiced = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), invoicedName, BuyerDocs.Cpf()));
        await StatusAsync(A, ctx, invoiced.ExternalId, ChannelOrderStatus.Delivered);
        await InvoiceAsync(A, invoiced, Today);

        var sharedBefore = await PartyStateAsync(A, shared.BuyerPartyId!.Value);
        var preBefore = await PartyStateAsync(A, prePartyId);
        var receivables = await _h.WithDbAsync(A, db => db.Receivables.IgnoreQueryFilters().CountAsync());
        var movements = await _h.WithDbAsync(A, db => db.StockMovements.CountAsync());
        foreach (var id in new[] { created.Id, shared.Id, preOrder.Id, invoiced.Id })
        {
            await DueAsync(A, id);
        }

        var run = await PurgeAsync(A);
        run.Failed.Should().Be(0);

        var m = (await _h.MirrorAsync(A, ctx.Account, created.ExternalId))!;
        (m.BuyerNickname, m.BuyerExternalId, m.BuyerName, m.BuyerDocument, m.BuyerAddressZip, m.BuyerAddressStreet, m.BuyerAddressNumber, m.BuyerAddressComplement,
            m.BuyerAddressDistrict).Should().Be(((string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null));
        (m.BuyerAddressCity, m.BuyerAddressState, m.BuyerDataPurgedAt is not null, m.BuyerDataFiscalKept).Should().Be(("São Paulo", "SP", true, false));
        (m.ExternalId, m.Total, m.SalesOrderId).Should().Be((created.ExternalId, created.Total, created.SalesOrderId), "o pedido continua com número e valores");
        var so = await _h.WithDbAsync(A, db => db.SalesOrders.AsNoTracking().SingleAsync(o => o.Id == created.SalesOrderId));
        (so.ShipToName, so.ShipToZip, so.ShipToStreet, so.ShipToNumber, so.ShipToComplement, so.ShipToDistrict)
            .Should().Be(((string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null));
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().CountAsync(a => a.EntityId == created.Id.ToString() && a.Action == BuyerDataPurger.PurgedAction))).Should().Be(1);
        var party = await _h.WithDbAsync(A, db => db.Parties.IgnoreQueryFilters().AsNoTracking().Include(p => p.Addresses).SingleAsync(p => p.Id == created.BuyerPartyId));
        (party.LegalName, party.Document, party.IsActive, party.AnonymizedAt is not null, party.OriginExternalId)
            .Should().Be((ChannelBuyerLabels.PurgedName, (string?)null, false, true, (string?)null));
        party.Addresses.Should().OnlyContain(a => a.Street == string.Empty && a.ZipCode == string.Empty);

        (await _h.MirrorAsync(A, ctx.Account, shared.ExternalId))!.BuyerDataPurgedAt.Should().NotBeNull();
        (await PartyStateAsync(A, shared.BuyerPartyId!.Value)).Should().Be(sharedBefore, "o comprador ainda tem pedido em andamento");
        (await PartyStateAsync(A, prePartyId)).Should().Be(preBefore, "o terceiro preexistente nunca é alterado (S-8)");

        var inv = (await _h.MirrorAsync(A, ctx.Account, invoiced.ExternalId))!;
        (inv.BuyerNickname, inv.BuyerExternalId, inv.BuyerName, inv.BuyerAddressStreet, inv.BuyerDataFiscalKept)
            .Should().Be(((string?)null, (string?)null, invoicedName, FiscalStreet, true), "com nota, o dado fiscal segue a guarda fiscal");
        (await _h.WithDbAsync(A, db => db.Parties.IgnoreQueryFilters().AsNoTracking().SingleAsync(p => p.Id == invoiced.BuyerPartyId))).AnonymizedAt.Should().BeNull();

        // Eliminar não mexe em título nem em estoque; a tela diz quando.
        (await _h.WithDbAsync(A, db => db.Receivables.IgnoreQueryFilters().CountAsync())).Should().Be(receivables);
        (await _h.WithDbAsync(A, db => db.StockMovements.CountAsync())).Should().Be(movements);
        (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/{created.Id}"))).GetProperty("buyerDataPurgedAt").ValueKind
            .Should().Be(JsonValueKind.String);

        // A trilha, o outbox e a saúde não têm o nome, o documento nem o endereço (CA 10 e 13).
        string[] secrets = [name, cpf, BrazilianDocuments.Format(cpf), DeliveryStreet, Recipient];
        (await AuditHitsAsync(A, secrets)).Should().Be(0);
        (await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Select(o => o.Payload).ToListAsync())).Should().NotContain(p => secrets.Any(p.Contains));
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Select(e => e.Message).ToListAsync())).Should().NotContain(p => secrets.Any(p.Contains));
    }

    // ---- CA 11 e 13: falha, repetição, módulo desligado e o job de uma empresa só na dela.

    [Fact]
    public async Task Falha_fica_para_a_proxima_rodada_na_saude_e_repetir_nao_muda_nada()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        await RetentionAsync(owner, 30);
        var name = CanaryName();
        var order = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), name, BuyerDocs.Cpf()));
        await StatusAsync(A, ctx, order.ExternalId, ChannelOrderStatus.Delivered);
        await DueAsync(A, order.Id);

        _h.PurgeCheckpoint.Fail[order.Id] = true;
        try
        {
            (await PurgeAsync(A)).Failed.Should().BeGreaterThanOrEqualTo(1);
        }
        finally
        {
            _h.PurgeCheckpoint.Fail.Clear();
        }

        (await _h.MirrorAsync(A, ctx.Account, order.ExternalId))!.BuyerDataPurgedAt.Should().BeNull();
        var health = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking()
            .SingleAsync(e => e.AccountId == ctx.Account && e.Kind == HealthKinds.BuyerDataPurgeFailed && e.Reference == order.ExternalId));
        health.ResolvedAt.Should().BeNull();
        health.Message.Should().NotContain(name);

        await PurgeAsync(A);
        await PurgeAsync(A);
        (await _h.MirrorAsync(A, ctx.Account, order.ExternalId))!.BuyerDataPurgedAt.Should().NotBeNull();
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().CountAsync(a => a.EntityId == order.Id.ToString() && a.Action == BuyerDataPurger.PurgedAction)))
            .Should().Be(1, "idempotente: o que já saiu não volta para a lista");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking()
            .SingleAsync(e => e.AccountId == ctx.Account && e.Kind == HealthKinds.BuyerDataPurgeFailed && e.Reference == order.ExternalId))).ResolvedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Job_roda_com_o_modulo_desligado_e_so_no_tenant_dele()
    {
        var ctxA = await LinkedAsync(A);
        var (_, ownerA) = await _h.OwnerAsync(A);
        await RetentionAsync(ownerA, 30);
        var orderA = await ImportAsync(A, ctxA, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        await StatusAsync(A, ctxA, orderA.ExternalId, ChannelOrderStatus.Delivered);
        await DueAsync(A, orderA.Id);

        var ctxB = await LinkedAsync(B);
        var (_, ownerB) = await _h.OwnerAsync(B);
        await RetentionAsync(ownerB, 30);
        var orderB = await ImportAsync(B, ctxB, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        await StatusAsync(B, ctxB, orderB.ExternalId, ChannelOrderStatus.Delivered);
        await DueAsync(B, orderB.Id);

        await ModuleAsync(B, "marketplaces", false);
        try
        {
            // Revisão B6: a empresa suspensa também roda (o prazo é legal); é a única rotina com essa exceção.
            var directory = new SuspendedDirectory(_h.Factory.Services.GetRequiredService<ITenantDirectory>(), B.Id);
            var job = ActivatorUtilities.CreateInstance<BuyerDataPurgeJob>(_h.Factory.Services, directory);
            await job.ExecuteAsync(B.Id, new BuyerDataPurgeArgs(), CancellationToken.None);
        }
        finally
        {
            await ModuleAsync(B, "marketplaces", true);
        }

        (await _h.MirrorAsync(B, ctxB.Account, orderB.ExternalId))!.BuyerDataPurgedAt.Should().NotBeNull("só apaga e o prazo continua correndo, mesmo sem o módulo");
        (await _h.MirrorAsync(A, ctxA.Account, orderA.ExternalId))!.BuyerDataPurgedAt.Should().BeNull("o job de uma empresa nunca toca a outra");
    }

    private sealed class SuspendedDirectory(ITenantDirectory inner, Guid suspended) : ITenantDirectory
    {
        public Task<IReadOnlyList<TenantInfo>> GetActiveAsync(CancellationToken cancellationToken = default) => inner.GetActiveAsync(cancellationToken);

        public async Task<TenantInfo?> FindAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            await inner.FindAsync(tenantId, cancellationToken) is { } t && t.Id == suspended ? t with { Status = TenantStatus.Suspended } : await inner.FindAsync(tenantId, cancellationToken);
    }

    private async Task ModuleAsync(Tenant tenant, string module, bool on)
    {
        await using (var scope = _h.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenant.Id, [new ModuleReleaseChange(module, on)], null, null))
                .IsSuccess.Should().BeTrue();
        }

        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    // ---- CA 12: o titular da LGPD.

    [Fact]
    public async Task Titular_anonimizado_respeita_o_provedor_a_guarda_fiscal_e_o_pedido_em_andamento()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var buyer = Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf());
        var plain = await ImportAsync(A, ctx, buyer);
        var invoiced = await ImportAsync(A, ctx, buyer);
        var open = await ImportAsync(A, ctx, buyer);
        var retained = await ImportAsync(A, ctx, buyer);
        await SetDeliveryAsync(owner, open.Id);
        foreach (var order in new[] { plain, invoiced, retained })
        {
            await StatusAsync(A, ctx, order.ExternalId, ChannelOrderStatus.Delivered);
        }

        await InvoiceAsync(A, invoiced, Today);
        // O provedor da LGPD marca o que anonimizou; o pedido sem a marca é o que ele reteve (revisão M7).
        var anonymized = new[] { plain.Id, invoiced.Id, open.Id };
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => anonymized.Contains(o.Id)).ExecuteUpdateAsync(s => s.SetProperty(o => o.BuyerAnonymizedAt, _h.Clock.GetUtcNow())));
        var partyId = plain.BuyerPartyId!.Value;

        await using (var scope = await _h.ScopeAsync(A))
        {
            var consumer = ActivatorUtilities.CreateInstance<BuyerDataSubjectAnonymizedConsumer>(scope.ServiceProvider);
            await consumer.HandleAsync(new SubjectAnonymized(PersonalDataSubjectKind.Party, partyId, partyId, null, "LGPD-TESTE-1", IdentityRemoved: false), CancellationToken.None);
        }

        var p = (await _h.MirrorAsync(A, ctx.Account, plain.ExternalId))!;
        (p.BuyerDataPurgedAt is not null, p.BuyerName, p.BuyerDocument, p.BuyerNickname).Should().Be((true, (string?)null, (string?)null, (string?)null));
        var i = (await _h.MirrorAsync(A, ctx.Account, invoiced.ExternalId))!;
        (i.BuyerDataPurgedAt is not null, i.BuyerDataFiscalKept, i.BuyerName).Should().Be((true, true, buyer.Name), "com nota, o nome segue a guarda fiscal");
        (await _h.MirrorAsync(A, ctx.Account, retained.ExternalId))!.BuyerDataPurgedAt.Should().BeNull("o provedor reteve: o consumidor não força");

        // Em andamento: a entrega fica (art. 16) e o pedido sai no dia em que terminar, sem o prazo da empresa.
        var o = (await _h.MirrorAsync(A, ctx.Account, open.ExternalId))!;
        (o.BuyerDataPurgedAt, o.BuyerDataPurgeRequestedAt is not null).Should().Be(((DateTimeOffset?)null, true));
        (await _h.WithDbAsync(A, db => db.SalesOrders.AsNoTracking().SingleAsync(s => s.Id == open.SalesOrderId))).ShipToStreet.Should().Be(DeliveryStreet);
        await StatusAsync(A, ctx, open.ExternalId, ChannelOrderStatus.Delivered);
        await PurgeAsync(A);
        (await _h.MirrorAsync(A, ctx.Account, open.ExternalId))!.BuyerDataPurgedAt.Should().NotBeNull("terminou: sai no mesmo dia");
        (await _h.WithDbAsync(A, db => db.SalesOrders.AsNoTracking().SingleAsync(s => s.Id == open.SalesOrderId))).ShipToStreet.Should().BeNull();
    }

    // ---- Revisão M3 e M4: a guarda fiscal vem do Fiscal na hora e tem fim.

    [Fact]
    public async Task Guarda_fiscal_vem_do_fiscal_sem_imposto_e_com_o_modulo_desligado_e_acaba_em_5_anos_do_exercicio()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        await RetentionAsync(owner, 30);
        var recentName = CanaryName();
        var recent = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), recentName, BuyerDocs.Cpf()));
        var old = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        foreach (var order in new[] { recent, old })
        {
            await StatusAsync(A, ctx, order.ExternalId, ChannelOrderStatus.Delivered);
            await DueAsync(A, order.Id);
        }

        // Nota sem imposto (o pedido não ganha a nota do imposto) e o módulo fiscal desligado na hora da eliminação.
        await InvoiceAsync(A, recent, Today);
        await InvoiceAsync(A, old, new DateOnly(Today.Year - 6, 3, 10));
        (await _h.MirrorAsync(A, ctx.Account, recent.ExternalId))!.TaxInvoiceId.Should().BeNull();
        var fiscalOn = (await _h.Factory.Services.GetRequiredService<ITenantResolver>().FindByIdAsync(A.Id))!.IsReleased("fiscal");
        if (fiscalOn)
        {
            await ModuleAsync(A, "fiscal", false);
        }

        BuyerDataPurgeRun run;
        try
        {
            run = await PurgeAsync(A);
        }
        finally
        {
            if (fiscalOn)
            {
                await ModuleAsync(A, "fiscal", true);
            }
        }

        var r = (await _h.MirrorAsync(A, ctx.Account, recent.ExternalId))!;
        (r.BuyerDataFiscalKept, r.BuyerName, r.BuyerDataFiscalKeptUntil).Should().Be((true, recentName, FiscalCustody.Until(Today)));
        (await _h.WithDbAsync(A, db => db.Parties.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == recent.BuyerPartyId))).AnonymizedAt.Should().BeNull("a nota na guarda segura o terceiro");

        // Nota de 6 anos atrás: a guarda acabou em 31/12 de (ano + 5); a segunda passada tira o dado fiscal e reavalia o terceiro na mesma rodada.
        run.CustodyEnded.Should().BeGreaterThanOrEqualTo(1);
        var o = (await _h.MirrorAsync(A, ctx.Account, old.ExternalId))!;
        (o.BuyerDataFiscalKept, o.BuyerName, o.BuyerDocument, o.BuyerDataFiscalKeptUntil).Should().Be((false, (string?)null, (string?)null, FiscalCustody.Until(new DateOnly(Today.Year - 6, 3, 10))));
        (await _h.WithDbAsync(A, db => db.Parties.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == old.BuyerPartyId))).AnonymizedAt.Should().NotBeNull();
    }

    // ---- Revisão M5: enviado sem entrega e pedido parado também encerram.

    [Fact]
    public async Task Enviado_sem_entrega_encerra_em_90_dias_e_pedido_parado_em_180()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        await RetentionAsync(owner, 30);
        var shipped = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        var stalled = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        var recentShipped = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        await StatusAsync(A, ctx, shipped.ExternalId, ChannelOrderStatus.Shipped);
        await StatusAsync(A, ctx, recentShipped.ExternalId, ChannelOrderStatus.Shipped);
        await AgeAsync(shipped.Id, BuyerDataRetention.ShippedClosesAfterDays + 31);
        await AgeAsync(stalled.Id, BuyerDataRetention.StalledClosesAfterDays + 31);
        await AgeAsync(recentShipped.Id, BuyerDataRetention.ShippedClosesAfterDays + 29);

        await PurgeAsync(A);
        (await _h.MirrorAsync(A, ctx.Account, shipped.ExternalId))!.BuyerDataPurgedAt.Should().NotBeNull("enviado há 121 dias: 90 para encerrar e 30 de prazo");
        (await _h.MirrorAsync(A, ctx.Account, stalled.ExternalId))!.BuyerDataPurgedAt.Should().NotBeNull("parado há 211 dias: 180 para encerrar e 30 de prazo");
        (await _h.MirrorAsync(A, ctx.Account, recentShipped.ExternalId))!.BuyerDataPurgedAt.Should().BeNull("ainda faltam 2 dias");
    }

    private Task<int> AgeAsync(Guid orderId, int days) => _h.WithDbAsync(A, db =>
        db.ChannelOrders.Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.LastFetchedAt, _h.Clock.GetUtcNow().AddDays(-days))));

    // ---- Revisão M6: a minimização sai de uma consulta e a falha vai para a Saúde.

    [Fact]
    public async Task Minimizacao_que_falha_fica_na_saude_e_a_rodada_seguinte_acha_o_terceiro()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        await RetentionAsync(owner, 30);
        var order = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        await StatusAsync(A, ctx, order.ExternalId, ChannelOrderStatus.Delivered);
        await DueAsync(A, order.Id);

        _h.PurgeCheckpoint.Fail[Guid.Empty] = true;
        try
        {
            await PurgeAsync(A);
        }
        finally
        {
            _h.PurgeCheckpoint.Fail.Clear();
        }

        (await _h.MirrorAsync(A, ctx.Account, order.ExternalId))!.BuyerDataPurgedAt.Should().NotBeNull("o pedido saiu; só a minimização falhou");
        (await _h.WithDbAsync(A, db => db.Parties.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == order.BuyerPartyId))).AnonymizedAt.Should().BeNull();
        var health = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking()
            .SingleAsync(e => e.AccountId == ctx.Account && e.Kind == HealthKinds.BuyerDataPurgeFailed && e.Reference == BuyerDataPurger.PartiesReference));
        (health.ResolvedAt, health.Message).Should().Be(((DateTimeOffset?)null, BuyerDataPurger.PartiesFailedText));

        await PurgeAsync(A);
        (await _h.WithDbAsync(A, db => db.Parties.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == order.BuyerPartyId))).AnonymizedAt.Should().NotBeNull("a segunda rodada acha o terceiro pela consulta");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking()
            .SingleAsync(e => e.AccountId == ctx.Account && e.Kind == HealthKinds.BuyerDataPurgeFailed && e.Reference == BuyerDataPurger.PartiesReference))).ResolvedAt.Should().NotBeNull();
    }

    // ---- Revisão B1 e B7: o Proprietário com o módulo desligado vê e corrige, com a leitura registrada; a marca não sai com o vínculo.

    [Fact]
    public async Task Proprietario_ve_o_comprador_com_o_modulo_desligado_e_a_mascara_nao_cai_sem_o_vinculo()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var name = CanaryName();
        var order = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), name, BuyerDocs.Cpf()));
        var partyId = order.BuyerPartyId!.Value;
        var viewer = await _h.UserAsync(A, "sales.view,parties.view");
        // B7: o vínculo com o canal sai (cadastro solto), a marca de comprador fica.
        await _h.WithDbAsync(A, db => db.Parties.Where(p => p.Id == partyId).ExecuteUpdateAsync(s => s.SetProperty(p => p.OriginChannel, (string?)null).SetProperty(p => p.OriginExternalId, (string?)null)));
        (await ChannelOrderHarness.JsonAsync(await viewer.GetAsync($"/api/v1/parties/{partyId}"))).GetProperty("buyerDataProtected").GetBoolean().Should().BeTrue();

        await ModuleAsync(A, "marketplaces", false);
        try
        {
            var before = await PartyReadsAsync(partyId);
            var party = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/parties/{partyId}"));
            (party.GetProperty("legalName").GetString(), party.GetProperty("buyerDataProtected").GetBoolean()).Should().Be((name, false));
            (await PartyReadsAsync(partyId)).Should().Be(before + 1);
            (await ChannelOrderHarness.JsonAsync(await viewer.GetAsync($"/api/v1/parties/{partyId}"))).GetProperty("buyerDataProtected").GetBoolean().Should().BeTrue();
        }
        finally
        {
            await ModuleAsync(A, "marketplaces", true);
        }
    }

    /// <summary>
    /// Segunda revisão: documento gravado e texto congelado levam o dado inteiro, mesmo gerados por quem não vê o comprador; a resposta a essa pessoa continua
    /// mascarada (PDF do orçamento guardado como anexo e termos congelados do pedido de venda).
    /// </summary>
    [Fact]
    public async Task Pdf_e_texto_congelado_levam_o_nome_inteiro_e_a_resposta_mascara()
    {
        var ctx = await LinkedAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var name = CanaryName();
        var order = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), name, BuyerDocs.Cpf()));
        var partyId = order.BuyerPartyId!.Value;
        var seller = await _h.UserAsync(A, "quotes.view,quotes.create,quotes.edit,parties.view,sales.view");

        var create = new HttpRequestMessage(HttpMethod.Post, "/api/v1/quotes") { Content = JsonContent.Create(new { partyId, contactId = (Guid?)null, siteAddressId = (Guid?)null }) };
        create.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await seller.SendAsync(create);
        created.IsSuccessStatusCode.Should().BeTrue(await created.Content.ReadAsStringAsync());
        var quote = await created.Content.ReadFromJsonAsync<JsonElement>();
        AllStrings(quote).Should().NotContain(name, "a resposta a quem não tem a ação vem mascarada");
        var quoteId = quote.GetProperty("id").GetGuid();
        (await seller.PostAsJsonAsync($"/api/v1/quotes/{quoteId}/items", new
        {
            kind = "Equipment", itemId = (Guid?)null, description = "Elevador 6 paradas", quantity = 1m, unitPrice = (decimal?)null, resetPrice = false,
            version = quote.GetProperty("version").GetUInt32(),
        })).EnsureSuccessStatusCode();

        var pdf = await ChannelOrderHarness.JsonAsync(await seller.PostAsync($"/api/v1/quotes/{quoteId}/pdf", null));
        AllStrings(pdf).Should().NotContain(name);
        // O anexo guardado passa pelo antivírus antes de baixar; o "Baixar PDF" monta o mesmo documento, gerado por quem não tem a ação.
        var bytes = await seller.GetByteArrayAsync($"/api/v1/quotes/{quoteId}/pdf");
        using (var document = UglyToad.PdfPig.PdfDocument.Open(bytes))
        {
            string.Join(" ", document.GetPages().Select(p => p.Text)).Should().Contain(name, "o PDF guardado leva o nome inteiro");
        }

        // Termos congelados do pedido de venda: gravados inteiros; a aba mascara para quem não tem a ação e mostra inteiro a quem tem.
        var type = BemAqui.BuildingBlocks.Terms.TermsDocumentTypes.Find(BemAqui.BuildingBlocks.Terms.TermsDocumentTypes.SalesOrder)!;
        var frozen = BemAqui.BuildingBlocks.Terms.TermsMarkup.Serialize(BemAqui.BuildingBlocks.Terms.TermsMarkup.Render("Cliente: {cliente}.", type.FieldCodes,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["cliente"] = name }).Blocks);
        await _h.WithDbAsync(A, db => db.Set<BemAqui.Sales.Domain.SalesOrder>().Where(o => o.Id == order.SalesOrderId)
            .ExecuteUpdateAsync(u => u.SetProperty(o => o.TermsText, "Cliente: {cliente}.").SetProperty(o => o.TermsFrozen, frozen)));
        (await seller.GetStringAsync($"/api/v1/sales/orders/{order.SalesOrderId}/terms")).Should().NotContain(name.Split(' ')[1]);
        (await owner.GetStringAsync($"/api/v1/sales/orders/{order.SalesOrderId}/terms")).Should().Contain(name);
        (await _h.WithDbAsync(A, db => db.Set<BemAqui.Sales.Domain.SalesOrder>().AsNoTracking().Where(o => o.Id == order.SalesOrderId).Select(o => o.TermsFrozen).FirstAsync()))
            .Should().Contain(name);
    }

    private Task<int> PartyReadsAsync(Guid partyId) => _h.WithDbAsync(A, db =>
        db.AuditEntries.AsNoTracking().CountAsync(a => a.EntityId == partyId.ToString() && a.Action == AuditActions.SensitiveRead));

    // ---- CA 13: outra empresa e id inexistente respondem o mesmo 404.

    [Fact]
    public async Task Pedido_de_outra_empresa_ou_inexistente_responde_404_igual()
    {
        var ctx = await LinkedAsync(A);
        var order = await ImportAsync(A, ctx, Buyer("B" + ChannelOrderHarness.Number(), CanaryName(), BuyerDocs.Cpf()));
        await _h.ReadyAsync(B);
        var (_, other) = await _h.OwnerAsync(B);
        foreach (var id in new[] { order.Id, Guid.NewGuid() })
        {
            var responses = new[]
            {
                await other.GetAsync($"/api/v1/marketplaces/orders/{id}/buyer"),
                await other.GetAsync($"/api/v1/marketplaces/orders/{id}/delivery"),
                await other.PostAsync($"/api/v1/marketplaces/orders/{id}/label", null),
                await other.PutAsJsonAsync($"/api/v1/marketplaces/orders/{id}/delivery", new { recipient = "X", zip = "01001000", street = "Rua", number = "1", city = "São Paulo", state = "SP", ibgeCode = "3550308" }),
            };
            foreach (var response in responses)
            {
                response.StatusCode.Should().Be(HttpStatusCode.NotFound);
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("not_found");
            }
        }
    }
}
