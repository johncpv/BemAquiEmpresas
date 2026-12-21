using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Pos.Application;
using BemAqui.Pos.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BemAqui.Integration.Tests.Pos;

/// <summary>
/// PDV-18 (ADR 0065): o turno abandonado. O caixa ficou com um turno aberto por um operador que foi embora (ou o aparelho foi trocado): o supervisor
/// encerra no aparelho com o PIN, a contagem e o motivo, ou quem aprova vendas encerra na retaguarda. A quebra, o recolhimento e o aviso seguem o
/// fechamento normal; quem abriu não encerra por esse caminho; a aprovação vale para aquele turno e para um evento só.
/// </summary>
public partial class PosTests
{
    private static object EndedBySupervisor(Till till, Guid session, DateTimeOffset at, Guid supervisor, Guid? approvalId, long cashCents, long keptCents) =>
        new
        {
            type = PosEventIngestion.EndedBySupervisorType, sessionId = session, operatorId = till.OperatorId, authorizedBy = supervisor, approvalId, reason = "Operador foi embora sem fechar",
            countId = Guid.CreateVersion7(), depositMovementId = Guid.CreateVersion7(), keptCents, at,
            lines = new[] { new { methodId = (Guid?)till.CashId, countedCents = cashCents, denominations = (object?)null } },
        };

