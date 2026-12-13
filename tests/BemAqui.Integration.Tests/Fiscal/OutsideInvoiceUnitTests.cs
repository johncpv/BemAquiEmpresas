using System.Text;
using BemAqui.Fiscal.Application.Incoming;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Fiscal;

/// <summary>
/// MKT-00p3 CA 18, unidade: o XML da nota emitida por fora é entrada não confiável. Aceita a NF-e de produção autorizada (100 ou 150), assinada pela própria empresa;
/// recusa XXE, arquivo gigante, emitente de outro CNPJ, chave com dígito errado, homologação, sem protocolo e protocolo não autorizado, sempre sem repetir o conteúdo.
/// </summary>
public sealed class OutsideInvoiceUnitTests
{
    private const string Company = NfeSamples.TenantCnpj;
    private const string Canary = "CANARIO-XML-00P3";

    private static NfeSample Sale(int protocol = 100, int environment = 1) => new()
    {
        IssuerCnpj = Company, IssuerName = "LOJA DO TESTE " + Canary, RecipientCpf = "52998224725", ProtocolStatus = protocol, Environment = environment,
        Items = [new("SKU-1", "PRODUTO " + Canary, "84281000", "UN", 2m, 150m)],
    };

    private static string Refused(byte[] content, string code)
    {
        var result = OutsideNfeValidator.Validate(content, NfeSamples.Anchors, Company);
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(code);
        result.Error.Message.Should().NotContain(Canary, "a recusa nunca repete o conteúdo do arquivo");
        return result.Error.Message;
    }

    [Fact]
    public void Nota_de_producao_autorizada_da_empresa_passa_e_le_chave_destinatario_total_e_tributos()
    {
        foreach (var protocol in new[] { 100, 150 })
        {
            var sample = Sale(protocol);
            var read = OutsideNfeValidator.Validate(NfeSamples.Authorized(sample), NfeSamples.Anchors, Company);
            read.IsSuccess.Should().BeTrue(read.Error?.Message);
            (read.Value.AccessKey, read.Value.RecipientDocument, read.Value.Total, read.Value.ItemsQuantity).Should().Be((NfeSamples.AccessKey(sample), "52998224725", 300m, 2m));
            read.Value.Taxes.Select(t => t.Tax).Should().Contain(["ICMS", "PIS", "COFINS"]);
            read.Value.ToString().Should().NotContain("52998224725", "o documento do destinatário é dado pessoal");
        }
    }

    [Fact]
    public void Recusa_xxe_gigante_cnpj_errado_chave_invalida_homologacao_e_nao_autorizada()
    {
        Refused(NfeSamples.Xxe(), "external_invoice_invalid");
        Refused(NfeSamples.BillionLaughs(), "external_invoice_invalid");
        Refused(new byte[BemAqui.Fiscal.Contracts.IOutsideInvoiceReader.MaxBytes + 1], "external_invoice_size");

        // Emitente de outro CNPJ (assinada por ele mesmo, com a cadeia válida).
        Refused(NfeSamples.Authorized(Sale() with { IssuerCnpj = NfeSamples.NewCnpj() }), "external_invoice_issuer").Should().Be(OutsideInvoiceRules.IssuerMessage);

        // Chave com o dígito verificador errado (na nota e no protocolo).
        var sample = Sale();
        var key = NfeSamples.AccessKey(sample);
        var wrong = key[..43] + (char)('0' + ((key[43] - '0' + 1) % 10));
        Refused(Encoding.UTF8.GetBytes(NfeSamples.SignedText(sample).Replace(key, wrong, StringComparison.Ordinal)), "external_invoice_key");

        Refused(NfeSamples.Authorized(Sale(environment: 2)), "external_invoice_homologation");
        Refused(NfeSamples.Authorized(Sale(protocol: 110)), "external_invoice_not_authorized");
        Refused(NfeSamples.Authorized(Sale(), withProtocol: false), "external_invoice_no_protocol");

        // Alterada depois de assinada (o valor do item): a assinatura não confere.
        var tampered = NfeSamples.SignedText(Sale()).Replace("<vProd>300.00</vProd>", "<vProd>3.00</vProd>", StringComparison.Ordinal);
        Refused(Encoding.UTF8.GetBytes(tampered), "external_invoice_signature");

        // Sem o CNPJ da empresa no catálogo, nada passa.
        OutsideNfeValidator.Validate(NfeSamples.Authorized(Sale()), NfeSamples.Anchors, null).Error!.Code.Should().Be("external_invoice_issuer");
    }
}
