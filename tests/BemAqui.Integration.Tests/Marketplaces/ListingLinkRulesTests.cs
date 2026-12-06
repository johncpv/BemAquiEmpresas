using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Domain;
using ClosedXML.Excel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00e2: as regras puras do vínculo (quantidade por unidade, SKU normalizado, código de barras, "só confirmado vale", célula perigosa e o lote), sem banco.</summary>
public class ListingLinkRulesTests
{
    // ---- CA 11 (S-4): quantidade por unidade vendida inteira, de 1 ao teto
    [Theory]
    [InlineData("1", 1)]
    [InlineData("6", 6)]
    [InlineData(" 12 ", 12)]
    [InlineData("1000", 1000)]
    public void Quantidade_inteira_de_1_ao_teto_e_aceita(string text, int expected) =>
        ListingLinkRules.ParseUnits(text, 1000).Value.Should().Be(expected);

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0,5")]
    [InlineData("1,5")]
    [InlineData("1.5")]
    [InlineData("6,0")]
    [InlineData("abc")]
    [InlineData("1e3")]
    [InlineData("1001")]
    [InlineData("99999999999")]
    [InlineData("")]
    [InlineData(null)]
    public void Quantidade_zero_negativa_fracao_texto_ou_acima_do_teto_e_recusada(string? text)
    {
        var result = ListingLinkRules.ParseUnits(text, 1000);
        result.IsFailure.Should().BeTrue();
        result.Error!.Type.Should().Be(BemAqui.SharedKernel.ErrorType.Validation);
        result.Error.Message.Should().Be("Informe um número inteiro a partir de 1");
    }

    // ---- CA 5 (U-2): "Quase igual" ignora maiúsculas, minúsculas e espaços
    [Theory]
    [InlineData("abc-123", "ABC-123")]
    [InlineData(" Abc 123 ", "ABC123")]
    [InlineData("A B\tC", "ABC")]
    public void Sku_normalizado_ignora_caixa_e_espacos(string sku, string expected) => ListingLinkRules.NormalizeSku(sku).Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Sku_vazio_nunca_sugere(string? sku)
    {
        ListingLinkRules.NormalizeSku(sku).Should().BeNull();
        ListingLinkRules.ExactSku(sku).Should().BeNull();
    }

    // ---- CA 4: código de barras com o dígito verificador certo
    [Theory]
    [InlineData("7891234567895", true)]
    [InlineData("7891234567894", false)]
    [InlineData("96385074", true)]
    [InlineData("12345", false)]
    [InlineData("78912345678A5", false)]
    [InlineData(null, false)]
    public void Codigo_de_barras_so_vale_com_digito_certo(string? code, bool valid) => (ListingLinkRules.ValidBarcode(code) is not null).Should().Be(valid);

    // ---- CA 6: só confirmado e sem pendência vale
    [Theory]
    [InlineData(ListingLinkStatus.Confirmed, false, false, true)]
    [InlineData(ListingLinkStatus.Confirmed, true, false, false)]
    [InlineData(ListingLinkStatus.Confirmed, false, true, false)]
    [InlineData(ListingLinkStatus.Suggested, false, false, false)]
    public void So_vinculo_confirmado_sem_pendencia_vale(ListingLinkStatus status, bool issue, bool deleted, bool effective) =>
        ListingLinkRules.IsEffective(status, issue, deleted).Should().Be(effective);

