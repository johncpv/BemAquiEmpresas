using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>INT-10, unidade: qual aviso sai depois da baixa (CA 1 e 6), o que conta como vencido (CA 2), o corpo mínimo (CA 3) e o cursor da releitura (CA 7).</summary>
public class PartnerReceivableNoticeUnitTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    [Theory]
    [InlineData(ReceivableStatus.Paid, false, false, PartnerReceivableNoticeTypes.Settled)]
    [InlineData(ReceivableStatus.PartiallyPaid, false, false, null)]
    [InlineData(ReceivableStatus.Open, true, true, PartnerReceivableNoticeTypes.Issued)]
    [InlineData(ReceivableStatus.PartiallyPaid, true, true, PartnerReceivableNoticeTypes.Issued)]
    [InlineData(ReceivableStatus.PartiallyPaid, true, false, null)] // estorno de baixa parcial: o título já estava aberto para o aplicativo
    [InlineData(ReceivableStatus.Open, true, false, null)]
    [InlineData(ReceivableStatus.Cancelled, true, true, null)]
    public void Aviso_depois_da_baixa(ReceivableStatus status, bool reversal, bool wasPaid, string? expected) =>
        PartnerReceivableNoticeRules.AfterSettlement(status, reversal, wasPaid).Should().Be(expected);

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(40, 100, false)]
    [InlineData(60, 60, true)]
    public void So_o_estorno_da_baixa_que_quitou_abre_ciclo_novo_do_vencido(decimal principal, decimal balanceBefore, bool expected) =>
        PartnerReceivableNoticeRules.ReopensCycle(principal, balanceBefore).Should().Be(expected);

    [Fact]
    public void Vencido_e_aberto_ou_parcial_com_vencimento_antes_de_hoje()
    {
        PartnerReceivableNoticeRules.IsOverdue(ReceivableStatus.Open, Today.AddDays(-1), Today).Should().BeTrue();
        PartnerReceivableNoticeRules.IsOverdue(ReceivableStatus.PartiallyPaid, Today.AddDays(-3), Today).Should().BeTrue();
        PartnerReceivableNoticeRules.IsOverdue(ReceivableStatus.Open, Today, Today).Should().BeFalse("vence hoje ainda não está vencido");
        PartnerReceivableNoticeRules.IsOverdue(ReceivableStatus.Paid, Today.AddDays(-1), Today).Should().BeFalse();
        PartnerReceivableNoticeRules.IsOverdue(ReceivableStatus.Cancelled, Today.AddDays(-1), Today).Should().BeFalse();
        PartnerReceivableNoticeRules.IsOverdue(ReceivableStatus.Open, null, Today).Should().BeFalse();
    }

    [Fact]
    public void Corpo_do_aviso_de_titulo_so_tem_os_campos_do_CA3_e_nenhum_proibido()
    {
        var partner = new PartnerReceivable { AppId = Guid.NewGuid(), ExternalId = "fat-1", ReceivableId = Guid.NewGuid() };
        var receivable = new Receivable
        {
            Number = "CR-2026-0042", PartyId = Guid.NewGuid(), Description = "Fatura de dezembro de Maria da Silva", Amount = 150m, DueDate = Today, Status = ReceivableStatus.Paid,
            Origin = DocumentOrigin.PartnerApp, OriginId = partner.Id,
        };

        var notice = PartnerReceivableNoticeRules.Notice(PartnerReceivableNoticeTypes.Settled, partner, receivable, Today, DateTimeOffset.UtcNow);
        var data = PartnerReceivableNoticeRules.Data(notice);

        data.Keys.Should().Equal("id", "external_id", "number", "status", "amount", "due_date", "paid_on", "party_id");
        data.Keys.Should().NotIntersectWith(OutboundWebhookCatalog.ForbiddenFields);
        (data["id"], data["status"], data["amount"], data["paid_on"]).Should().Be((receivable.Id, "paid", 150m, Today));
        OutboundWebhookBody.Data(data).Should().NotContain("Maria", "a descrição (texto livre) nunca vai no aviso");
        foreach (var type in PartnerReceivableNoticeTypes.All)
        {
            var definition = OutboundWebhookCatalog.Find(type);
            definition.Should().NotBeNull(type);
            definition!.Fields.Should().Equal(PartnerReceivableNoticeRules.Fields, "o publicador recusa campo fora do catálogo");
            (definition.Scope, definition.Module).Should().Be(("finance.view", "finance"));
            OutboundWebhookCatalog.ResourceFor(definition, receivable.Id, data).Should().Be("/api/v1/integration/receivables/fat-1", "o resource é o GET pelo externalId");
        }

        PartnerReceivableNoticeRules.Notice(PartnerReceivableNoticeTypes.Overdue, partner, receivable, Today, DateTimeOffset.UtcNow).PaidOn
            .Should().BeNull("paid_on só no aviso de quitação");
        var act = () => PartnerReceivableNoticeRules.Notice("receivable.outro", partner, receivable, null, DateTimeOffset.UtcNow);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Cursor_da_releitura_e_opaco_e_recusa_texto_qualquer()
    {
        var at = new DateTimeOffset(2026, 12, 6, 13, 0, 0, TimeSpan.Zero).AddTicks(1230);
        var id = Guid.CreateVersion7();
        var text = new OutboundEventFeed.EventCursor(at, id).Encode();

        text.Should().NotContain(id.ToString("N"), "o cursor é opaco");
        OutboundEventFeed.EventCursor.TryParse(text, out var parsed).Should().BeTrue();
        parsed.Should().Be(new OutboundEventFeed.EventCursor(at, id));
        foreach (var invalid in new[] { "abc", "!!!", "djE6eDp5", Convert.ToBase64String("v2:1:x"u8.ToArray()), new string('a', 200) })
        {
            OutboundEventFeed.EventCursor.TryParse(invalid, out _).Should().BeFalse(invalid);
        }
    }
}
