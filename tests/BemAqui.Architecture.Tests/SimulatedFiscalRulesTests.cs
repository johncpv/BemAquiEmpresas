using System.Text;
using System.Xml.Linq;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Application.Emitter;
using BemAqui.Fiscal.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// INT-12b CA 7, unidade: a nota simulada não passa por verdadeira (chave reprovada pelo validador de verdade, XML sem assinatura e com <c>tpAmb</c> 2 e o
/// marcador), os centavos que forçam erro (,81 e ,82) e a falha fechada do simulado fora de empresa de teste.
/// </summary>
public sealed class SimulatedFiscalRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Chave_simulada_e_reprovada_pelo_validador_de_verdade()
    {
        for (var number = 1L; number <= 300; number++)
        {
            var key = SimulatedFiscalRules.AccessKey(Now, number, "nfe-" + Guid.NewGuid().ToString("D") + "-1");
            key.Should().HaveLength(44).And.MatchRegex("^[0-9]{44}$");
            IncomingInvoiceRules.IsValidAccessKey(key).Should().BeFalse("o dígito verificador é inválido de propósito ({0})", key);
            IncomingInvoiceRules.IsValidAccessKey(key[..43] + SimulatedFiscalRules.CheckDigit(key[..43])).Should().BeTrue("só o dígito está errado");
            key.Substring(6, 14).Should().Be(SandboxDocuments.CompanyCnpj);
            key.Substring(20, 2).Should().Be("55");
            key.Substring(22, 3).Should().Be("999");
        }
    }

    [Fact]
    public void XML_simulado_tem_tpAmb_2_marcador_e_nao_tem_assinatura()
    {
        var key = SimulatedFiscalRules.AccessKey(Now, 7, "semente");
        var protocol = SimulatedFiscalRules.Protocol(1, Now, 7);
        var xml = Encoding.UTF8.GetString(SimulatedFiscalRules.NfeXml(key, 7, "VENDA", 1000m, Now, protocol, Now));

        protocol.Should().StartWith("SIM").And.HaveLength(18);
        xml.Should().NotContain("Signature").And.Contain(SimulatedFiscalRules.Marker).And.Contain(key).And.Contain(SimulatedFiscalRules.HomologationRecipient);
        var doc = XDocument.Parse(xml);
        doc.Descendants().Where(e => e.Name.LocalName == "tpAmb").Select(e => e.Value).Should().NotBeEmpty().And.OnlyContain(v => v == "2");
        doc.Descendants().Single(e => e.Name.LocalName == "serie").Value.Should().Be("999");
        doc.Descendants().Single(e => e.Name.LocalName == "obsCont").Attribute("xCampo")!.Value.Should().Be(SimulatedFiscalRules.ObsField);
        doc.Nodes().OfType<XComment>().Should().ContainSingle(c => c.Value.Contains(SimulatedFiscalRules.Marker, StringComparison.Ordinal));

        foreach (var other in new[]
                 {
                     SimulatedFiscalRules.EventXml(key, NfeEventType.Cancellation, protocol, Now), SimulatedFiscalRules.NfseXml(3, "SIMABCDEF12", 500m, Now),
                 })
        {
            var text = Encoding.UTF8.GetString(other);
            text.Should().NotContain("Signature").And.Contain("<tpAmb>2</tpAmb>").And.Contain(SimulatedFiscalRules.Marker);
        }
    }

    [Theory]
    [InlineData("1000.81", SimulatedOutcome.Rejected)]
    [InlineData("0.81", SimulatedOutcome.Rejected)]
    [InlineData("1000.82", SimulatedOutcome.Unavailable)]
    [InlineData("1000.00", SimulatedOutcome.Authorized)]
    [InlineData("1000.80", SimulatedOutcome.Authorized)]
    [InlineData("1000.91", SimulatedOutcome.Authorized)]
    public void Centavos_do_total_decidem_o_desfecho(string total, SimulatedOutcome expected) =>
        SimulatedFiscalRules.OutcomeOf(decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(expected);

    [Fact]
    public void Total_da_NFe_pelo_pedido_soma_os_itens_que_compoem_o_total()
    {
        var item = new NfeItem("A", "ITEM", "84281000", null, "5101", "UN", 1m, 100m, 100m,
            new NfeItemTaxes(0, new NfeIcms("00", 100m, 18m, 18m, StAmount: 2m), new NfePisCofins("01", 100m, 0.65m, 0.65m), new NfePisCofins("01", 100m, 3m, 3m),
                new NfeIpi("50", 100m, 5m, 5m)), Discount: 10m, Freight: 0.81m);
        var request = new NfeIssueRequest(SandboxDocuments.CompanyCnpj, 999, "VENDA", NfeOperationType.Outbound, NfePurpose.Normal, false, NfePresence.InPerson,
            NfeFreightMode.NoTransport, new NfeRecipient(null, null, "X", NfeStateRegistration.NonTaxpayer, null, null, new NfeAddress("R", "1", null, "C", "3550308", "SP", "SP", "01001000")),
            [item, item with { ComposesTotal = false }], [new NfePayment(NfePaymentMethod.NoPayment, 0m)]);

        SimulatedFiscalRules.NoteTotal(request).Should().Be(97.81m);
        SimulatedFiscalRules.OutcomeOf(SimulatedFiscalRules.NoteTotal(request)).Should().Be(SimulatedOutcome.Rejected);
    }

    [Fact]
    public void Chave_de_idempotencia_leva_a_nota_e_o_documento_e_fixo()
    {
        var id = Guid.NewGuid();
        SimulatedFiscalRules.InvoiceIdOf("nfe-" + id.ToString("D") + "-2").Should().Be(id);
        SimulatedFiscalRules.InvoiceIdOf("nfse-" + id.ToString("D") + "-1").Should().Be(id);
        SimulatedFiscalRules.InvoiceIdOf("outra-coisa").Should().BeNull();
        var tenant = Guid.NewGuid();
        SimulatedFiscalRules.DocumentId(tenant, "nfe-a-1").Should().Be(SimulatedFiscalRules.DocumentId(tenant, "nfe-a-1"))
            .And.NotBe(SimulatedFiscalRules.DocumentId(tenant, "nfe-a-2")).And.NotBe(SimulatedFiscalRules.DocumentId(Guid.NewGuid(), "nfe-a-1"));
    }

    [Fact]
    public async Task Simulado_fora_de_empresa_de_teste_lanca_antes_de_qualquer_coisa()
    {
        // Sem tenant resolvido: a guarda lança antes de tocar no banco, no PDF ou no perfil (falha fechada).
        var emitter = new SimulatedFiscalEmitter(null!, null!, new TenantContextHolder(), null!, TimeProvider.System);

        await FluentActions.Awaiting(() => emitter.GetAccountAsync()).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => emitter.IssueNfeAsync(null!, "nfe-x-1")).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => emitter.CancelNfeAsync(new string('1', 44), "motivo")).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => emitter.UploadCertificateAsync(SandboxDocuments.CompanyCnpj, Array.Empty<byte>(), new BemAqui.SharedKernel.Secret("x")))
            .Should().ThrowAsync<InvalidOperationException>();
    }
}
