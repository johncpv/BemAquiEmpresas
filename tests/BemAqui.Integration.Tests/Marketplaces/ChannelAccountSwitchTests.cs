using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Marketplaces.PublishedStockHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00g1, as três chaves e a prévia com PostgreSQL real: "Enviar estoque" só com "Importar pedidos", desligar "Importar pedidos" desliga as duas, a prévia agrupada
/// com os limites de cada grupo, a confirmação própria dos que vão a zero ("Zerar" ou "Deixar fora"), a prévia vencida, a pergunta do outro sistema, o limite de lote
/// com e sem <c>marketplaces.approve</c>, a situação da conta (decisão guardada, alvo <c>Pending</c>) e a mudança de parâmetro com a chave ligada. Nenhuma chamada ao
/// canal: o conector de teste não é chamado e a fila da conta fica vazia.
/// </summary>
public class ChannelAccountSwitchTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly PublishedStockHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    /// <summary>
    /// Conta com um produto de 8 disponíveis (e outro sem saldo) e quatro anúncios: 5 → 0 (zera), 10 → 4 (cai mais da metade, 2 por venda), 2 → 8 (sobe) e 8 → 8 (igual).
    /// </summary>
    private async Task<(HttpClient Owner, Guid Account, Guid Location, Guid Product, Dictionary<string, Guid> Links)> GroupedAsync(bool importOrders = true)
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("SW"));
        var zero = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("SZ"));
        await _h.ReceiveAsync(A, product, location, 8m);
        var account = await _h.AccountAsync(A, location, importOrders: importOrders);
        var links = new Dictionary<string, Guid>();
        foreach (var (name, channel, units, p) in new[] { ("zero", 5m, 1, zero), ("half", 10m, 2, product), ("rise", 2m, 1, product), ("same", 8m, 1, product) })
        {
            var listing = await _h.ListingAsync(A, account, channel, title: name);
            links[name] = await _h.LinkAsync(A, account, listing.Id, p, units);
        }

        return (owner, account, location, product, links);
    }

    // ---- CA 8: conta nova nasce com "Enviar estoque" e "Enviar preço" desligadas
    [Fact]
    public async Task Conta_nova_nasce_com_enviar_estoque_e_enviar_preco_desligadas()
    {
        var owner = await _h.OwnerAsync(A);
        var account = await _h.AccountAsync(A, null, importOrders: false);
        var detail = await JsonAsync(await owner.GetAsync(Account(account)));
        (detail.GetProperty("importOrdersEnabled").GetBoolean(), detail.GetProperty("publishStockEnabled").GetBoolean(), detail.GetProperty("publishPriceEnabled").GetBoolean())
            .Should().Be((false, false, false));
        detail.GetProperty("safetyStockUnits").GetDecimal().Should().Be(0m);
    }

    // ---- CA 9: "Enviar estoque" exige "Importar pedidos"
    [Fact]
    public async Task Ligar_enviar_estoque_sem_importar_pedidos_responde_409_orders_import_required()
    {
        var (owner, account, _, _, _) = await GroupedAsync(importOrders: false);
        var refused = await JsonAsync(await TurnOnAsync(owner, account), HttpStatusCode.Conflict);
        refused.GetProperty("code").GetString().Should().Be("orders_import_required");
        refused.GetProperty("detail").GetString().Should().Be("Ligue 'Importar pedidos' antes: sem os pedidos, o sistema devolveria ao canal a unidade que já foi vendida lá.");
        (await _h.AccountRowAsync(A, account)).PublishStockEnabled.Should().BeFalse();
    }

    // ---- CA 10: desligar "Importar pedidos" desliga as duas na mesma gravação
    [Fact]
    public async Task Desligar_importar_pedidos_desliga_tambem_enviar_estoque()
    {
        var (owner, account, _, _, _) = await GroupedAsync();
        await JsonAsync(await TurnOnAsync(owner, account));
        var off = await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/import-orders", new { enabled = false, version = await VersionAsync(owner, account) }));
        (off.GetProperty("importOrdersEnabled").GetBoolean(), off.GetProperty("publishStockEnabled").GetBoolean()).Should().Be((false, false));
        (await _h.StatesAsync(A, account)).Should().NotContain(s => s.StockStatus == PublishedStockStatus.Pending, "o alvo volta a não ser exercido");

        // Restrição também no banco: nunca "Enviar estoque" ligada sem "Importar pedidos".
        var violation = async () => await _h.WithDbAsync(A, db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE marketplaces.channel_accounts SET publish_stock_enabled = true, import_orders_enabled = false WHERE id = {account}"));
        await violation.Should().ThrowAsync<Exception>();
    }

    // ---- CA 11, 12 e 13: a prévia agrupada, "Zerar" e a auditoria com quem ligou
    [Fact]
    public async Task Previa_agrupa_pelos_limites_e_zerar_liga_com_alvo_pendente_e_auditoria()
    {
        var (owner, account, _, _, links) = await GroupedAsync();
        var preview = await PreviewAsync(owner, account, "?group=ToZero&pageSize=1");
        (Count(preview, "ToZero"), Count(preview, "DropHalf"), Count(preview, "Rise"), Count(preview, "Same"), Count(preview, "Drop")).Should().Be((1, 1, 1, 1, 0));
        preview.GetProperty("items").GetArrayLength().Should().Be(1);
        preview.GetProperty("readAt").ValueKind.Should().NotBe(System.Text.Json.JsonValueKind.Null, "a prévia diz de quando é a leitura do canal");

        // Sem escolher o que fazer com os que zeram, nada liga.
        (await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: null), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("zeroDecision", out _)
            .Should().BeTrue();
        (await _h.AccountRowAsync(A, account)).PublishStockEnabled.Should().BeFalse();

        await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: "Zero"));
        var row = await _h.AccountRowAsync(A, account);
        (row.PublishStockEnabled, row.OtherSystemUpdatesStock).Should().Be((true, "No"));
        row.PublishStockEnabledBy.Should().NotBeNull("guarda quem ligou");
        var states = (await _h.StatesAsync(A, account)).ToDictionary(s => s.LinkId);
        states.Values.Should().OnlyContain(s => s.StockStatus == PublishedStockStatus.Pending);
        (states[links["zero"]].StockTarget, states[links["half"]].StockTarget, states[links["rise"]].StockTarget, states[links["same"]].StockTarget).Should().Be((0m, 4m, 8m, 8m));
        var audit = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(e => e.Entity == "ChannelAccount" && e.EntityId == account.ToString()).ToListAsync());
        audit.Should().Contain(e => e.Changes.Contains("publishStockEnabled") && e.Changes.Contains("otherSystemUpdatesStock") && e.UserId != null);
        await _h.NoChannelCallAsync(A, account);
    }

    [Fact]
    public async Task Deixar_fora_desliga_o_envio_so_dos_que_iriam_a_zero_com_o_motivo()
    {
        var (owner, account, _, _, links) = await GroupedAsync();
        await JsonAsync(await TurnOnAsync(owner, account, zeroDecision: "Hold"));
        var all = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.AccountId == account).ToDictionaryAsync(k => k.Id));
        (all[links["zero"]].PublishStock, all[links["zero"]].PublishStockOffReason).Should().Be((false, ListingLink.HeldAtZeroReason));
        all.Values.Count(k => k.PublishStock).Should().Be(3);
        var states = (await _h.StatesAsync(A, account)).ToDictionary(s => s.LinkId);
        (states[links["zero"]].StockStatus, states[links["zero"]].StockSkipReason).Should().Be((PublishedStockStatus.Skipped, PublishedStockSkipReason.Disabled));

        // "Enviar estoque deste anúncio": a volta, com a prévia daquele vínculo e, como ele vai a zero, "Zerar" (revisão, achado 1).
        var route = $"{Account(account)}/links/{links["zero"]}/publish-stock";
        (await JsonAsync(await owner.PutAsJsonAsync(route, new { enabled = true, version = all[links["zero"]].Version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("preview_required");
        var linkPreview = (await PreviewAsync(owner, account, $"?linkId={links["zero"]}")).GetProperty("previewId").GetString();
        (await JsonAsync(await owner.PutAsJsonAsync(route, new { enabled = true, version = all[links["zero"]].Version, previewId = linkPreview }), HttpStatusCode.UnprocessableEntity))
            .GetProperty("errors").TryGetProperty("zeroDecision", out _).Should().BeTrue();
        await JsonAsync(await owner.PutAsJsonAsync(route, new { enabled = true, version = all[links["zero"]].Version, previewId = linkPreview, zeroDecision = "Zero" }),
            HttpStatusCode.NoContent);
        (await _h.StatesAsync(A, account)).Single(s => s.LinkId == links["zero"]).StockStatus.Should().Be(PublishedStockStatus.Pending);
    }

    // ---- CA 14: a prévia vencida
    [Fact]
    public async Task Saldo_mudou_depois_da_previa_responde_409_preview_stale_e_nada_liga()
    {
        var (owner, account, location, product, _) = await GroupedAsync();
        var previewId = (await PreviewAsync(owner, account)).GetProperty("previewId").GetString();
        await _h.ReceiveAsync(A, product, location, 5m);
        var stale = await JsonAsync(await TurnOnAsync(owner, account, previewId: previewId), HttpStatusCode.Conflict);
        (stale.GetProperty("code").GetString(), stale.GetProperty("detail").GetString()).Should().Be(("preview_stale", "O estoque mudou desde a prévia. Confira de novo."));
        (await _h.AccountRowAsync(A, account)).PublishStockEnabled.Should().BeFalse();
        // O aviso do produto criado (entregue pelo outbox em segundo plano) pode gravar o alvo com "chave desligada"; o que importa é nada entrar no envio.
        // Pode não haver linha nenhuma (o aviso ainda não chegou); se houver, é "fora do envio" por chave desligada.
        (await _h.StatesAsync(A, account)).Should().NotContain(s => s.StockStatus != PublishedStockStatus.Skipped || s.StockSkipReason != PublishedStockSkipReason.KeyOff);
    }

    // ---- CA 15: a pergunta do outro sistema
    [Fact]
    public async Task Nao_sei_exige_entendi_e_a_resposta_fica_gravada()
    {
        var (owner, account, _, _, _) = await GroupedAsync();
        (await JsonAsync(await TurnOnAsync(owner, account, otherSystem: "Unknown"), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("understood", out _)
            .Should().BeTrue();
        (await JsonAsync(await TurnOnAsync(owner, account, otherSystem: "Talvez"), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("otherSystem", out _)
            .Should().BeTrue();
        await JsonAsync(await TurnOnAsync(owner, account, otherSystem: "Unknown", understood: true));
        (await _h.AccountRowAsync(A, account)).OtherSystemUpdatesStock.Should().Be("Unknown");
    }

    // ---- CA 16: acima do limite de lote, sem e com marketplaces.approve
    [Fact]
    public async Task Acima_do_limite_sem_approve_fica_aguardando_aprovacao_e_quem_aprova_liga()
    {
        var (owner, account, _, _, _) = await GroupedAsync();
        var editor = await _h.UserAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        var preview = await PreviewAsync(editor, account);
        preview.GetProperty("toSend").GetInt32().Should().Be(4);
        preview.GetProperty("needsApproval").GetBoolean().Should().BeTrue($"4 anúncios passam do limite de {BatchLimit}");

        var waiting = await JsonAsync(await TurnOnAsync(editor, account, previewId: preview.GetProperty("previewId").GetString()));
        (waiting.GetProperty("publishStockEnabled").GetBoolean(), waiting.GetProperty("publishStockAwaitingApproval").GetBoolean()).Should().Be((false, true));
        (await _h.StatesAsync(A, account)).Should().OnlyContain(s => s.StockStatus == PublishedStockStatus.Skipped && s.StockSkipReason == PublishedStockSkipReason.KeyOff,
            "nada é enviado até alguém aprovar");
        (await editor.PostAsJsonAsync($"{Account(account)}/publish-stock/approve", new { previewId = "x", version = 0u })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var approved = await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/publish-stock/approve",
            new { previewId = (await PreviewAsync(owner, account)).GetProperty("previewId").GetString(), zeroDecision = "Zero", version = await VersionAsync(owner, account) }));
        (approved.GetProperty("publishStockEnabled").GetBoolean(), approved.GetProperty("publishStockAwaitingApproval").GetBoolean()).Should().Be((true, false));
        (await _h.StatesAsync(A, account)).Should().OnlyContain(s => s.StockStatus == PublishedStockStatus.Pending);
    }

    [Fact]
    public async Task Quem_tem_approve_confirma_e_aprova_no_mesmo_passo()
    {
        var (owner, account, _, _, _) = await GroupedAsync();
        var preview = await PreviewAsync(owner, account);
        preview.GetProperty("needsApproval").GetBoolean().Should().BeFalse();
        var on = await JsonAsync(await TurnOnAsync(owner, account, previewId: preview.GetProperty("previewId").GetString()));
        (on.GetProperty("publishStockEnabled").GetBoolean(), on.GetProperty("publishStockAwaitingApproval").GetBoolean()).Should().Be((true, false));
    }

    // ---- CA 11: a conta parada guarda a decisão, mas não a exerce
    [Theory]
    [InlineData("Paused")]
    [InlineData("AccessExpired")]
    public async Task Conta_parada_guarda_a_decisao_e_o_alvo_fica_pendente(string status)
    {
        var (owner, account, _, _, _) = await GroupedAsync();
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            (status == "Paused" ? row.Pause(Guid.NewGuid(), DateTimeOffset.UtcNow) : row.MarkAccessExpired(null)).IsSuccess.Should().BeTrue();
            return await db.SaveChangesAsync();
        });

        await JsonAsync(await TurnOnAsync(owner, account));
        (await _h.AccountRowAsync(A, account)).PublishStockEnabled.Should().BeTrue("a decisão fica guardada");
        (await _h.StatesAsync(A, account)).Should().OnlyContain(s => s.StockStatus == PublishedStockStatus.Pending);
        var listing = await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().FirstAsync(l => l.AccountId == account));
        (await ListingStockAsync(owner, account, listing.Id)).GetProperty("exercised").GetBoolean().Should().BeFalse();
        await _h.NoChannelCallAsync(A, account);
    }

    // ---- CA 17: mudar a reserva com a chave ligada pede a prévia e "Aplicar e reenviar"
    [Fact]
    public async Task Mudar_a_reserva_com_a_chave_ligada_so_grava_com_a_previa()
    {
        var (owner, account, location, _, links) = await GroupedAsync();
        await JsonAsync(await TurnOnAsync(owner, account));
        var version = await VersionAsync(owner, account);
        var required = await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/stock-parameters",
            new { stockLocationId = location, safetyStockUnits = 2m, previewId = (string?)null, version }), HttpStatusCode.Conflict);
        required.GetProperty("code").GetString().Should().Be("preview_required");
        var oldRoute = await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/parameters",
            new { label = (string?)null, storeId = (Guid?)null, stockLocationId = await _h.LocationAsync(A), version }), HttpStatusCode.Conflict);
        oldRoute.GetProperty("code").GetString().Should().Be("preview_required", "o local também só muda pela prévia");

        var preview = await PreviewAsync(owner, account, "?safetyStockUnits=2");
        preview.GetProperty("changed").GetInt32().Should().Be(3, "rise e same caem de 8 para 6, half de 4 para 3; o que zera continua em zero");
        await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/stock-parameters",
            new { stockLocationId = location, safetyStockUnits = 2m, previewId = preview.GetProperty("previewId").GetString(), version, zeroDecision = "Zero" }));
        var states = (await _h.StatesAsync(A, account)).ToDictionary(s => s.LinkId);
        (states[links["rise"]].StockTarget, states[links["half"]].StockTarget).Should().Be((6m, 3m));
        var audit = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(e => e.Entity == "ChannelAccount" && e.EntityId == account.ToString()).ToListAsync());
        audit.Should().Contain(e => e.Changes.Contains("safetyStockUnits"));
        await _h.NoChannelCallAsync(A, account);
    }
}
