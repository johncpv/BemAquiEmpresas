using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00p2, integração (Testcontainers, conector de teste e o Fiscal de teste da MKT-00p): sem consentimento nada é emitido; o consentimento exige
/// <c>fiscal.approve</c>, <c>marketplaces.edit</c> e o 2FA no ato; com ele, a rodada emite sozinha dentro do teto, uma nota por pedido mesmo com duas rodadas
/// juntas, para no teto, na pausa (da conta e geral) e nas falhas seguidas, e não emite o pedido cancelado no canal nem o que a prévia recusa.
/// </summary>
public class ChannelAutoInvoiceTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private ScriptedSalesOrderInvoicing Fiscal => _h.Factory.Services.GetRequiredService<ScriptedSalesOrderInvoicing>();

    private static string Url(Guid account) => $"/api/v1/marketplaces/accounts/{account}/auto-invoice";

    /// <summary>Conta nova do canal de teste, com um produto vinculado (cada teste tem a sua; o consentimento é por conta).</summary>
    private async Task<(Guid Account, string Seller, OrderScript Script, string Listing)> AccountAsync()
    {
        await _h.ReadyAsync(A);
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 50);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        return (account, seller, script, listing);
    }

    /// <summary>Pedido pago no canal agora (depois do consentimento), importado como pedido de venda pago.</summary>
    private async Task<ChannelOrder> PaidAsync((Guid Account, string Seller, OrderScript Script, string Listing) a)
    {
        var id = ChannelOrderHarness.Number();
        a.Script.Orders[id] = _h.Order(id, a.Seller, [ChannelOrderHarness.Line(a.Listing, 1m, 150m)], orderedAt: _h.Clock.GetUtcNow().AddMinutes(1));
        await _h.FetchAsync(A, a.Account, id);
        var mirror = (await _h.MirrorAsync(A, a.Account, id))!;
        mirror.SalesOrderId.Should().NotBeNull();
        return mirror;
    }

    private static async Task<JsonElement> GrantAsync(HttpClient client, Guid account, int count = 20, decimal amount = 100_000m, int failures = 3)
    {
        var view = await ChannelOrderHarness.JsonAsync(await client.GetAsync(Url(account)));
        return await ChannelOrderHarness.JsonAsync(await client.PutAsJsonAsync(Url(account),
            new { dailyCount = count, dailyAmount = amount, failureLimit = failures, accepted = true, termsHash = ChannelAutoInvoiceRules.TermsHash, version = view.GetProperty("version").GetUInt32() }));
    }

    private async Task<ChannelAutoInvoiceRun> RunAsync()
    {
        await using var scope = await _h.ScopeAsync(A);
        return await scope.ServiceProvider.GetRequiredService<ChannelAutoInvoiceRunner>().RunAsync();
    }

    private int IssuedCount(ChannelOrder order) => Fiscal.Issued.Count(id => id == order.SalesOrderId);

    // ---- CA 10: sem o consentimento (o padrão), nenhuma nota sai sozinha, nem com o job rodando de novo.

    [Fact]
    public async Task Sem_consentimento_nenhuma_nota_e_emitida_mesmo_com_o_job_rodando()
    {
        var a = await AccountAsync();
        var order = await PaidAsync(a);
        var job = _h.Factory.Services.GetRequiredService<ChannelAutoInvoiceJob>();
        await job.ExecuteAsync(A.Id, new ChannelAutoInvoiceArgs(), CancellationToken.None);
        _h.Clock.Advance(TimeSpan.FromHours(1));
        await job.ExecuteAsync(A.Id, new ChannelAutoInvoiceArgs(), CancellationToken.None);

        IssuedCount(order).Should().Be(0);
        Fiscal.Previewed.Should().NotContain(order.SalesOrderId!.Value, "sem consentimento a rodada nem olha o pedido");
        (await _h.MirrorAsync(A, a.Account, order.ExternalId))!.AutoInvoiceClaimedAt.Should().BeNull();
    }

    // ---- CA 11: fiscal.approve + marketplaces.edit + 2FA no ato; texto gravado; Proprietários avisados; desligar e pausar sem 2FA.

    [Fact]
    public async Task Consentimento_exige_fiscal_approve_marketplaces_edit_e_2FA_e_desligar_nao_pede_2FA()
    {
        var a = await AccountAsync();
        var (_, readyOwner, _) = await _h.ReadyAsync(A);
        var (_, ownerNoProof) = await _h.OwnerAsync(A);
        var (ownerId, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        var editor = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit", recentTwoFactor: true);
        var version = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync(Url(a.Account)))).GetProperty("version").GetUInt32();
        object Body(bool accepted = true, string? hash = null) => new { dailyCount = 5, dailyAmount = 1000m, failureLimit = 3, accepted, termsHash = hash ?? ChannelAutoInvoiceRules.TermsHash, version };

        (await editor.PutAsJsonAsync(Url(a.Account), Body())).StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem fiscal.approve");
        var noProof = await ownerNoProof.PutAsJsonAsync(Url(a.Account), Body());
        noProof.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ChannelOrderHarness.JsonAsync(noProof, HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("two_factor_required");
        (await owner.PutAsJsonAsync(Url(a.Account), Body(accepted: false))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "o texto tem de ser aceito");
        (await owner.PutAsJsonAsync(Url(a.Account), Body(hash: "0000"))).StatusCode.Should().Be(HttpStatusCode.Conflict, "revisão M3: só o texto vigente, o que a tela mostrou");
        (await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{Guid.CreateVersion7()}/auto-invoice", Body())).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var on = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync(Url(a.Account), Body()));
        (on.GetProperty("enabled").GetBoolean(), on.GetProperty("dailyCount").GetInt32(), on.GetProperty("terms").GetString())
            .Should().Be((true, 5, ChannelAutoInvoiceRules.Terms));
        var account = await _h.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(x => x.Id == a.Account));
        (account.AutoInvoiceBy, account.AutoInvoiceTerms).Should().Be((ownerId, ChannelAutoInvoiceRules.Terms));
        (await _h.WithDbAsync(A, db => db.Notifications.AsNoTracking()
            .AnyAsync(n => n.UserId == readyOwner && n.Type == ChannelAutoInvoiceService.AuthorizedNotification && n.Link.EndsWith(a.Account.ToString()))))
            .Should().BeTrue("os Proprietários são avisados");
        var changes = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(e => e.EntityId == a.Account.ToString()).Select(e => e.Changes).ToListAsync());
        changes.Should().Contain(c => c.Contains("AutoInvoiceTerms", StringComparison.OrdinalIgnoreCase) || c.Contains("auto_invoice_terms", StringComparison.Ordinal),
            "quem, quando e o texto ficam na auditoria");

        // Pausar e desligar: só marketplaces.edit, sem a prova do 2FA.
        var editorNoProof = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await ChannelOrderHarness.JsonAsync(await editorNoProof.PostAsync(Url(a.Account) + "/pause", null))).GetProperty("pausedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        var off = await ChannelOrderHarness.JsonAsync(await editorNoProof.PostAsync(Url(a.Account) + "/revoke", null));
        (off.GetProperty("enabled").GetBoolean(), off.GetProperty("endReason").GetString()).Should().Be((false, ChannelAutoInvoiceRules.Revoked));
        var viewer = await _h.UserAsync(A, "marketplaces.view");
        (await viewer.PostAsync(Url(a.Account) + "/pause", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- CA 12: emite sozinho dentro do teto, uma nota por pedido com duas rodadas juntas, e para no teto do dia.

    [Fact]
    public async Task Com_consentimento_emite_sozinho_uma_vez_por_pedido_e_para_no_teto_do_dia()
    {
        var a = await AccountAsync();
        var (_, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        await GrantAsync(owner, a.Account, count: 3);
        var orders = new List<ChannelOrder>();
        for (var i = 0; i < 4; i++)
        {
            orders.Add(await PaidAsync(a));
        }

        // Duas rodadas juntas (duas réplicas): a trava da conta e a reserva do pedido deixam uma nota por pedido e o teto de 3.
        await Task.WhenAll(RunAsync(), RunAsync());
        orders.Select(IssuedCount).Should().OnlyContain(c => c <= 1);
        orders.Sum(IssuedCount).Should().Be(3, "o teto diário é de 3 notas");

        var again = await RunAsync();
        orders.Sum(IssuedCount).Should().Be(3, "repetir a rodada não emite de novo nem passa do teto");
        again.CapReached.Should().BeGreaterThan(0);
        var left = orders.Single(o => IssuedCount(o) == 0);
        (await _h.MirrorAsync(A, a.Account, left.ExternalId))!.AutoInvoiceClaimedAt.Should().BeNull("o que passou do teto fica na lista para o clique");
        (await ChannelOrderHarness.JsonAsync(await owner.GetAsync(Url(a.Account)))).GetProperty("todayCount").GetInt32().Should().Be(3);

        // O ator da auditoria: "Integração {canal}, autorizada por {pessoa} em {data}".
        var issued = orders.First(o => IssuedCount(o) == 1);
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().AnyAsync(e => e.EntityId == issued.Id.ToString() && e.Origin != null
            && e.Origin.StartsWith("Integração Canal de teste de pedidos, autorizada por ")))).Should().BeTrue();
    }

    // ---- CA 12 e regras: para na pausa (da conta e geral), não emite pedido cancelado no canal nem o que a prévia recusa; falhas seguidas pausam e avisam.

    [Fact]
    public async Task Para_na_pausa_nao_emite_cancelado_nem_recusado_e_falhas_seguidas_pausam()
    {
        var a = await AccountAsync();
        var (ownerId, owner) = await _h.OwnerAsync(A, recentTwoFactor: true);
        await GrantAsync(owner, a.Account, failures: 2);

        // Pausa da conta: nada sai; autorizar de novo retoma.
        (await owner.PostAsync(Url(a.Account) + "/pause", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var first = await PaidAsync(a);
        await RunAsync();
        IssuedCount(first).Should().Be(0, "conta pausada");
        await GrantAsync(owner, a.Account, failures: 2);
        await RunAsync();
        IssuedCount(first).Should().Be(1, "retomada");

        // Pausa geral: vale para todas as contas, na hora; retomar pede 2FA e fiscal.approve.
        (await owner.PostAsync("/api/v1/marketplaces/auto-invoice/pause", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        try
        {
            var second = await PaidAsync(a);
            await RunAsync();
            IssuedCount(second).Should().Be(0, "pausa geral");
            var (_, noProof) = await _h.OwnerAsync(A);
            (await noProof.PostAsync("/api/v1/marketplaces/auto-invoice/resume", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            (await owner.PostAsync("/api/v1/marketplaces/auto-invoice/resume", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Pedido cancelado no canal (alerta aberto, situação ainda paga): a recusa da MKT-00p1 segura a nota.
        var cancelled = await PaidAsync(a);
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelOrders.Include(o => o.Pendings).SingleAsync(o => o.Id == cancelled.Id);
            row.OpenPending(ChannelOrderPendingKinds.CancelledInChannel, "O comprador cancelou no canal.", null, _h.Clock.GetUtcNow());
            await db.SaveChangesAsync();
            return 0;
        });

        // A prévia recusa (DIFAL): não sai, fica na lista com o motivo e não conta como falha; liberado, sai na rodada seguinte.
        var difal = await PaidAsync(a);
        Fiscal.Refuse[difal.SalesOrderId!.Value] = "A nota com DIFAL ainda não é suportada pelo Emissor Fiscal.";
        await RunAsync();
        IssuedCount(cancelled).Should().Be(0, "pedido cancelado no canal nunca é emitido");
        IssuedCount(difal).Should().Be(0);
        var refused = (await _h.MirrorAsync(A, a.Account, difal.ExternalId))!;
        (refused.AutoInvoiceResult, refused.AutoInvoiceClaimedAt).Should().Be(("Refused", (DateTimeOffset?)null));
        Fiscal.Refuse.TryRemove(difal.SalesOrderId!.Value, out _);
        _h.Clock.Advance(TimeSpan.FromMinutes(31));
        await RunAsync();
        IssuedCount(difal).Should().Be(1);
        IssuedCount(cancelled).Should().Be(0);

        // Duas rejeições seguidas pausam a conta e avisam quem autorizou; o terceiro pedido espera.
        var bad1 = await PaidAsync(a);
        var bad2 = await PaidAsync(a);
        var waiting = await PaidAsync(a);
        Fiscal.Reject[bad1.SalesOrderId!.Value] = true;
        Fiscal.Reject[bad2.SalesOrderId!.Value] = true;
        var orderIds = new[] { bad1, bad2, waiting };
        var run = await RunAsync();
        run.Paused.Should().Be(1);
        var account = await _h.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(x => x.Id == a.Account));
        (account.AutoInvoicePausedAt is not null, account.AutoInvoicePausedBy, account.AutoInvoice).Should().Be((true, (Guid?)null, true));
        orderIds.Sum(IssuedCount).Should().Be(2, "as duas rejeitadas foram tentadas e a terceira esperou a pausa");
        IssuedCount(waiting).Should().Be(0);
        (await _h.WithDbAsync(A, db => db.Notifications.AsNoTracking().AnyAsync(n => n.UserId == ownerId && n.Type == ChannelAutoInvoiceRunner.PausedNotification)))
            .Should().BeTrue("quem autorizou é avisado");
    }
}
