using System.Net.Http.Json;
using BemAqui.Pos.Application;
using BemAqui.Pos.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BemAqui.Integration.Tests.Pos;

/// <summary>
/// PDV-19: descartar a venda inteira pede o supervisor. Com o critério da remoção de item, a venda só com o último lançamento sai sem supervisor; com
/// mais que isso, o servidor exige a aprovação <c>DiscardSale</c> por PIN, presa àquela venda e àquele total, e válida para um evento só.
/// </summary>
public partial class PosTests
{
    /// <summary>Venda descartada com <paramref name="lines"/> linhas de 2 unidades; com o supervisor e a aprovação, quando informados.</summary>
    private static (Guid SaleId, object Payload) DiscardOf(Till till, DateTimeOffset at, int lines, Guid? supervisor = null, Guid? approvalId = null, Guid? fixedSaleId = null)
    {
        var saleId = fixedSaleId ?? Guid.CreateVersion7();
        var events = new List<object> { Ev(saleId, "SaleStarted", at, new { operatorId = till.OperatorId }) };
        for (var i = 0; i < lines; i++)
        {
            events.Add(Ev(saleId, "LineAdded", at, new { line = new { lineId = Guid.CreateVersion7(), itemId = till.ProductId, name = "Arroz", unit = "UN", fractional = false, quantity = "2", unitCents = till.PriceCents, priceTableVersion = till.PriceVersion, code = (string?)null, note = (string?)null } }));
        }

        events.Add(Ev(saleId, "SaleDiscarded", at, new { reason = "Cliente desistiu", operatorId = till.OperatorId, authorizedBy = supervisor, approvalId }));
        till.SaleSeq++;
        var number = till.Prefix + till.SaleSeq.ToString("000000", System.Globalization.CultureInfo.InvariantCulture);
        return (saleId, new { saleId, number, status = "discarded", reason = "Cliente desistiu", events });
    }

    [Fact]
    public async Task Descartar_a_venda_inteira_pede_a_aprovacao_do_supervisor_presa_a_venda_e_ao_total()
    {
        var (owner, till) = await TillAsync();
        using var device = till.Device;
        var supervisor = await CreateOperationUserAsync(owner, await CashierGroupAsync("pos.cancel_sale"), till.Store, "Sara Supervisora");
        await OkAsync(await PinLoginAsync(device, supervisor, InitialPin, OwnPin));
        var op = Operator(await PinTokenAsync(device, till.OperatorId, OwnPin), device);
        var now = DateTimeOffset.UtcNow;
        var session = Guid.CreateVersion7();
        var open = Seal(till, PosEventIngestion.CashKind, OpenCash(till, session, now.AddMinutes(-1)), now.AddMinutes(-1));
        var total = 2 * 2 * till.PriceCents / 100m;

        // Só o último lançamento: é desfazer o que acabou de lançar, sai sem supervisor. Com dois itens e sem aprovação: quarentena.
        var free = Seal(till, PosEventIngestion.SaleKind, DiscardOf(till, now, 1).Payload, now);
        var bare = Seal(till, PosEventIngestion.SaleKind, DiscardOf(till, now, 2).Payload, now);
        var first = Outcomes(await OkAsync(await PostEventsAsync(device, new { events = new[] { open, free, bare } })));
        (first[IdOf(free)], first[IdOf(bare)]).Should().Be(("Accepted", "Quarantined"));
        (await DivergencesAsync(IdOf(bare))).Single().Summary.Should().Contain("sem a aprovação do supervisor");

        // O valor depois é zero; e a aprovação de outra ação (remoção de item) não serve para o descarte.
        var saleId = Guid.CreateVersion7();
        (await op.PostAsJsonAsync(ApprovalsPath, ApprovalBody("DiscardSale", supervisor, OwnPin, saleId, total, 1m))).IsSuccessStatusCode.Should().BeFalse();

        // Com o PIN do supervisor para ESTA venda e ESTE total: entra, a aprovação fica usada e aparece em Aprovações.
        var approvalId = (await OkAsync(await op.PostAsJsonAsync(ApprovalsPath, ApprovalBody("DiscardSale", supervisor, OwnPin, saleId, total, 0m)))).GetProperty("approvalId").GetGuid();
        now = DateTimeOffset.UtcNow;
        var approved = Seal(till, PosEventIngestion.SaleKind, DiscardOf(till, now, 2, supervisor, approvalId, saleId).Payload, now);
        // A mesma aprovação em outra venda, e numa venda maior que a aprovada: não entram.
        var reused = Seal(till, PosEventIngestion.SaleKind, DiscardOf(till, now, 2, supervisor, approvalId).Payload, now);
        var biggerId = Guid.CreateVersion7();
        var smallApproval = (await OkAsync(await op.PostAsJsonAsync(ApprovalsPath, ApprovalBody("DiscardSale", supervisor, OwnPin, biggerId, total, 0m)))).GetProperty("approvalId").GetGuid();
        var bigger = Seal(till, PosEventIngestion.SaleKind, DiscardOf(till, DateTimeOffset.UtcNow, 3, supervisor, smallApproval, biggerId).Payload, DateTimeOffset.UtcNow);
        var second = Outcomes(await OkAsync(await PostEventsAsync(device, new { events = new[] { approved, reused, bigger } })));
        (second[IdOf(approved)], second[IdOf(reused)], second[IdOf(bigger)]).Should().Be(("Accepted", "Quarantined", "Quarantined"));
        (await WithDbAsync(db => db.SupervisorApprovals.AsNoTracking().SingleAsync(a => a.Id == approvalId))).UsedByEventId.Should().Be(IdOf(approved));
        (await WithDbAsync(db => db.SupervisorApprovals.AsNoTracking().SingleAsync(a => a.Id == smallApproval))).UsedByEventId.Should().BeNull();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var report = await OkAsync(await owner.GetAsync($"{ApprovalsPath}?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}&storeId={till.Store}&action=DiscardSale"));
        report.GetProperty("rows").EnumerateArray().Should().Contain(r => r.GetProperty("id").GetGuid() == approvalId && r.GetProperty("used").GetBoolean());
    }
}
