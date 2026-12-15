using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Engineering.Application;
using BemAqui.Engineering.Application.Documents;
using BemAqui.Inventory.Contracts;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Engineering;

/// <summary>
/// CFG-04a, regras sem banco: o mapeamento linha do memorial → linha da BOM (quantidade, perda, unidade, ajuste manual, item somado, linhas deixadas de fora
/// e o motivo), a origem no PDF e a regra do CA 13 ("muda o que foi vendido").
/// </summary>
public class BomConfigurationRulesTests
{
    private static readonly Guid Kg = Guid.CreateVersion7();
    private static readonly Guid Product = Guid.CreateVersion7();

    private static ItemSummary Item(Guid? id = null, ItemType type = ItemType.RawMaterial, bool active = true, bool deleted = false) =>
        new(id ?? Guid.CreateVersion7(), "MP-" + Guid.NewGuid().ToString("N")[..4], "Material", type, Kg, "KG", null, false, false, null, active, deleted);

    private static ValidatedMemorialLine Line(int sequence, Guid item, decimal quantity, decimal scrap = 0m, string? adjust = null, Guid? unit = null) =>
        new(sequence, item, quantity, unit, scrap, adjust is not null, adjust);

    [Fact]
    public void Linha_vira_linha_da_BOM_com_quantidade_perda_unidade_e_ajuste_manual()
    {
        var steel = Item();
        var bolt = Item();
        var (lines, excluded) = BomConfigurationRules.Map(
            [Line(2, bolt.Id, 10m, adjust: "Trocado pelo inox"), Line(1, steel.Id, 2.5m, 5m, unit: Kg)],
            new Dictionary<Guid, ItemSummary> { [steel.Id] = steel, [bolt.Id] = bolt }, Product);

        excluded.Should().BeEmpty();
        lines.Should().Equal(
            new MemorialBomLine(steel.Id, 2.5m, Kg, 5m, null, false),
            new MemorialBomLine(bolt.Id, 10m, Kg, 0m, "Trocado pelo inox", true));
    }

    [Fact]
    public void Duas_regras_do_mesmo_item_viram_uma_linha_so()
    {
        var hinge = Item();
        var items = new Dictionary<Guid, ItemSummary> { [hinge.Id] = hinge };

        // Mesma perda: soma.
        BomConfigurationRules.Map([Line(1, hinge.Id, 4m, 2m), Line(2, hinge.Id, 1m, 2m)], items, Product).Lines
            .Should().ContainSingle().Which.Should().Be(new MemorialBomLine(hinge.Id, 5m, Kg, 2m, null, false));

        // Perdas diferentes: a quantidade com a perda de cada uma e perda 0 (a necessidade da OS não muda).
        BomConfigurationRules.Map([Line(1, hinge.Id, 4m, 10m), Line(2, hinge.Id, 1m, 0m, adjust: "Reforço")], items, Product).Lines
            .Should().ContainSingle().Which.Should().Be(new MemorialBomLine(hinge.Id, 5.4m, Kg, 0m, "Reforço", true));
    }

    [Fact]
    public void Item_inativo_excluido_servico_ou_o_produto_da_OS_fica_de_fora_com_o_motivo()
    {
        var ok = Item();
        var inactive = Item(active: false);
        var deleted = Item(deleted: true);
        var service = Item(type: ItemType.Service);
        var product = Item(Product, ItemType.Finished);
        var missing = Guid.CreateVersion7();
        var items = new[] { ok, inactive, deleted, service, product }.ToDictionary(i => i.Id);

        var (lines, excluded) = BomConfigurationRules.Map(
            [Line(1, ok.Id, 1m), Line(2, inactive.Id, 1m), Line(3, deleted.Id, 1m), Line(4, service.Id, 1m), Line(5, product.Id, 1m), Line(6, missing, 1m)], items, Product);

        lines.Select(l => l.ItemId).Should().Equal(ok.Id);
        excluded.Select(e => (e.ItemId, e.Reason)).Should().Equal(
            (inactive.Id, BomConfigurationRules.Inactive), (deleted.Id, BomConfigurationRules.Deleted), (service.Id, BomConfigurationRules.Service),
            (product.Id, BomConfigurationRules.Product), (missing, BomConfigurationRules.Deleted));
        BomConfigurationRules.Map([Line(1, ok.Id, 2_000_000m)], items, Product).Excluded.Single().Reason.Should().Be(BomConfigurationRules.TooLarge);
    }

