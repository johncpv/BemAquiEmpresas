using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.PublishedStockHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00g1, achados Médios e Baixos da revisão de segurança (limite de lote 3): "Aplicar e reenviar" segue a regra de ligar (escolha dos que zeram e aprovação acima
/// do lote), a aprovação recebe a escolha do aprovador (o "Deixar fora" de quem pediu só vale quando a chave liga), o "Não lido" fica fora do envio, o alvo gravado não
/// fica velho (desvincular, reativar), quem só aprova consegue ver a prévia e aprovar, e os baixos (reserva obrigatória, desconectar desliga a chave, aprovar sem
/// prévia, estoque mascarado sem <c>inventory.view</c>). Nenhuma chamada ao canal.
/// </summary>
public class PublishedStockReviewTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly PublishedStockHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    /// <summary>Conta com um produto de 8 disponíveis e anúncios iguais (8 no canal); <paramref name="withZero"/> acrescenta um que vai a zero (produto sem saldo, 5 no canal).</summary>
    private async Task<(HttpClient Owner, Guid Account, Guid Location, Guid Product, Dictionary<string, Guid> Links)> SetupAsync(int same, bool withZero)
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("RV"));
        var zero = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("RZ"));
        await _h.ReceiveAsync(A, product, location, 8m);
        var account = await _h.AccountAsync(A, location);
        var links = new Dictionary<string, Guid>();
        for (var i = 0; i < same; i++)
        {
            var listing = await _h.ListingAsync(A, account, 8m, title: "same" + i);
            links["same" + i] = await _h.LinkAsync(A, account, listing.Id, product);
        }

        if (withZero)
        {
            var listing = await _h.ListingAsync(A, account, 5m, title: "zero");
            links["zero"] = await _h.LinkAsync(A, account, listing.Id, zero);
            links["zeroProduct"] = zero;
        }

        return (owner, account, location, product, links);
    }

    private static async Task<HttpResponseMessage> ParametersAsync(HttpClient client, Guid account, Guid location, decimal safety, string? previewId, string? zeroDecision, uint version) =>
        await client.PutAsJsonAsync($"{Account(account)}/stock-parameters", new { stockLocationId = location, safetyStockUnits = safety, previewId, version, zeroDecision });

    // ---- Achado 2: "Aplicar e reenviar" exige a escolha dos que zeram e o "Deixar fora" desliga só esses
    [Fact]
    public async Task Aplicar_e_reenviar_exige_a_escolha_dos_que_zeram_e_deixar_fora_desliga_esses()
    {
        var (owner, account, location, _, links) = await SetupAsync(1, withZero: true);
        await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: "Zero"));
        var previewId = (await PreviewAsync(owner, account, "?safetyStockUnits=2")).GetProperty("previewId").GetString();
        var version = await VersionAsync(owner, account);

        (await JsonAsync(await ParametersAsync(owner, account, location, 2m, previewId, null, version), HttpStatusCode.UnprocessableEntity))
            .GetProperty("errors").TryGetProperty("zeroDecision", out _).Should().BeTrue();
        await JsonAsync(await ParametersAsync(owner, account, location, 2m, previewId, "Hold", version));

        var zero = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().SingleAsync(k => k.Id == links["zero"]));
        (zero.PublishStock, zero.PublishStockOffReason).Should().Be((false, ListingLink.HeldAtZeroReason));
        var states = (await _h.StatesAsync(A, account)).ToDictionary(s => s.LinkId);
        (states[links["same0"]].StockTarget, states[links["same0"]].StockStatus).Should().Be((6m, PublishedStockStatus.Pending));
        await _h.NoChannelCallAsync(A, account);
    }

    // ---- Achado 2: mudança acima do lote, sem marketplaces.approve, leva a conta a "Aguardando aprovação"
    [Fact]
    public async Task Aplicar_e_reenviar_acima_do_lote_sem_approve_cai_em_aprovacao()
    {
        var (owner, account, location, _, _) = await SetupAsync(4, withZero: false);
        await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: null));
        var editor = await _h.UserAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        var preview = await PreviewAsync(editor, account, "?safetyStockUnits=2");
        (preview.GetProperty("changed").GetInt32(), preview.GetProperty("needsApproval").GetBoolean()).Should().Be((4, true));

        await JsonAsync(await ParametersAsync(editor, account, location, 2m, preview.GetProperty("previewId").GetString(), null, await VersionAsync(editor, account)));
        var row = await _h.AccountRowAsync(A, account);
        (row.PublishStockEnabled, row.IsStockApprovalPending, row.SafetyStockUnits).Should().Be((false, true, 2m));
        (await _h.StatesAsync(A, account)).Should().OnlyContain(s => s.StockStatus == PublishedStockStatus.Skipped, "nada é enviado até alguém aprovar");
    }

    // ---- Achados 3 e 9: o "Deixar fora" de quem pediu só vale quando a chave liga; o aprovador vê e escolhe
    [Fact]
    public async Task Aprovacao_recebe_a_escolha_do_aprovador_e_o_deixar_fora_so_vale_ao_ligar()
    {
        // 4 iguais + 1 que zera: mesmo deixando o que zera fora, 4 passam do lote de 3.
        var (owner, account, _, _, links) = await SetupAsync(4, withZero: true);
        var editor = await _h.UserAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        await JsonAsync(await TurnOnAsync(editor, account, zeroDecision: "Hold"));
        var row = await _h.AccountRowAsync(A, account);
        (row.IsStockApprovalPending, row.StockApprovalZeroDecision).Should().Be((true, "Hold"));
        (await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().SingleAsync(k => k.Id == links["zero"]))).PublishStock
            .Should().BeTrue("o \"Deixar fora\" do pedido só é aplicado quando a chave liga de fato");

        var preview = await PreviewAsync(owner, account);
        preview.GetProperty("requestedZeroDecision").GetString().Should().Be("Hold", "o aprovador vê a escolha de quem pediu");
        var approve = $"{Account(account)}/publish-stock/approve";
        var version = await VersionAsync(owner, account);
        (await JsonAsync(await owner.PostAsJsonAsync(approve, new { previewId = (string?)null, version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("preview_required", "achado 11");
        (await JsonAsync(await owner.PostAsJsonAsync(approve, new { previewId = preview.GetProperty("previewId").GetString(), version }), HttpStatusCode.UnprocessableEntity))
            .GetProperty("errors").TryGetProperty("zeroDecision", out _).Should().BeTrue("o aprovador escolhe");

        var approved = await JsonAsync(await owner.PostAsJsonAsync(approve, new { previewId = preview.GetProperty("previewId").GetString(), zeroDecision = "Hold", version }));
        approved.GetProperty("publishStockEnabled").GetBoolean().Should().BeTrue();
        var zero = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().SingleAsync(k => k.Id == links["zero"]));
        (zero.PublishStock, zero.PublishStockOffReason).Should().Be((false, ListingLink.HeldAtZeroReason));
    }

    [Fact]
    public async Task Grupo_que_zera_mudou_desde_o_pedido_o_aprovador_escolhe_de_novo()
    {
        var (owner, account, location, _, links) = await SetupAsync(3, withZero: true);
        var editor = await _h.UserAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        await JsonAsync(await TurnOnAsync(editor, account, zeroDecision: "Zero"));
        await _h.ReceiveAsync(A, links["zeroProduct"], location, 3m);

        var preview = await PreviewAsync(owner, account);
        Count(preview, "ToZero").Should().Be(0);
        preview.GetProperty("requestedZeroDecision").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "o grupo \"vão a zero\" mudou desde o pedido");
    }

    // ---- Achado 4: o "Não lido" fica fora do envio, com o motivo, e nunca conta como "vão a zero"
    [Fact]
    public async Task Nao_lido_com_alvo_zero_fica_fora_do_envio_com_o_motivo()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("NL"));
        var account = await _h.AccountAsync(A, location);
        var listing = await _h.ListingAsync(A, account, null);
        var link = await _h.LinkAsync(A, account, listing.Id, product);

        var preview = await PreviewAsync(owner, account);
        (Count(preview, "Unread"), Count(preview, "ToZero"), preview.GetProperty("toSend").GetInt32()).Should().Be((1, 0, 0));
        await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: null));
        var state = (await _h.StatesAsync(A, account)).Single(s => s.LinkId == link);
        (state.StockStatus, state.StockSkipReason, state.StockTarget).Should().Be((PublishedStockStatus.Skipped, PublishedStockSkipReason.Unread, (decimal?)null));
        var line = await ListingStockAsync(owner, account, listing.Id);
        (line.GetProperty("state").GetString(), line.GetProperty("reason").GetString()).Should().Be(("Off", "Quantidade no canal não lida"));
    }

    // ---- Achado 5: o alvo gravado não fica velho
    [Fact]
    public async Task Desvincular_tira_o_alvo_e_reativar_o_produto_recalcula()
    {
        var (owner, account, _, product, links) = await SetupAsync(2, withZero: false);
        await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: null));

        (await owner.PostAsync($"/api/v1/catalog/products/{product}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ConsumeAsync(product);
        (await _h.StatesAsync(A, account)).Should().OnlyContain(s => s.StockTarget == 0m);
        (await owner.PostAsync($"/api/v1/catalog/products/{product}/reactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ConsumeAsync(product);
        (await _h.StatesAsync(A, account)).Should().OnlyContain(s => s.StockTarget == 8m && s.StockStatus == PublishedStockStatus.Pending, "reativado, o alvo volta");

        var version = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.Id == links["same0"]).Select(k => k.Version).SingleAsync());
        (await owner.PostAsJsonAsync($"{Account(account)}/links/{links["same0"]}/unlink", new { version })).IsSuccessStatusCode.Should().BeTrue();
        var state = await _h.WithDbAsync(A, db => db.PublishedStates.AsNoTracking().SingleAsync(s => s.LinkId == links["same0"]));
        (state.StockStatus, state.StockSkipReason, state.StockTarget).Should().Be((PublishedStockStatus.Skipped, PublishedStockSkipReason.Unlinked, (decimal?)null));
    }

    private async Task ConsumeAsync(Guid product)
    {
        await using var scope = await _h.ScopeAsync(A);
        await ActivatorUtilities.CreateInstance<ProductLinkConsumer>(scope.ServiceProvider).HandleAsync(new BemAqui.Catalog.Contracts.ProductChanged(product), CancellationToken.None);
    }

    // ---- Achado 6: quem só aprova vê a prévia e aprova; simular continua exigindo edit
    [Fact]
    public async Task Quem_so_aprova_ve_a_previa_sem_simulacao_e_aprova()
    {
        var (_, account, _, _, _) = await SetupAsync(4, withZero: false);
        var editor = await _h.UserAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        await JsonAsync(await TurnOnAsync(editor, account, zeroDecision: null));
        (await _h.AccountRowAsync(A, account)).IsStockApprovalPending.Should().BeTrue();

        var approver = await _h.UserAsync(A, ["marketplaces.approve"]);
        var preview = await PreviewAsync(approver, account);
        (await approver.GetAsync($"{Account(account)}/stock-preview?safetyStockUnits=1")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "simular exige edit");
        var version = (await _h.AccountRowAsync(A, account)).Version;
        await JsonAsync(await approver.PostAsJsonAsync($"{Account(account)}/publish-stock/approve", new { previewId = preview.GetProperty("previewId").GetString(), version }));
        (await _h.AccountRowAsync(A, account)).PublishStockEnabled.Should().BeTrue();
    }

    // ---- Baixos: 7 (estoque mascarado), 8 (reserva obrigatória) e 10 (desconectar)
    [Fact]
    public async Task Sem_inventory_view_so_o_alvo_reserva_obrigatoria_e_desconectar_desliga_a_chave()
    {
        var (owner, account, location, _, links) = await SetupAsync(1, withZero: false);
        var viewer = await _h.UserAsync(A, ["marketplaces.view"]);
        var listing = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.Id == links["same0"]).Select(k => k.ListingId).SingleAsync());
        var line = await ListingStockAsync(viewer, account, listing);
        (line.GetProperty("onHand").ValueKind, line.GetProperty("available").ValueKind, line.GetProperty("target").GetDecimal())
            .Should().Be((System.Text.Json.JsonValueKind.Null, System.Text.Json.JsonValueKind.Null, 8m));

        (await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/stock-parameters", new { stockLocationId = location, previewId = (string?)null, version = await VersionAsync(owner, account) }),
            HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("safetyStockUnits", out _).Should().BeTrue();

        await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: null));
        await _h.WithDbAsync(A, async db =>
        {
            (await db.ChannelAccounts.SingleAsync(a => a.Id == account)).Disconnect(Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            return await db.SaveChangesAsync();
        });
        (await _h.AccountRowAsync(A, account)).PublishStockEnabled.Should().BeFalse("conta desconectada não fica com a chave ligada");
        var version = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.Id == links["same0"]).Select(k => k.Version).SingleAsync());
        (await owner.PutAsJsonAsync($"{Account(account)}/links/{links["same0"]}/publish-stock", new { enabled = false, version })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
