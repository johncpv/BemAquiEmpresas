using BemAqui.BuildingBlocks.Terms;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>COM-10b: o catálogo dos tipos de documento com termos, cada um com a sua lista fechada de campos e o módulo dono.</summary>
public class TermsDocumentTypesTests
{
    [Fact]
    public void Tem_os_oito_tipos_com_modulo_campos_unicos_e_exemplos()
    {
        TermsDocumentTypes.All.Select(t => t.Code).Should().Equal(
            "quote", "contract", "amendment", "sales_order", "purchase_order", "rfq", "installation_order", "maintenance_order");
        foreach (var type in TermsDocumentTypes.All)
        {
            type.Module.Should().NotBeNullOrWhiteSpace(type.Code);
            type.Fields.Select(f => f.Code).Should().OnlyHaveUniqueItems(type.Code);
            type.Fields.Should().Contain(f => f.Code == "empresa", type.Code);
            type.Fields.Should().AllSatisfy(f => f.Example.Should().NotBeNullOrWhiteSpace());
        }
    }

    [Fact]
    public void Cotacao_nao_tem_campo_de_fornecedor_e_as_OS_nao_tem_o_valor_combinado()
    {
        // O texto congelado da cotação vai igual para todos os fornecedores; o valor das OS não sai para quem não vê custo.
        TermsDocumentTypes.Find("rfq")!.FieldCodes.Should().NotContain(["fornecedor", "cnpj"]);
        TermsDocumentTypes.Find("installation_order")!.FieldCodes.Should().NotContain("valor");
        TermsDocumentTypes.Find("maintenance_order")!.FieldCodes.Should().NotContain("valor");
    }

    [Fact]
    public void Campo_de_outro_tipo_e_recusado()
    {
        var purchase = TermsDocumentTypes.Find("purchase_order")!;
        TermsMarkup.Validate("Para {fornecedor}, pedido {pedido}.", purchase.FieldCodes).Should().BeEmpty();
        TermsMarkup.Validate("Para {cliente}.", purchase.FieldCodes).Should().ContainSingle();
    }

    [Fact]
    public void Valor_do_fornecedor_com_marcacao_entra_literal()
    {
        var purchase = TermsDocumentTypes.Find("purchase_order")!;
        var values = new Dictionary<string, string?> { ["fornecedor"] = "**Aços** {pedido} <b>", ["pedido"] = "PC-1" };

        var rendered = TermsMarkup.Render("Para {fornecedor}.", purchase.FieldCodes, values);

        rendered.Blocks.Should().ContainSingle();
        string.Concat(rendered.Blocks[0].Spans.Select(s => s.Text)).Should().Be("Para **Aços** {pedido} <b>.");
        rendered.Blocks[0].Spans.Should().OnlyContain(s => !s.Bold);
    }
}