    [Fact]
    public void Quantidade_e_perda_arredondam_a_4_casas_e_linha_que_arredonda_para_zero_fica_de_fora()
    {
        var item = Item();
        var tiny = Item();
        var items = new Dictionary<Guid, ItemSummary> { [item.Id] = item, [tiny.Id] = tiny };

        var (lines, excluded) = BomConfigurationRules.Map([Line(1, item.Id, 1.23456m, 5.00004m), Line(2, tiny.Id, 0.00004m)], items, Product);

        lines.Should().ContainSingle().Which.Should().Be(new MemorialBomLine(item.Id, 1.2346m, Kg, 5m, null, false));
        excluded.Should().ContainSingle().Which.Should().Be(new BomExcludedLine(tiny.Id, tiny.Code, tiny.Name, BomConfigurationRules.TooLarge));
    }

    [Fact]
    public void Motivo_longo_fica_no_tamanho_da_observacao()
    {
        var item = Item();
        var line = BomConfigurationRules.Map([Line(1, item.Id, 1m, adjust: new string('x', 300))], new Dictionary<Guid, ItemSummary> { [item.Id] = item }, Product).Lines.Single();
        line.Notes!.Length.Should().Be(BomRules.MaxNotes);
    }

    [Fact]
    public void PDF_leva_a_origem_e_a_marca_de_ajuste_manual()
    {
        BomPdf.Memorial(null).Should().BeNull();
        BomPdf.Memorial(new BomMemorialOrigin(Guid.NewGuid(), "CFG-2026-0007", 2, "Ana Engenheira", new DateTimeOffset(2026, 12, 3, 15, 0, 0, TimeSpan.Zero)))
            .Should().Be("CFG-2026-0007, rev. 2, validado por Ana Engenheira em 03/12/2026 12:00");
        var view = new BomLineView(Guid.NewGuid(), 1, Guid.NewGuid(), "MP", "Material", ItemType.RawMaterial, true, 1m, Kg, "KG", 0m, "Trocado", 1m, Kg, "KG", null, null, null, null, null, [], true);
        BomPdf.Notes(view).Should().Be("Ajuste manual: Trocado");
        BomPdf.Notes(view with { Notes = null }).Should().Be("Ajuste manual");
        BomPdf.Notes(view with { FromConfigurationOverride = false }).Should().Be("Trocado");
    }

    [Fact]
    public void Resposta_que_muda_o_que_foi_vendido_compara_so_as_perguntas_marcadas()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal) { "largura_mm" };
        AnswerDoc[] before = [new("largura_mm", InputKind.Number, "1000"), new("altura_mm", InputKind.Number, "2100")];

        MemorialRules.CommercialChanged(before, [new("largura_mm", InputKind.Number, "1000.0"), new("altura_mm", InputKind.Number, "2300")], keys)
            .Should().BeFalse("a altura não muda o que foi vendido e 1000,0 = 1000");
        MemorialRules.CommercialChanged(before, [new("largura_mm", InputKind.Number, "1200"), new("altura_mm", InputKind.Number, "2100")], keys).Should().BeTrue();
        MemorialRules.CommercialChanged(before, [new("altura_mm", InputKind.Number, "2100")], keys).Should().BeTrue("a resposta comercial sumiu");
        MemorialRules.CommercialChanged(before, [new("largura_mm", InputKind.Number, "1200")], new HashSet<string>()).Should().BeFalse("sem pergunta marcada");
    }
}
