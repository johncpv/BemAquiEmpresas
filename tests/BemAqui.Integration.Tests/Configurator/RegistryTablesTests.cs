using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;
using static BemAqui.Integration.Tests.Configurator.RegistryLab;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01b CA 20 a 25: tabelas técnicas (colunas, papéis, linhas, células, chave composta e faixa crescente) validadas no domínio.</summary>
public class RegistryTablesTests
{
    private static ValidationBag Check(params TableDoc[] tables) => Validate(Doc(), tables).Bag;

    [Fact]
    public void Tabela_exata_valida_normaliza_o_numero_com_virgula_ou_ponto_e_atribui_ids_de_tabela_e_de_coluna()
    {
        var table = Exact("motor", ["modelo"], ["potencia"], [Row("M1", "1,5"), Row("M2", "2.50")]);
        var (content, bag) = Validate(Doc(), [table]);

        bag.IsEmpty.Should().BeTrue(bag.First);
        var saved = content.Tables.Single();
        saved.Id.Should().NotBeNull();
        saved.Columns.Should().OnlyContain(c => c.Id != null && c.Id != Guid.Empty);
        saved.Rows.Select(r => r[1]).Should().Equal("1.5", "2.5");
    }

    [Fact]
    public void Papeis_das_colunas_seguem_o_tipo_da_tabela()
    {
        // Exata sem "Procurar por", ou com "Até": recusada.
        Check(Exact("t", [], ["v"], [])).Should().Match<ValidationBag>(b => b.Fields.ContainsKey("tables[0].columns"));
        var comAte = Exact("t", ["a"], ["v"], []) with { Columns = [Column("a", ColumnRole.Lookup, ColumnKind.Text), Column("ate", ColumnRole.Upto), Column("v", ColumnRole.Value)] };
        Check(comAte).Fields.Should().ContainKey("tables[0].columns");

        // Por faixa: exatamente uma coluna "Até", numérica, e nenhuma "Procurar por".
        Check(Range("f", []) with { Columns = [Column("v", ColumnRole.Value)] }).Fields.Should().ContainKey("tables[0].columns");
        Check(Range("f", []) with { Columns = [Column("ate", ColumnRole.Upto, ColumnKind.Text), Column("v", ColumnRole.Value)] }).Fields.Should().ContainKey("tables[0].columns[0].kind");

        // Toda tabela tem ao menos uma coluna de valor; chave de coluna única; no máximo 30 colunas.
        Check(Exact("t", ["a"], [], [])).Fields.Should().ContainKey("tables[0].columns");
        Check(Exact("t", ["a"], ["a"], [])).Fields.Should().ContainKey("tables[0].columns[1].key");
        var wide = Exact("t", ["a"], Enumerable.Range(0, EngineLimits.MaxColumnsPerTable).Select(i => "v" + i).ToArray(), []);
        Check(wide).Fields.Should().ContainKey("tables[0].columns");
    }

    [Fact]
    public void Combinacao_repetida_ou_vazia_em_tabela_exata_e_recusada_na_linha_ignorando_caixa()
    {
        var bag = Check(Exact("t", ["modelo"], ["v"], [Row("M1", "1"), Row("m1", "2")]));
        bag.Fields.Should().ContainKey("tables[0].rows[1]");

        Check(Exact("t", ["modelo"], ["v"], [Row(null, "1")])).Fields.Should().ContainKey("tables[0].rows[0].cells.modelo");
        Check(Exact("t", ["modelo"], ["v"], [Row("M1", null)])).IsEmpty.Should().BeTrue("a célula de valor vazia é \"Valor não cadastrado\"");
    }

    [Fact]
    public void Tabela_por_faixa_exige_ate_preenchido_e_estritamente_crescente()
    {
        Check(Range("f", [Row("10", "1"), Row("20", "2")])).IsEmpty.Should().BeTrue();
        Check(Range("f", [Row("10", "1"), Row("10", "2")])).Fields.Should().ContainKey("tables[0].rows[1].cells.ate");
        Check(Range("f", [Row("10", "1"), Row("5", "2")])).Fields.Should().ContainKey("tables[0].rows[1].cells.ate");
        Check(Range("f", [Row(null, "1")])).Fields.Should().ContainKey("tables[0].rows[0].cells.ate");
    }

