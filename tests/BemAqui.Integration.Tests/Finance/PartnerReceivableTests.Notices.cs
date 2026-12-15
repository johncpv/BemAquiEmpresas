using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-10: avisos <c>receivable.*</c> do título do aplicativo (emitido, pago, vencido e cancelado), só para o aplicativo dono e pelo outbox, e a releitura por
/// <c>GET /api/v1/integration/events</c>. A inscrição de avisos é gravada direto (o envio HTTP não roda: os jobs ficam capturados).
/// </summary>
public partial class PartnerReceivableTests
{
    private const string Events = "/api/v1/integration/events";

    private static readonly string[] NoticeFields = ["id", "external_id", "number", "status", "amount", "due_date", "paid_on", "party_id"];

    private sealed record NoticeApp(HttpClient Client, string ClientId, Guid ConnectionId, Guid SubscriptionId);

    private sealed record NoticeRow(Guid Id, string Type, string? Data, List<Guid> Subscriptions);

    /// <summary>Aplicativo com os quatro avisos de título no cadastro e uma inscrição ativa no endereço dele.</summary>
    private async Task<NoticeApp> NoticeAppAsync(params string[] scopes)
    {
        var clientId = NewId("avs");
        var url = "https://" + clientId + ".test/avisos";
        var (client, _, connection) = await ConnectAppAsync(clientId, scopes, [.. PartnerReceivableNoticeTypes.All], url);
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var subscription = OutboundSubscription.Create(connection, clientId, url, PartnerReceivableNoticeTypes.All, "cifra", DateTimeOffset.UtcNow);
        db.OutboundSubscriptions.Add(subscription);
        await db.SaveChangesAsync();
        return new NoticeApp(client, clientId, connection, subscription.Id);
    }

    private Task<List<NoticeRow>> NoticesAsync(Guid receivableId) => QueryAsync(db => db.OutboundEvents.AsNoTracking()
        .Where(e => e.ResourceId == receivableId).OrderBy(e => e.CreatedAt).ThenBy(e => e.Id)
        .Select(e => new NoticeRow(e.Id, e.Type, e.Data, db.OutboundDeliveries.Where(d => d.EventId == e.Id).Select(d => d.SubscriptionId).ToList()))
        .ToListAsync());

    private static JsonElement DataOf(NoticeRow row) => JsonDocument.Parse(row.Data!).RootElement.Clone();