    [Fact]
    public async Task Turno_abandonado_o_supervisor_encerra_no_aparelho_novo_e_o_proximo_operador_abre_o_caixa()
    {
        // O operador que abriu também tem pos.cancel_sale: nem assim encerra o próprio turno como supervisor.
        var (owner, old) = await TillAsync(extraActions: "pos.cancel_sale");
        using var oldDevice = old.Device;
        var supervisor = await CreateOperationUserAsync(owner, await CashierGroupAsync("pos.cancel_sale"), old.Store, "Sara Supervisora");
        var next = await CreateOperationUserAsync(owner, await CashierGroupAsync("pos.cancel_sale"), old.Store, "Nina Nova");

        // O turno do aparelho antigo: aberto com R$ 100,00 e uma venda em dinheiro.
        var start = DateTimeOffset.UtcNow.AddMinutes(-1);
        var first = Guid.CreateVersion7();
        var (_, sale) = SaleOf(old, first, start.AddSeconds(20));
        var total = old.PriceCents * 2;
        var opening = Seal(old, PosEventIngestion.CashKind, OpenCash(old, first, start), start);
        var oldSale = Seal(old, PosEventIngestion.SaleKind, sale, start.AddSeconds(20));
        var sent = Outcomes(await OkAsync(await PostEventsAsync(oldDevice, new { events = new[] { opening, oldSale } })));
        var heldOld = await WithDbAsync(db => db.SyncDivergences.AsNoTracking().Where(d => d.RegisterId == old.Register).Select(d => d.Seq + ":" + d.Summary).ToListAsync());
        (sent[IdOf(opening)], sent[IdOf(oldSale)]).Should().Be(("Accepted", "Accepted"), string.Join(" | ", heldOld));

        // O aparelho é trocado (época nova): o aperto de mão diz que o caixa tem um turno aberto, de quem e desde quando.
        using var device = new Device();
        await OkAsync(await RegisterDeviceAsync(owner, device, old.Store, old.Register, replace: true, name: "Caixa novo"), HttpStatusCode.Created);
        var handshake = await OkAsync(await HandshakeAsync(device));
        var open = handshake.GetProperty("openCashSession");
        (open.GetProperty("id").GetGuid(), open.GetProperty("operatorId").GetGuid(), open.GetProperty("operatorName").GetString(), open.GetProperty("deviceEpoch").GetInt32())
            .Should().Be((first, old.OperatorId, "Caio Sync", old.Epoch));
        var till = new Till(device, old.Store, old.Register, handshake.GetProperty("salePrefix").GetString()!, handshake.GetProperty("epoch").GetInt32(),
            handshake.GetProperty("deviceId").GetGuid(), next, old.ProductId, old.PriceCents, old.PriceVersion, old.CashId);
        till.Epoch.Should().BeGreaterThan(old.Epoch);

        await OkAsync(await PinLoginAsync(device, supervisor, InitialPin, OwnPin));
        await OkAsync(await PinLoginAsync(device, next, InitialPin, OwnPin));
        var op = Operator(await PinTokenAsync(device, next, OwnPin), device);

        // Quem abriu não encerra o próprio turno; e a aprovação pede os valores zerados.
        var own = await op.PostAsJsonAsync(ApprovalsPath, ApprovalBody("CloseShift", old.OperatorId, OwnPin, first, 0m, 0m));
        own.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(own)).Should().Be("own_cash_session");
        (await op.PostAsJsonAsync(ApprovalsPath, ApprovalBody("CloseShift", supervisor, OwnPin, first, 20m, 30m))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        // Nem pede o encerramento do próprio turno a um supervisor.
        var ownOp = Operator(await PinTokenAsync(device, old.OperatorId, OwnPin), device);
        Code(await JsonAsync(await ownOp.PostAsJsonAsync(ApprovalsPath, ApprovalBody("CloseShift", supervisor, OwnPin, first, 0m, 0m)))).Should().Be("own_cash_session");
        op = Operator(await PinTokenAsync(device, next, OwnPin), device);

        // Sem aprovação, ou com a aprovação de outra ação (cancelar venda) para o mesmo id, o encerramento não entra.
        var cancel = (await OkAsync(await op.PostAsJsonAsync(ApprovalsPath, ApprovalBody("CancelSale", supervisor, OwnPin, first, 20m, 0m)))).GetProperty("approvalId").GetGuid();
        var now = DateTimeOffset.UtcNow;
        var counted = 10000 + total + 200; // sobra de R$ 2,00: dentro da tolerância
        var bare = Seal(till, PosEventIngestion.CashKind, EndedBySupervisor(till, first, now, supervisor, null, counted, 10000), now);
        var wrongAction = Seal(till, PosEventIngestion.CashKind, EndedBySupervisor(till, first, now, supervisor, cancel, counted, 10000), now);
        var refused = Outcomes(await OkAsync(await PostEventsAsync(device, new { events = new[] { bare, wrongAction } })));
        (refused[IdOf(bare)], refused[IdOf(wrongAction)]).Should().Be(("Quarantined", "Quarantined"));
        (await DivergencesAsync(IdOf(wrongAction))).Single().Summary.Should().Contain("Encerramento de turno recusado");
        (await WithDbAsync(db => db.CashSessions.AsNoTracking().SingleAsync(s => s.Id == first))).Status.Should().Be(CashSessionStatus.Open);

        // Com o PIN do supervisor para ESTE turno: encerra, recolhe ao Cofre, avisa o Proprietário e o próximo operador abre.
        // A aprovação leva o total contado e o fundo que fica: contagem diferente da que o supervisor confirmou não entra.
        var approvalId = (await OkAsync(await op.PostAsJsonAsync(ApprovalsPath, ApprovalBody("CloseShift", supervisor, OwnPin, first, counted / 100m, 100m)))).GetProperty("approvalId").GetGuid();
        now = DateTimeOffset.UtcNow;
        var forged = Seal(till, PosEventIngestion.CashKind, EndedBySupervisor(till, first, now, supervisor, approvalId, counted - 5000, 10000), now);
        Outcomes(await OkAsync(await PostEventsAsync(device, new { events = new[] { forged } })))[IdOf(forged)].Should().Be("Quarantined");
        // E o encerramento não se libera da quarentena.
        var forgedDivergence = (await DivergencesAsync(IdOf(forged))).Single();
        var release = await owner.PostAsJsonAsync($"/api/v1/pos/divergences/{forgedDivergence.Id}/resolve", new { resolution = "ReleaseQuarantine", reason = "Liberar mesmo assim", version = forgedDivergence.Version });
        release.IsSuccessStatusCode.Should().BeFalse();
        (await WithDbAsync(db => db.CashSessions.AsNoTracking().SingleAsync(s => s.Id == first))).Status.Should().Be(CashSessionStatus.Open);
        var end = Seal(till, PosEventIngestion.CashKind, EndedBySupervisor(till, first, now, supervisor, approvalId, counted, 10000), now);
        var second = Guid.CreateVersion7();
        var reopen = Seal(till, PosEventIngestion.CashKind, OpenCash(till, second, now.AddSeconds(1)), now.AddSeconds(1));
        var result = await OkAsync(await PostEventsAsync(device, new { events = new[] { end, reopen } }));
        var held = await WithDbAsync(db => db.SyncDivergences.AsNoTracking().Where(d => d.RegisterId == till.Register).Select(d => d.Seq + ":" + d.Summary).ToListAsync());
        (Outcomes(result)[IdOf(end)], Outcomes(result)[IdOf(reopen)]).Should().Be(("Accepted", "Accepted"), string.Join(" | ", held));

        var closed = await WithDbAsync(db => db.CashSessions.AsNoTracking().SingleAsync(s => s.Id == first));
        (closed.Status, closed.EndedBy, closed.EndReason, closed.DepositAmount).Should().Be((CashSessionStatus.PendingReview, (Guid?)supervisor, "Cliente desistiu", (total + 200) / 100m),
            "vai para a conferência de outra pessoa, com quem encerrou e o motivo que o supervisor aprovou");
        closed.ReviewReasons.Should().HaveFlag(CashReviewReasons.EndedByOther);
        var count = await WithDbAsync(db => db.CashCounts.AsNoTracking().SingleAsync(c => c.SessionId == first));
        (count.Expected, count.Difference).Should().Be(((10000 + total) / 100m, 2m), "o esperado é do servidor");
        (await WithDbAsync(db => db.CashMovements.AsNoTracking().CountAsync(m => m.SessionId == first && m.Kind == CashMovementKind.Deposit))).Should().Be(1);
        (await OutboxAsync("CashSessionClosed")).Count(p => p.Contains(first.ToString(), StringComparison.Ordinal)).Should().Be(0, "os lançamentos saem quando a conferência aprova");
        (await WithDbAsync(db => db.SupervisorApprovals.AsNoTracking().SingleAsync(a => a.Id == approvalId))).UsedByEventId.Should().Be(IdOf(end));
        (await WithDbAsync(db => db.Notifications.AnyAsync(n => n.Type == CashClosingService.EndedNotificationType))).Should().BeTrue("o Proprietário é avisado");
        (await WithDbAsync(db => db.CashSessions.AsNoTracking().SingleAsync(s => s.Id == second))).Status.Should().Be(CashSessionStatus.Open);
        (await OkAsync(await HandshakeAsync(device))).GetProperty("openCashSession").GetProperty("id").GetGuid().Should().Be(second);

        // A retaguarda mostra quem encerrou e por quê; a aprovação aparece em Aprovações.
        var detail = await OkAsync(await owner.GetAsync($"/api/v1/pos/cash-sessions/{first}"));
        (detail.GetProperty("endedByName").GetString(), detail.GetProperty("endReason").GetString(), detail.GetProperty("canEnd").GetBoolean())
            .Should().Be(("Sara Supervisora", "Cliente desistiu", false));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var report = await OkAsync(await owner.GetAsync($"{ApprovalsPath}?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}&storeId={till.Store}&action=CloseShift"));
        report.GetProperty("rows").EnumerateArray().Should().ContainSingle(r => r.GetProperty("id").GetGuid() == approvalId && r.GetProperty("used").GetBoolean());

        // O Proprietário (outra pessoa) aprova a conferência: aí saem os lançamentos do fechamento normal, uma vez.
        var approved = await OkAsync(await owner.PostAsJsonAsync($"/api/v1/pos/cash-sessions/{first}/approve", new { reason = "Conferido com o cofre", version = detail.GetProperty("version").GetUInt32() }));
        approved.GetProperty("status").GetString().Should().Be("Closed");
        (await OutboxAsync("CashSessionClosed")).Count(p => p.Contains(first.ToString(), StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task Turno_aberto_e_encerrado_na_retaguarda_por_quem_aprova_vendas_com_ou_sem_contagem()
    {
        await CommerceAsync(true);
        var (_, owner) = await OwnerAsync();
        var (_, register, _) = await StoreAsync(owner);
        var (operatorId, operatorClient) = await StaffAsync("sales.view", "sales.approve");
        var (managerId, manager) = await StaffAsync("sales.view", "sales.approve");
        var (_, viewer) = await StaffAsync("sales.view");
        var at = DateTimeOffset.UtcNow.AddHours(-2);

        var first = Guid.CreateVersion7();
        (await CashAsync(s => s.OpenAsync(new CashSessionOpenInput(first, register, 1, operatorId, 100m, at, Guid.CreateVersion7())))).IsSuccess.Should().BeTrue();
        var path = $"/api/v1/pos/cash-sessions/{first}";
        var shown = await OkAsync(await manager.GetAsync(path));
        shown.GetProperty("canEnd").GetBoolean().Should().BeTrue();
        var version = shown.GetProperty("version").GetUInt32();
        (await OkAsync(await operatorClient.GetAsync(path))).GetProperty("canEnd").GetBoolean().Should().BeFalse("quem abriu não encerra o próprio turno");

        // Só quem aprova vendas; nunca quem abriu; e o motivo é obrigatório.
        (await viewer.PostAsJsonAsync(path + "/end", new { reason = "Operador foi embora", version, withoutCount = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var own = await operatorClient.PostAsJsonAsync(path + "/end", new { reason = "Operador foi embora", version, withoutCount = true });
        own.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(own)).Should().Be("own_cash_session");
        (await manager.PostAsJsonAsync(path + "/end", new { reason = " ", version, withoutCount = true })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Com contagem: vai para a conferência de outra pessoa (quem encerra vê o esperado), com o recolhimento do que passa do fundo que fica.
        var ended = await OkAsync(await manager.PostAsJsonAsync(path + "/end", new
        {
            reason = "Operador foi embora sem fechar", version, withoutCount = false, keptAmount = 60m,
            lines = new[] { new { paymentMethodId = (Guid?)null, counted = 101m } },
        }));
        (ended.GetProperty("status").GetString(), ended.GetProperty("endReason").GetString(), ended.GetProperty("canApprove").GetBoolean())
            .Should().Be(("PendingReview", "Operador foi embora sem fechar", false));
        // Quem encerrou não aprova o próprio encerramento; outra pessoa que aprova vendas aprova, e aí sai o fechamento.
        var endedVersion = ended.GetProperty("version").GetUInt32();
        var selfApproval = await manager.PostAsJsonAsync(path + "/approve", new { reason = "Eu mesmo", version = endedVersion });
        selfApproval.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, second2) = await StaffAsync("sales.view", "sales.approve");
        ended = await OkAsync(await second2.PostAsJsonAsync(path + "/approve", new { reason = "Conferido", version = endedVersion }));
        ended.GetProperty("status").GetString().Should().Be("Closed");
        var row = await WithDbAsync(db => db.CashSessions.AsNoTracking().SingleAsync(s => s.Id == first));
        (row.EndedBy, row.DepositAmount, row.KeptAmount).Should().Be(((Guid?)managerId, 41m, 60m));
        (await OutboxAsync("CashSessionClosed")).Count(p => p.Contains(first.ToString(), StringComparison.Ordinal)).Should().Be(1);
        (await WithDbAsync(db => db.AuditEntries.Where(a => a.EntityId == first.ToString()).Select(a => a.Changes).ToListAsync()))
            .Should().Contain(c => c.Contains("Operador foi embora sem fechar"), "fica na auditoria");
        // Já encerrado: a segunda tentativa não fecha de novo.
        (await manager.PostAsJsonAsync(path + "/end", new { reason = "De novo", version = ended.GetProperty("version").GetUInt32(), withoutCount = true }))
            .StatusCode.Should().BeOneOf(HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity);

        // Sem contagem: o contado entra zerado e o turno vai sempre para a conferência, com o motivo na lista.
        var second = Guid.CreateVersion7();
        (await CashAsync(s => s.OpenAsync(new CashSessionOpenInput(second, register, 1, operatorId, 60m, at.AddHours(1), Guid.CreateVersion7())))).IsSuccess.Should().BeTrue();
        var secondPath = $"/api/v1/pos/cash-sessions/{second}";
        var secondVersion = (await OkAsync(await manager.GetAsync(secondPath))).GetProperty("version").GetUInt32();
        var blind = await OkAsync(await manager.PostAsJsonAsync(secondPath + "/end", new { reason = "Aparelho quebrou e ninguém contou", version = secondVersion, withoutCount = true }));
        blind.GetProperty("status").GetString().Should().Be("PendingReview");
        blind.GetProperty("reviewReasons").EnumerateArray().Select(r => r.GetString()).Should().Contain(r => r!.StartsWith("Turno encerrado sem contagem", StringComparison.Ordinal));
        (await OutboxAsync("CashSessionClosed")).Count(p => p.Contains(second.ToString(), StringComparison.Ordinal)).Should().Be(0, "só fecha depois da conferência");
        // Com o turno em conferência, o caixa já aceita a abertura do próximo operador.
        (await CashAsync(s => s.OpenAsync(new CashSessionOpenInput(Guid.CreateVersion7(), register, 1, managerId, 0m, DateTimeOffset.UtcNow, Guid.CreateVersion7())))).IsSuccess.Should().BeTrue();
    }
}