    [Fact]
    public void Quase_igual_nunca_e_exata_e_so_as_tres_origens_sugerem()
    {
        ListingLinkRules.IsExactSuggestion(ListingLinkSource.SkuMatch).Should().BeTrue();
        ListingLinkRules.IsExactSuggestion(ListingLinkSource.BarcodeMatch).Should().BeTrue();
        ListingLinkRules.IsExactSuggestion(ListingLinkSource.SkuNormalized).Should().BeFalse();
        var manual = () => ListingLink.Suggest(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), ListingLinkSource.Manual);
        manual.Should().Throw<ArgumentOutOfRangeException>();
    }

    // ---- CA 15: célula de texto perigosa sai neutralizada
    [Theory]
    [InlineData("=CMD(\"calc\")", "'=CMD(\"calc\")")]
    [InlineData("+55 11", "'+55 11")]
    [InlineData("-10", "'-10")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "'\rx")]
    [InlineData("Mesa de jantar", "Mesa de jantar")]
    public void Celula_perigosa_ganha_apostrofo(string text, string expected) => ListingLinkRules.NeutralizeCell(text).Should().Be(expected);

    // ---- CA 8 e 9: o lote guarda o estado de antes e o "Desfazer" volta a ele
    [Fact]
    public void Lote_de_sugestao_confirma_e_desfazer_volta_a_sugestao()
    {
        var product = Guid.NewGuid();
        var link = ListingLink.Suggest(Guid.NewGuid(), Guid.NewGuid(), null, product, ListingLinkSource.SkuMatch);
        var before = link.Snapshot();
        var at = DateTimeOffset.UtcNow;
        link.SetConfirmed(product, 1, link.Source, Guid.NewGuid(), at);
        link.MarkBatch(Guid.NewGuid(), at, before);
        link.Status.Should().Be(ListingLinkStatus.Confirmed);
        link.Undo().Should().BeTrue();
        link.Status.Should().Be(ListingLinkStatus.Suggested);
        link.ConfirmedBy.Should().BeNull();
        link.BatchId.Should().BeNull();
    }

    [Fact]
    public void Vinculo_que_nasceu_no_lote_sai_ao_desfazer()
    {
        var link = ListingLink.Confirm(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), 6, ListingLinkSource.Spreadsheet, Guid.NewGuid(), DateTimeOffset.UtcNow);
        link.MarkBatch(Guid.NewGuid(), DateTimeOffset.UtcNow, null);
        link.Undo().Should().BeFalse("quem chama exclui o vínculo, com auditoria");
    }

    [Fact]
    public void Vinculo_nunca_aceita_quantidade_menor_que_1()
    {
        var act = () => ListingLink.Confirm(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), 0, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Sugestao_confirmada_nao_e_refeita_pela_importacao()
    {
        var link = ListingLink.Confirm(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), 1, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow);
        link.Resuggest(Guid.NewGuid(), ListingLinkSource.SkuMatch).Should().BeFalse();
    }

    // ---- CA 17: o peso dos sem vínculo
    [Fact]
    public void Peso_dos_sem_vinculo_e_a_parte_das_vendas_e_some_sem_dado()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var sales = new Dictionary<Guid, ListingSales> { [a] = new(34m, 0m), [b] = new(66m, 0m) };
        var weight = ListingLinkQueries.Weight(sales, [a, b, c], [a, c]);
        weight.Should().Be(new UnlinkedWeight(2, 34));
        ListingLinkQueries.Weight(new Dictionary<Guid, ListingSales>(), [a, b], [a]).Should().BeNull("sem dado de venda a frase não aparece");
    }

    // ---- CA 16: a planilha é entrada não confiável
    [Fact]
    public void Planilha_de_outro_tipo_ou_grande_demais_e_recusada()
    {
        var options = new ListingLinkOptions { MaxSheetBytes = 1024 };
        LinkSheetService.Read("Código do anúncio;Código do produto\nL1;P1"u8.ToArray(), new ListingLinkOptions()).Error!.Code.Should().Be(LinkSheetService.InvalidFileCode);
        LinkSheetService.Read(new byte[2048], options).Error!.Message.Should().Contain("passa de");
    }

    [Fact]
    public void Planilha_com_linhas_demais_e_recusada_e_formula_nunca_e_avaliada()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(LinkSheetService.SheetName);
        sheet.Cell(1, 1).Value = LinkSheetService.ListingHeader;
        sheet.Cell(1, 2).Value = LinkSheetService.ProductHeader;
        sheet.Cell(1, 3).Value = LinkSheetService.UnitsHeader;
        sheet.Cell(2, 1).Value = "L1";
        sheet.Cell(2, 2).FormulaA1 = "CONCAT(\"P\",\"1\")";
        sheet.Cell(3, 1).Value = "L2";
        sheet.Cell(3, 2).Value = "'=CMD()";
        sheet.Cell(3, 3).Value = 6;
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        var lines = LinkSheetService.Read(stream.ToArray(), new ListingLinkOptions()).Value;
        lines.Should().HaveCount(2);
        lines[0].Formula.Should().BeTrue("a célula com fórmula marca a linha e nunca é avaliada");
        lines[0].ProductCode.Should().BeNull();
        lines[1].ProductCode.Should().Be("=CMD()", "o apóstrofo da neutralização sai na volta");
        lines[1].Units.Should().Be("6");

        LinkSheetService.Read(stream.ToArray(), new ListingLinkOptions { MaxSheetRows = 1 }).Error!.Message.Should().Contain("passa de 1 linhas");
    }
}