    private async Task SetDueDateAsync(Guid receivableId, DateOnly due)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        (await db.Receivables.SingleAsync(r => r.Id == receivableId)).DueDate = due;
        await db.SaveChangesAsync();
    }

    private async Task RunOverdueAsync()
    {
        await using var scope = await ScopeAsync();
        await scope.ServiceProvider.GetRequiredService<PartnerReceivableOverdueNotices>().RunAsync();
    }

    private static async Task<uint> VersionAsync(HttpClient person, Guid receivableId) =>
        (await BodyAsync(await person.GetAsync($"/api/v1/finance/receivables/{receivableId}"), HttpStatusCode.OK)).GetProperty("version").GetUInt32();

    private static async Task<Guid> BankAsync(HttpClient person) =>
        (await BodyAsync(await person.PostAsJsonAsync("/api/v1/finance/bank-accounts", new
        {
            name = "Banco " + Guid.NewGuid().ToString("N")[..6], kind = "Bank", bankCode = "077", agency = "1234-5", account = "12345678-9", openingBalance = (decimal?)null,
            openingDate = (string?)null, isDefault = false,
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    /// <summary>Lê todas as páginas da releitura a partir de <paramref name="since"/>, com <paramref name="limit"/> por página.</summary>
    private static async Task<(List<JsonElement> Items, string? Cursor)> ReadAllAsync(HttpClient app, string? since = null, int limit = 2)
    {
        var items = new List<JsonElement>();
        var cursor = since;
        for (var round = 0; round < 500; round++)
        {
            var page = await BodyAsync(await app.GetAsync(Events + "?limit=" + limit + (cursor is null ? string.Empty : "&since=" + Uri.EscapeDataString(cursor))), HttpStatusCode.OK);
            items.AddRange(page.GetProperty("items").EnumerateArray());
            cursor = page.GetProperty("nextCursor").GetString();
            if (!page.GetProperty("hasMore").GetBoolean())
            {
                return (items, cursor);
            }
        }

        throw new InvalidOperationException("A releitura não terminou.");
    }

    /// <summary>
    /// CA 1, 3, 4, 7, 8 e 9: emitido na criação (cobrança do aplicativo), cancelado pelo aplicativo e no ERP, nada para o título que não é de aplicativo, corpo mínimo,
    /// só para a inscrição do dono; releitura em ordem, paginada e com cursor, sem os avisos de outro aplicativo, inclusive o aviso parado.
    /// </summary>
    [Fact]
    public async Task Avisos_de_titulo_saem_so_para_o_aplicativo_dono_e_sao_relidos_por_events()
    {
        var a = await NoticeAppAsync();
        var b = await NoticeAppAsync();
        var (party, contract) = await PartyAndContractAsync(a.Client);
        var first = NewId("fat");
        var second = NewId("fat");
        var third = NewId("fat");
        foreach (var id in new[] { first, second, third })
        {
            (await SendAsync(a.Client, HttpMethod.Put, Base + id, Title(party, contract, 150m))).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        (await SendAsync(a.Client, HttpMethod.Put, Base + first, Title(party, contract, 150m))).StatusCode.Should().Be(HttpStatusCode.OK, "reenvio igual");
        await DrainAsync();

        // CA 1 e 3: o título criado com cobrança do aplicativo é a cobrança emitida; o reenvio igual não avisa de novo. Só a inscrição do dono recebe.
        var r1 = await ReceivableAsync(first);
        var issued = (await NoticesAsync(r1.Id)).Should().ContainSingle().Subject;
        issued.Type.Should().Be(PartnerReceivableNoticeTypes.Issued);
        issued.Subscriptions.Should().Equal([a.SubscriptionId], "o aviso de título vai só para o aplicativo que o enviou");
        var data = DataOf(issued);
        data.EnumerateObject().Select(p => p.Name).Should().Equal(NoticeFields, "CA 3: só ids, código, número, situação, valor e datas");
        (data.GetProperty("id").GetGuid(), data.GetProperty("external_id").GetString(), data.GetProperty("number").GetString(), data.GetProperty("status").GetString())
            .Should().Be((r1.Id, first, r1.Number, "open"));
        (data.GetProperty("amount").GetDecimal(), data.GetProperty("due_date").GetString(), data.GetProperty("party_id").GetGuid()).Should().Be((150m, Iso(r1.DueDate!.Value), r1.PartyId));
        data.GetProperty("paid_on").ValueKind.Should().Be(JsonValueKind.Null);
        issued.Data.Should().NotContainAny("Pagadora", "Ltda", "saas", "document");

        // CA 1: cancelado pelo aplicativo e no ERP, por uma pessoa.
        (await SendAsync(a.Client, HttpMethod.Post, Base + second + "/cancel", new { reason = "Fatura emitida em duplicidade" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var person = await PersonAsync();
        var r3 = await ReceivableAsync(third);
        var cancel = await person.PostAsJsonAsync($"/api/v1/finance/receivables/{r3.Id}/cancel", new { reason = "Cobrança indevida", version = await VersionAsync(person, r3.Id) });
        cancel.StatusCode.Should().Be(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        await DrainAsync();
        var r2 = await ReceivableAsync(second);
        foreach (var receivable in new[] { r2, r3 })
        {
            var rows = await NoticesAsync(receivable.Id);
            rows.Select(r => r.Type).Should().Equal(PartnerReceivableNoticeTypes.Issued, PartnerReceivableNoticeTypes.Cancelled);
            DataOf(rows[^1]).GetProperty("status").GetString().Should().Be("cancelled");
        }

        // CA 4: título que não é de aplicativo não gera aviso.
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var manual = new Receivable { Number = "CR-MANUAL", PartyId = Guid.NewGuid(), Description = "Manual", Amount = 10m, DueDate = Today, Status = ReceivableStatus.Open };
            await scope.ServiceProvider.GetRequiredService<PartnerReceivableNotices>().RaiseAsync(manual, PartnerReceivableNoticeTypes.Issued);
            db.ChangeTracker.Entries<OutboxMessage>().Should().BeEmpty();
        }

        // CA 7: releitura em ordem de gravação, paginada (2 por página), com o cursor seguinte; o corpo é o envelope do aviso, com a conexão de quem leu.
        var expected = new List<NoticeRow>();
        foreach (var receivable in new[] { r1, r2, r3 })
        {
            expected.AddRange(await NoticesAsync(receivable.Id));
        }

        var (items, cursor) = await ReadAllAsync(a.Client);
        var mine = items.Where(i => expected.Any(e => e.Id == i.GetProperty("id").GetGuid())).ToList();
        mine.Select(i => i.GetProperty("id").GetGuid()).Should().BeEquivalentTo(expected.Select(e => e.Id));
        items.Select(i => i.GetProperty("id").GetGuid()).Should().OnlyHaveUniqueItems();
        var one = mine.First(i => i.GetProperty("id").GetGuid() == issued.Id);
        one.EnumerateObject().Select(p => p.Name).Should().StartWith(["id", "type", "contract", "occurred_at", "tenant", "connection_id", "data", "resource"]);
        (one.GetProperty("type").GetString(), one.GetProperty("connection_id").GetGuid(), one.GetProperty("resource").GetString())
            .Should().Be((PartnerReceivableNoticeTypes.Issued, a.ConnectionId, "/api/v1/integration/receivables/" + first));
        one.GetProperty("data").GetRawText().Should().Be(issued.Data, "o mesmo data do aviso entregue (CA 8)");

        // Lido até o fim: o mesmo cursor devolve página vazia e o próprio cursor.
        var end = await BodyAsync(await a.Client.GetAsync(Events + "?since=" + Uri.EscapeDataString(cursor!)), HttpStatusCode.OK);
        (end.GetProperty("items").GetArrayLength(), end.GetProperty("nextCursor").GetString(), end.GetProperty("hasMore").GetBoolean()).Should().Be((0, cursor, false));
        Code(await BodyAsync(await a.Client.GetAsync(Events + "?since=qualquer-coisa"), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        Code(await BodyAsync(await a.Client.GetAsync(Events + "?limit=501"), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");

        // CA 8: aviso de outro aplicativo nunca aparece.
        var (others, _) = await ReadAllAsync(b.Client, limit: 500);
        others.Select(i => i.GetProperty("id").GetGuid()).Should().NotIntersectWith(expected.Select(e => e.Id));

        // CA 9: o aviso que parou depois de todas as tentativas continua relível.
        await QueryAsync(db => db.OutboundDeliveries.Where(d => d.EventId == issued.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, OutboundDeliveryStatus.DeadLettered).SetProperty(d => d.Attempts, OutboundRetryPolicy.MaxAttempts)));
        (await ReadAllAsync(a.Client, limit: 500)).Items.Select(i => i.GetProperty("id").GetGuid()).Should().Contain(issued.Id);
    }

    /// <summary>
    /// CA 1, 2 e 6: vencido sai uma vez por título (duas rodadas da rotina, um aviso); quitado avisa settled com a data; o estorno avisa issued de novo com a situação
    /// aberta e abre outro ciclo do vencido; vencimento novo também.
    /// </summary>
    [Fact]
    public async Task Vencido_sai_uma_vez_por_ciclo_e_a_baixa_estornada_avisa_issued_de_novo()
    {
        var a = await NoticeAppAsync();
        var (party, contract) = await PartyAndContractAsync(a.Client);
        var id = NewId("fat");
        (await SendAsync(a.Client, HttpMethod.Put, Base + id, Title(party, contract, 1000m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var receivable = await ReceivableAsync(id);
        await SetDueDateAsync(receivable.Id, Today.AddDays(-3));
        await DrainAsync(); // publica o issued antes: na mesma rodada do outbox a ordem de created_at entre os dois não é garantida

        await RunOverdueAsync();
        await RunOverdueAsync();
        await DrainAsync();
        var rows = await NoticesAsync(receivable.Id);
        rows.Select(r => r.Type).Should().Equal(PartnerReceivableNoticeTypes.Issued, PartnerReceivableNoticeTypes.Overdue);
        DataOf(rows[1]).GetProperty("status").GetString().Should().Be("open");
        (await QueryAsync(db => db.PartnerReceivableOverdueNotices.AsNoTracking().Where(n => n.ReceivableId == receivable.Id).Select(n => n.Cycle).ToListAsync())).Should().Equal(0);

        // Baixa manual que quita: settled com a data do pagamento; quitado não vence mais.
        var person = await PersonAsync();
        var bank = await BankAsync(person);
        var settled = await person.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements", new
        {
            bankAccountId = bank, date = Iso(Today), principal = 1000m, interest = 0m, fine = 0m, discount = 0m, backdateReason = (string?)null,
            version = await VersionAsync(person, receivable.Id),
        });
        settled.StatusCode.Should().Be(HttpStatusCode.OK, await settled.Content.ReadAsStringAsync());
        await DrainAsync();
        await RunOverdueAsync();
        await DrainAsync();
        rows = await NoticesAsync(receivable.Id);
        rows.Select(r => r.Type).Should().Equal(PartnerReceivableNoticeTypes.Issued, PartnerReceivableNoticeTypes.Overdue, PartnerReceivableNoticeTypes.Settled);
        (DataOf(rows[^1]).GetProperty("status").GetString(), DataOf(rows[^1]).GetProperty("paid_on").GetString()).Should().Be(("paid", Iso(Today)));

        // CA 6: estorno avisa issued de novo, aberto; e o vencido sai outra vez (novo ciclo), uma vez só.
        var settlement = (await BodyAsync(await person.GetAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements"), HttpStatusCode.OK))[0].GetProperty("id").GetGuid();
        var reversed = await person.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements/{settlement}/reverse",
            new { reason = "Cheque devolvido", version = await VersionAsync(person, receivable.Id) });
        reversed.StatusCode.Should().Be(HttpStatusCode.OK, await reversed.Content.ReadAsStringAsync());
        await DrainAsync();
        await RunOverdueAsync();
        await RunOverdueAsync();
        await DrainAsync();
        rows = await NoticesAsync(receivable.Id);
        rows.Select(r => r.Type).Should().Equal(PartnerReceivableNoticeTypes.Issued, PartnerReceivableNoticeTypes.Overdue, PartnerReceivableNoticeTypes.Settled,
            PartnerReceivableNoticeTypes.Issued, PartnerReceivableNoticeTypes.Overdue);
        (DataOf(rows[3]).GetProperty("status").GetString(), DataOf(rows[3]).GetProperty("paid_on").ValueKind).Should().Be(("open", JsonValueKind.Null));

        // Vencimento novo (ainda no passado): outro aviso.
        await SetDueDateAsync(receivable.Id, Today.AddDays(-1));
        await RunOverdueAsync();
        await DrainAsync();
        (await NoticesAsync(receivable.Id)).Count(r => r.Type == PartnerReceivableNoticeTypes.Overdue).Should().Be(3);
        (await QueryAsync(db => db.PartnerReceivableOverdueNotices.AsNoTracking().Where(n => n.ReceivableId == receivable.Id).OrderBy(n => n.CreatedAt).Select(n => n.Cycle).ToListAsync()))
            .Should().Equal(0, 1, 1);
    }

    /// <summary>CA 1 (INT-08b + INT-10): o título criado já liquidado pela API avisa issued e settled, nessa ordem, com a cobrança do aplicativo e com a do ERP.</summary>
    [Theory]
    [InlineData("none")]
    [InlineData("erp")]
    public async Task Titulo_criado_ja_liquidado_avisa_issued_e_settled(string collection)
    {
        var a = await NoticeAppAsync();
        var (party, contract) = await PartyAndContractAsync(a.Client);
        await AccountKeyAsync(a.ClientId, await PersonAsync());
        var id = NewId("fat");
        var created = await SendAsync(a.Client, HttpMethod.Put, Base + id, Title(party, contract, 1000m, collection: collection, settlement: Paid()));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        await DrainAsync();

        var receivable = await ReceivableAsync(id);
        var rows = await NoticesAsync(receivable.Id);
        rows.Select(r => r.Type).Should().Equal(PartnerReceivableNoticeTypes.Issued, PartnerReceivableNoticeTypes.Settled);
        rows.Should().AllSatisfy(r => r.Subscriptions.Should().Equal([a.SubscriptionId]));
        (DataOf(rows[1]).GetProperty("status").GetString(), DataOf(rows[1]).GetProperty("paid_on").GetString()).Should().Be(("paid", Iso(Today)));
    }

    /// <summary>Estorno de baixa parcial: o título já estava aberto para o aplicativo, então não avisa issued de novo nem abre outro ciclo do vencido.</summary>
    [Fact]
    public async Task Estorno_de_baixa_parcial_nao_avisa_issued_nem_abre_ciclo_do_vencido()
    {
        var a = await NoticeAppAsync();
        var (party, contract) = await PartyAndContractAsync(a.Client);
        var id = NewId("fat");
        (await SendAsync(a.Client, HttpMethod.Put, Base + id, Title(party, contract, 1000m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var receivable = await ReceivableAsync(id);
        await SetDueDateAsync(receivable.Id, Today.AddDays(-3));
        await RunOverdueAsync();

        var person = await PersonAsync();
        var bank = await BankAsync(person);
        var partial = await person.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements", new
        {
            bankAccountId = bank, date = Iso(Today), principal = 400m, interest = 0m, fine = 0m, discount = 0m, backdateReason = (string?)null,
            version = await VersionAsync(person, receivable.Id),
        });
        partial.StatusCode.Should().Be(HttpStatusCode.OK, await partial.Content.ReadAsStringAsync());
        var settlement = (await BodyAsync(await person.GetAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements"), HttpStatusCode.OK))[0].GetProperty("id").GetGuid();
        var reversed = await person.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements/{settlement}/reverse",
            new { reason = "Lançada na conta errada", version = await VersionAsync(person, receivable.Id) });
        reversed.StatusCode.Should().Be(HttpStatusCode.OK, await reversed.Content.ReadAsStringAsync());
        await RunOverdueAsync();
        await DrainAsync();

        (await NoticesAsync(receivable.Id)).Select(r => r.Type).Should().Equal(PartnerReceivableNoticeTypes.Issued, PartnerReceivableNoticeTypes.Overdue);
        (await QueryAsync(db => db.PartnerReceivableOverdueNotices.AsNoTracking().Where(n => n.ReceivableId == receivable.Id).Select(n => n.Cycle).ToListAsync()))
            .Should().Equal(0);
    }

    /// <summary>CA 5 e 8: conexão sem <c>finance.view</c> (cria título, mas não vê cobranças): a entrega fica <c>Skipped</c> com o motivo e a releitura não traz o aviso.</summary>
    [Fact]
    public async Task Conexao_sem_finance_view_pula_a_entrega_e_nao_rele_o_aviso()
    {
        var a = await NoticeAppAsync([.. AllScopes.Where(s => s != "finance.view")]);
        var (party, contract) = await PartyAndContractAsync(a.Client);
        var id = NewId("fat");
        (await SendAsync(a.Client, HttpMethod.Put, Base + id, Title(party, contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        await DrainAsync();
        var receivable = await ReceivableAsync(id);
        var issued = (await NoticesAsync(receivable.Id)).Should().ContainSingle().Subject;
        var deliveryId = await QueryAsync(db => db.OutboundDeliveries.Where(d => d.EventId == issued.Id).Select(d => d.Id).SingleAsync());

        await ActivatorUtilities.CreateInstance<OutboundWebhookDeliveryJob>(Factory.Services).ExecuteAsync(tenancy.TenantA.Id, new OutboundDeliveryJobArgs(deliveryId),
            CancellationToken.None);

        var delivery = await QueryAsync(db => db.OutboundDeliveries.AsNoTracking().SingleAsync(d => d.Id == deliveryId));
        (delivery.Status, delivery.LastError, delivery.Attempts).Should().Be((OutboundDeliveryStatus.Skipped, "Sem permissão para ver cobranças", 0));
        (await ReadAllAsync(a.Client, limit: 500)).Items.Select(i => i.GetProperty("type").GetString()).Should().NotContain(PartnerReceivableNoticeTypes.All);
    }
}