    [Fact]
    public void Celula_numerica_invalida_texto_com_aspas_e_linha_de_tamanho_errado_sao_recusados_no_campo()
    {
        Check(Exact("t", ["m"], ["v"], [Row("a", "abc")])).Fields.Should().ContainKey("tables[0].rows[0].cells.v");
        Check(Exact("t", ["m"], ["v"], [Row("a", "1.500,25")])).Fields.Should().ContainKey("tables[0].rows[0].cells.v");
        Check(Exact("t", ["m"], ["v"], [Row("a", "1e5")])).Fields.Should().ContainKey("tables[0].rows[0].cells.v");
        Check(Exact("t", ["m"], ["v"], [Row("a\"b", "1")])).Fields.Should().ContainKey("tables[0].rows[0].cells.m");
        Check(Exact("t", ["m"], ["v"], [Row("a", "1", "extra")])).Fields.Should().ContainKey("tables[0].rows[0]");
    }

    [Fact]
    public void Limites_de_linhas_e_de_tabelas_sao_conferidos_antes_de_gravar()
    {
        var rows = Enumerable.Range(0, EngineLimits.MaxRowsPerTable + 1).Select(i => Row("m" + i, "1")).ToList();
        Check(Exact("t", ["m"], ["v"], rows)).Fields.Should().ContainKey("tables[0].rows");
        var tables = Enumerable.Range(0, EngineLimits.MaxTables + 1).Select(i => Exact("t" + i, ["m"], ["v"], [])).ToArray();
        Check(tables).Fields.Should().ContainKey("tables");
    }

    [Fact]
    public void Chave_de_tabela_repetida_e_chave_travada_e_id_de_tabela_desconhecido()
    {
        Check(Exact("t", ["m"], ["v"], []), Exact("t", ["m"], ["v"], [])).Fields.Should().ContainKey("tables[1].key");

        var id = Guid.CreateVersion7();
        var released = Exact("motor", ["modelo"], ["potencia"], [], id);
        var renamed = released with { Key = "motores" };
        var locked = Validate(Doc(), [renamed], Context(existingTables: [released], referenceTables: [released]));
        locked.Bag.Fields.Should().ContainKey("tables[0].key");
        locked.Bag.KeyLocked.Should().BeTrue();

        Validate(Doc(), [released with { Id = Guid.CreateVersion7() }]).Bag.Fields.Should().ContainKey("tables[0].id");
    }

    [Fact]
    public void Celula_de_item_guarda_o_id_e_vira_referencia_a_conferir_no_Estoque()
    {
        var item = Guid.CreateVersion7();
        var table = new TableDoc(null, null, "pecas", "Peças", TableKind.Exact, null,
            [Column("modelo", ColumnRole.Lookup, ColumnKind.Text), Column("peca", ColumnRole.Value, ColumnKind.Item)], [Row("M1", item.ToString("D").ToUpperInvariant()), Row("M2", "nao-e-guid")]);
        var (content, bag) = Validate(Doc(), [table]);

        bag.Fields.Should().ContainKey("tables[0].rows[1].cells.peca");
        content.ItemReferences.Should().ContainSingle().Which.Should().Match<ItemReference>(r => r.ItemId == item && r.IsNew && r.TableIndex == 0 && r.RowIndex == 0 && r.ColumnKey == "peca");
        content.Tables.Single().Rows[0][1].Should().Be(item.ToString("D"));

        // Id que já estava na tabela não é conferido de novo (o inativo de hoje não trava o salvar).
        var known = Validate(Doc(), [table with { Rows = [Row("M1", item.ToString("D"))] }], new ValidationContext { NewId = Guid.CreateVersion7, KnownItemIds = new HashSet<Guid> { item } });
        known.Content.ItemReferences.Single().IsNew.Should().BeFalse();
    }

    [Fact]
    public void Item_so_vale_como_valor_e_nao_como_procurar_por()
    {
        var table = new TableDoc(null, null, "t", "T", TableKind.Exact, null, [Column("a", ColumnRole.Lookup, ColumnKind.Item), Column("v", ColumnRole.Value)], []);
        Check(table).Fields.Should().ContainKey("tables[0].columns[0].kind");
    }

    [Fact]
    public void Coluna_nova_com_a_chave_de_uma_liberada_e_tipo_diferente_da_key_locked()
    {
        var id = Guid.CreateVersion7();
        var original = Exact("motor", ["modelo"], ["potencia"], [], id);
        var released = original with { Columns = original.Columns.Select(c => c with { Id = Guid.CreateVersion7() }).ToList() };
        var reborn = released with { Columns = [Column("modelo", ColumnRole.Lookup, ColumnKind.Text), Column("potencia", ColumnRole.Value, ColumnKind.Text)] };

        var locked = Validate(Doc(), [reborn], Context(existingTables: [released], referenceTables: [released]));
        locked.Bag.KeyLocked.Should().BeTrue();
        locked.Bag.Fields.Should().ContainKey("tables[0].columns[1].kind");
    }
}
