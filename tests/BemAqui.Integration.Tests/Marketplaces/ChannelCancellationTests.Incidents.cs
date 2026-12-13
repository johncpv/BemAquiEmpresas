using System.Net;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00k1 CA 13 a 20: ocorrências do canal (reclamação, devolução, mediação, estorno). Entram ou são atualizadas pelo único (pedido, tipo, id), só com código;
/// devolução aprovada pede "Receber a devolução" sem entrada de estoque; reclamação pede a resposta no canal com "Já fiz"; nada de dinheiro nasce; o aviso não
/// traz o comprador; IDOR entre contas e empresas; a tarefa da nota só para <c>fiscal.approve</c>; dados malformados descartados com registro.
/// </summary>
public partial class ChannelCancellationTests
{
    private ChannelIncidentData Claim(string id, DateTimeOffset respondBy, string status = "Open") =>
        new(ChannelIncidentKinds.Claim, id, status, null, null, _h.Clock.GetUtcNow().AddHours(-3), status == "Closed" ? _h.Clock.GetUtcNow() : null, respondBy, "PDD_NOT_RECEIVED");

    [Fact]
    public async Task Ocorrencias_entram_so_com_codigo_pedem_a_tarefa_certa_e_nao_mexem_em_estoque_nem_dinheiro()
    {
        var p = await PaidAsync(A);
        await DrainAsync(A);
        var order = (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!;
        var onHand = await OnHandAsync(A, p.Item, p.Location);
        var receivables = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().CountAsync());
        var bank = await _h.WithDbAsync(A, db => db.BankEntries.AsNoTracking().CountAsync());
        var claimId = "R" + ChannelOrderHarness.Number();
        var returnId = "D" + ChannelOrderHarness.Number();
        var now = _h.Clock.GetUtcNow();
        p.Script.Orders[p.Id] = p.Script.Orders[p.Id] with
        {
            Incidents =
            [
                Claim(claimId, now.AddHours(2)),
                new(ChannelIncidentKinds.Return, returnId, "Open", "approved", 150m, now.AddHours(-1), ReasonCode: "O comprador escreveu: chegou quebrado!", ReturnApproved: true),
                new(ChannelIncidentKinds.Chargeback, "E" + ChannelOrderHarness.Number(), "Closed", "refunded", 300m, now.AddHours(-2), now.AddHours(-1)),
                // CA 20: malformados são descartados com registro.
                new("Hack", "X1", "Open", null, null, now),
                new(ChannelIncidentKinds.Claim, new string('9', 300), "Open", null, null, now),
                new(ChannelIncidentKinds.Return, "N1", "Open", null, -5m, now),
            ],
        };
        await _h.FetchAsync(A, p.Account, p.Id);
        await _h.FetchAsync(A, p.Account, p.Id);
        await DrainAsync(A);

        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        var incidents = await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().Where(i => i.ChannelOrderId == mirror.Id).ToListAsync());
        incidents.Should().HaveCount(3, "um por (pedido, tipo, id), sem duplicar na releitura; os malformados não entram");
        var returned = incidents.Single(i => i.ExternalId == returnId);
        (returned.TaskKind, returned.ReasonCode, returned.Amount).Should().Be((ChannelIncidentTask.ReceiveReturn, (string?)null, (decimal?)150m), "texto livre não é guardado");
        incidents.Single(i => i.ExternalId == claimId).TaskKind.Should().Be(ChannelIncidentTask.RespondInChannel);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(e => e.AccountId == p.Account && e.Kind == HealthKinds.IncidentRejected)))
            .Should().BeTrue("o descarte fica registrado");

        // CA 14 e 16: nada de estoque, título, baixa nem caixa; o pedido de venda não muda.
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand);
        (await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().CountAsync())).Should().Be(receivables);
        (await _h.WithDbAsync(A, db => db.BankEntries.AsNoTracking().CountAsync())).Should().Be(bank);
        (await _h.SalesOrderAsync(A, Key(p.Seller, p.Id)))!.Status.Should().Be(order.Status);

        // CA 18: o aviso sai sem o comprador.
        var notices = await _h.WithDbAsync(A, db => db.Notifications.AsNoTracking().Where(n => n.Link.StartsWith(ChannelOrderNeedsActionConsumer.IncidentsLink)).ToListAsync());
        notices.Should().NotBeEmpty();
        notices.Should().OnlyContain(n => !n.Title.Contains("COMPRADOR", StringComparison.OrdinalIgnoreCase));

        // CA 22: a lista e a aba do pedido.
        var (ownerId, owner) = await _h.OwnerAsync(A);
        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/incidents?accountId={p.Account}&view=open"));
        var rows = list.GetProperty("items").EnumerateArray().ToList();
        var claimRow = rows.Single(r => r.GetProperty("kind").GetString() == ChannelIncidentKinds.Claim);
        Actions(claimRow).Should().StartWith(["respond_in_channel", "done"]);
        claimRow.GetProperty("panelUrl").GetString().Should().StartWith("https://vendas.canal-teste.invalid/");
        claimRow.GetProperty("deadline").ValueKind.Should().NotBe(System.Text.Json.JsonValueKind.Null);
        var returnRow = rows.Single(r => r.GetProperty("kind").GetString() == ChannelIncidentKinds.Return);
        Actions(returnRow).Should().StartWith(["register_return", "mark_received"], "MKT-00k2: a ação principal leva à devolução de venda");
        returnRow.GetProperty("notice").GetString().Should().Contain(ChannelIncidentService.ReturnStockNotice).And.Contain(ChannelIncidentService.MoneyNotice);
        rows.Should().NotContain(r => r.GetProperty("kind").GetString() == ChannelIncidentKinds.Chargeback, "fechada e sem tarefa: está nas resolvidas");
        var resolved = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/incidents?accountId={p.Account}&view=resolved"));
        resolved.GetProperty("items").EnumerateArray().Should().Contain(r => r.GetProperty("kind").GetString() == ChannelIncidentKinds.Chargeback);

        // CA 14 e 17: "Marcar como recebida" grava quem e quando, sem entrada de estoque; a segunda vez é recusada.
        var received = await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/incidents/{returned.Id}/complete", null));
        received.GetProperty("nextStep").GetString().Should().Be("view_payouts", "a ocorrência tem valor");
        var after = await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().SingleAsync(i => i.Id == returned.Id));
        (after.TaskDoneBy, after.TaskDoneAt is not null).Should().Be(((Guid?)ownerId, true));
        (await OnHandAsync(A, p.Item, p.Location)).Should().Be(onHand, "nenhuma entrada de estoque acontece sozinha");
        (await owner.PostAsync($"/api/v1/marketplaces/incidents/{returned.Id}/complete", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // CA 15: "Já fiz" na reclamação; a releitura não reabre a tarefa feita.
        var claim = incidents.Single(i => i.ExternalId == claimId);
        await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/incidents/{claim.Id}/complete", null));
        await _h.FetchAsync(A, p.Account, p.Id);
        (await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().SingleAsync(i => i.Id == claim.Id))).TaskDoneAt.Should().NotBeNull();

        // O canal fecha a reclamação: atualizada pelo mesmo id.
        p.Script.Orders[p.Id] = p.Script.Orders[p.Id] with { Incidents = [Claim(claimId, now.AddHours(2), "Closed")] };
        await _h.FetchAsync(A, p.Account, p.Id);
        (await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().SingleAsync(i => i.Id == claim.Id))).Status.Should().Be(ChannelIncidentStatus.Closed);
        (await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().CountAsync(i => i.ChannelOrderId == mirror.Id))).Should().Be(3);
    }

    // ---- CA 19: IDOR (outra conta e outra empresa respondem 404), concluir exige marketplaces.edit, a tarefa da nota só para fiscal.approve.

    [Fact]
    public async Task Rotas_de_ocorrencias_respondem_404_para_outra_conta_e_empresa_e_a_tarefa_da_nota_e_so_do_fiscal()
    {
        var p = await PaidAsync(A);
        var now = _h.Clock.GetUtcNow();
        p.Script.Orders[p.Id] = p.Script.Orders[p.Id] with { Incidents = [Claim("R" + ChannelOrderHarness.Number(), now.AddDays(2))] };
        await _h.FetchAsync(A, p.Account, p.Id);
        var mirror = (await _h.MirrorAsync(A, p.Account, p.Id))!;
        var incident = await _h.WithDbAsync(A, db => db.ChannelOrderIncidents.AsNoTracking().SingleAsync(i => i.ChannelOrderId == mirror.Id));
        var task = await _h.WithDbAsync(A, async db =>
        {
            var tracked = await db.ChannelOrders.Include(o => o.Pendings).SingleAsync(o => o.Id == mirror.Id);
            var pending = tracked.OpenPending(ChannelOrderPendingKinds.CancelOrReturnInvoice, "Cancelado pelo comprador no canal com a nota autorizada.", null, now)!;
            await db.SaveChangesAsync();
            return pending.Id;
        });
        var (other, _, _) = await _h.AccountAsync(A);

        // Outra empresa (com o módulo liberado, para o 404 ser o do isolamento e não o 403 do módulo): os mesmos ids respondem 404.
        await _h.ReadyAsync(B);
        var (_, ownerB) = await _h.OwnerAsync(B);
        (await ownerB.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/incidents")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsync($"/api/v1/marketplaces/incidents/{incident.Id}/complete", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsync($"/api/v1/marketplaces/incidents/tasks/{task}/complete", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ChannelOrderHarness.JsonAsync(await ownerB.GetAsync($"/api/v1/marketplaces/incidents?channelOrderId={mirror.Id}"))).GetProperty("total").GetInt32().Should().Be(0);

        // Outra conta da mesma empresa: 404 igual ao inexistente.
        var (_, owner) = await _h.OwnerAsync(A);
        (await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/incidents?accountId={other}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsync($"/api/v1/marketplaces/incidents/{incident.Id}/complete?accountId={other}", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsync($"/api/v1/marketplaces/incidents/tasks/{task}/complete?accountId={other}", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsync($"/api/v1/marketplaces/incidents/{Guid.CreateVersion7()}/complete", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Só ver: concluir é 403.
        var viewer = await _h.UserAsync(A, "marketplaces.view");
        (await viewer.PostAsync($"/api/v1/marketplaces/incidents/{incident.Id}/complete", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Sem fiscal.approve: a tarefa da nota aparece só como aviso, sem ações, e não pode ser concluída; na Minha pauta, nada.
        var editor = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        var masked = (await ChannelOrderHarness.JsonAsync(await editor.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/incidents"))).GetProperty("items").EnumerateArray()
            .Single(r => r.GetProperty("kind").GetString() == ChannelOrderPendingKinds.CancelOrReturnInvoice);
        (masked.GetProperty("restricted").GetBoolean(), masked.GetProperty("notice").GetString()).Should().Be((true, ChannelIncidentService.RestrictedNotice));
        Actions(masked).Should().BeEmpty();
        masked.GetProperty("deadlineText").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await editor.PostAsync($"/api/v1/marketplaces/incidents/tasks/{task}/complete", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var pendings = await ChannelOrderHarness.JsonAsync(await editor.GetAsync($"/api/v1/marketplaces/pendings?channelOrderId={mirror.Id}"));
        var pendingRow = pendings.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("kind").GetString() == ChannelOrderPendingKinds.CancelOrReturnInvoice);
        (pendingRow.GetProperty("effect").GetString()!, Actions(pendingRow).Count).Should().Be((ChannelIncidentService.RestrictedNotice + ".", 0));
        var agenda = await ChannelOrderHarness.JsonAsync(await editor.GetAsync("/api/v1/me/agenda"));
        agenda.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("category").GetString() == MarketplacesAgendaSource.InvoiceTasks);

        // Com fiscal.approve: vê e conclui.
        var fiscal = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit,fiscal.approve");
        var full = (await ChannelOrderHarness.JsonAsync(await fiscal.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/incidents"))).GetProperty("items").EnumerateArray()
            .Single(r => r.GetProperty("kind").GetString() == ChannelOrderPendingKinds.CancelOrReturnInvoice);
        full.GetProperty("restricted").GetBoolean().Should().BeFalse();
        Actions(full).Should().Contain("mark_resolved");
        (await fiscal.PostAsync($"/api/v1/marketplaces/incidents/tasks/{task}/complete", null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
