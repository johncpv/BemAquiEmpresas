using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Portable;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Configurator.Domain.RuleKinds;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-02e (unidade): leitura do arquivo, conversor de versão, tradução do arquivo para o documento (ids, itens por código), o exemplo embarcado e a
/// regeração das regras pelo mesmo validador e montador do salvar. Sem banco: o Estoque é um catálogo fictício.
/// </summary>
public class PortableFileTests
{
    private static readonly Guid StockUnit = Guid.Parse("00000000-0000-7000-8000-000000000001");

    private static readonly Dictionary<string, Guid> Units = new() { ["M2"] = Guid.Parse("00000000-0000-7000-8000-0000000000a2"), ["M"] = Guid.Parse("00000000-0000-7000-8000-0000000000a1"), ["UN"] = StockUnit };

    private sealed class Catalog : IRuleItemCatalog
    {
        private readonly Dictionary<string, RuleItem> _items = new(StringComparer.Ordinal);

        public Catalog Add(string code, RuleItemKind kind = RuleItemKind.Other, bool active = true)
        {
            _items[code] = new RuleItem(new ItemInfo(FakeItems.IdOf(code), code, active, StockUnit), "Item " + code, kind);
            return this;
        }

        public RuleItem? Find(Guid itemId) => _items.Values.FirstOrDefault(i => i.Info.Id == itemId);

        public RuleItem? FindByCode(string code) => _items.GetValueOrDefault(code);

        public static Catalog Sample()
        {
            var catalog = new Catalog();
            foreach (var code in new[] { "PORTAO-PAD", "PORTAO-AUTO" })
            {
                catalog.Add(code, RuleItemKind.Finished);
            }

            foreach (var code in new[] { "CHAPA-GALV", "CHAPA-PINT", "CHAPA-INOX", "PERFIL-30", "PERFIL-40", "PERFIL-50", "MOTOR-300", "MOTOR-500", "FECHADURA", "TRAVA", "TRILHO-M", "TRILHO-A" })
            {
                catalog.Add(code);
            }

            return catalog;
        }
    }

    private sealed record Outcome(DefinitionDoc Definition, List<TableDoc> Tables, ValidationBag Bag, PreparedImport Prepared, bool Assembled);

    private static ConfiguratorFile Sample() =>
        ConfiguratorFileReader.Read(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!).File!;

    private static ConfiguratorFile Parse(string json) => ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes(json)).File!;

    /// <summary>O mesmo caminho do servidor, sem banco: traduz, valida como no salvar e monta as regras com o catálogo dado.</summary>
    private static Outcome Run(ConfiguratorFile file, Catalog catalog, ImportBase? baseline = null)
    {
        var bag = new ValidationBag();
        var prepared = PortableImporter.Prepare(file, new ImportServices(Guid.CreateVersion7, catalog, code => Units.TryGetValue(code, out var id) ? id : null, new HashSet<string>()), baseline, bag);
        var context = new ValidationContext
        {
            NewId = Guid.CreateVersion7,
            Existing = prepared.Definition,
            ExistingTables = prepared.Tables.ToDictionary(t => t.Id!.Value),
            Reference = baseline?.Definition,
            ReferenceTables = baseline?.Tables.ToDictionary(t => t.Id!.Value) ?? [],
        };
        var content = DefinitionValidator.Validate(prepared.Definition, prepared.Tables, context, bag);
        var tables = content.Tables.OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var definition = content.Definition;
        var assembled = false;
        if (bag.IsEmpty)
        {
            var result = RuleAssembler.Assemble(new AssemblyInput(definition, tables, definition, catalog, new FakeConverter(1m), _ => true), bag);
            definition = result.Definition;
            assembled = true;
        }

        return new Outcome(definition, tables, bag, prepared, assembled);
    }

    // ---- leitura ----

    [Fact]
    public void O_exemplo_embarcado_le_sem_problema_e_nao_traz_formula_nem_id_de_banco()
    {
        var bytes = ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!;
        var read = ConfiguratorFileReader.Read(bytes);
        read.Refusal.Should().BeNull();
        var file = read.File!;
        (file.FormatVersion, file.EngineVersion).Should().Be((FileFormat.Current, EngineLimits.EngineVersion));
        file.Configurator!.Code.Should().Be("EXEMPLO-PORTAO");
        var text = Encoding.UTF8.GetString(bytes);
        text.Should().NotContain("\"formula\"", "o exemplo usa só regras prontas (CA 16)").And.NotContain("\"phrase\"").And.NotContain("Free");
        ConfiguratorSamples.Read("../../etc/passwd").Should().BeNull("a chave só escolhe da lista, nunca vira caminho");
    }

    [Fact]
    public void O_exemplo_cobre_todos_os_tipos_de_regra_pronta_ao_menos_uma_vez()
    {
        var file = Sample();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in file.Variables!.Cast<RuleFields>().Append(file.ProductRule!).Concat(file.Checks!)
                     .Concat(file.Lines!.SelectMany(l => new[] { l!.Item, l.Quantity, l.When }.Where(p => p is not null)).Cast<RuleFields>()))
        {
            used.Add(part?.RuleKind ?? string.Empty);
        }

        var all = RuleKindDefinitions.All.Select(k => k.Kind).Where(k => k is not "Free" and not "Always").ToHashSet();
        used.Should().BeEquivalentTo(all, "cada tipo pronto aparece ao menos uma vez e a fórmula livre nenhuma");
    }

    [Fact]
    public void Recusa_arquivo_que_nao_e_JSON_de_objeto_qualquer_que_seja_a_extensao()
    {
        foreach (var bytes in new[]
                 {
                     new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14, 0x00 }, // ZIP (xlsx é ZIP)
                     Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><x/>"),
                     Encoding.UTF8.GetBytes("[1,2,3]"),
                     Encoding.UTF8.GetBytes("   "),
                     Encoding.UTF8.GetBytes("\"texto\""),
                     [],
                 })
        {
            var read = ConfiguratorFileReader.Read(bytes);
            read.File.Should().BeNull();
            read.Refusal!.Code.Should().Be("not_json");
        }
    }

    [Fact]
    public void Recusa_acima_de_2_MB_profundidade_chave_repetida_e_campo_no_formato_errado_com_a_posicao()
    {
        ConfiguratorFileReader.Read(new byte[ConfiguratorFileLimits.MaxBytes + 1]).Refusal!.Code.Should().Be("file_too_large");

        var deep = "{\"formatVersion\":1,\"engineVersion\":1,\"x\":" + string.Concat(Enumerable.Repeat("[", 40)) + string.Concat(Enumerable.Repeat("]", 40)) + "}";
        ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes(deep)).Refusal!.Code.Should().Be("too_deep");

        var duplicated = ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes("{\"formatVersion\":1,\"engineVersion\":1,\n \"questions\":[],\"questions\":[]}")).Refusal!;
        duplicated.Code.Should().Be("duplicate_key");
        duplicated.Message.Should().Contain("repetida");

        // Chave repetida também dentro dos campos de uma regra.
        var nested = "{\"formatVersion\":1,\"engineVersion\":1,\"variables\":[{\"key\":\"a\",\"ruleParams\":{\"terms\":[],\"terms\":[]}}]}";
        ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes(nested)).Refusal!.Code.Should().Be("duplicate_key");

        var wrong = ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes("{\"formatVersion\":1,\"engineVersion\":1,\"questions\":[{\"kind\":\"Texto\"}]}")).Refusal!;
        wrong.Code.Should().Be("invalid_file");
        wrong.Location.Should().Contain("questions");
    }

    [Fact]
    public void Arquivo_de_motor_mais_novo_e_recusado_e_de_formato_mais_antigo_e_aceito_e_convertido()
    {
        var newer = ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes($"{{\"formatVersion\":1,\"engineVersion\":{EngineLimits.EngineVersion + 1}}}")).Refusal!;
        newer.Message.Should().Contain("versão mais nova do sistema");
        ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes($"{{\"formatVersion\":{FileFormat.Current + 1},\"engineVersion\":1}}")).Refusal!.Message.Should().Contain("versão mais nova do sistema");
        ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes("{\"engineVersion\":1}")).Refusal!.Code.Should().Be("format_version");
        ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes("{\"formatVersion\":0,\"engineVersion\":1}")).Refusal!.Code.Should().Be("format_version");

        // Conversor: a versão 2 (de laboratório) chama o cadastro de "cadastro"; um arquivo da versão 1 é convertido e lido como a atual.
        var upgrader = FileUpgrader.Of(2, 1, new Dictionary<int, Action<JsonObject>>
        {
            [1] = root =>
            {
                root["configurator"] = root["cadastro"]?.DeepClone();
                root.Remove("cadastro");
            },
        });
        var old = Encoding.UTF8.GetBytes("{\"formatVersion\":1,\"engineVersion\":1,\"cadastro\":{\"code\":\"VELHO\",\"name\":\"Antigo\"}}");
        var upgraded = ConfiguratorFileReader.Read(old, upgrader);
        upgraded.Refusal.Should().BeNull();
        upgraded.File!.Configurator!.Code.Should().Be("VELHO");
        ConfiguratorFileReader.Read(Encoding.UTF8.GetBytes("{\"formatVersion\":3,\"engineVersion\":1}"), upgrader).Refusal!.Code.Should().Be("newer_version");
    }

    // ---- importação ----

    [Fact]
    public void O_exemplo_importa_inteiro_sem_erro_e_calcula_o_mesmo_que_o_fixture_do_motor()
    {
        var file = Sample();
        var outcome = Run(file, Catalog.Sample());
        outcome.Bag.Fields.Should().BeEmpty(string.Join(" | ", outcome.Bag.Fields.Select(f => f.Key + ": " + f.Value[0])));
        var def = outcome.Definition;
        (def.Variables.Count, def.Lines.Count, def.Checks.Count, def.Scenarios.Count, outcome.Tables.Count).Should().Be((12, 6, 3, 3, 3));
        def.Variables.Concat<RuleFields>(def.Lines.SelectMany(l => new[] { l.Item, l.Quantity, l.When }.Where(p => p is not null)).Cast<RuleFields>())
            .Should().OnlyContain(r => !r.HasIssues && r.Formula != null && r.Phrase != null);
        def.Lines.Should().OnlyContain(l => !l.HasIssues);
        outcome.Prepared.Items.Should().OnlyContain(i => i.Situation == ItemSituation.Matched);

        // O cenário 1 do exemplo calcula a lista esperada que ele mesmo guarda, pelo motor.
        var catalog = Catalog.Sample();
        var engine = DefinitionMapper.ToEngine(def, outcome.Tables, id => catalog.Find(id)?.Info.Code);
        var check = ConfiguratorEngine.Check(engine, new Lookup(catalog));
        check.IsValid.Should().BeTrue(string.Join(" | ", check.Errors.Select(e => e.Message)));
        foreach (var scenario in def.Scenarios.Where(s => s.Expected is { Count: > 0 }))
        {
            var inputs = scenario.Answers!.ToDictionary(a => a.Key, a => Input(def.Questions.Single(q => q.Key == a.Key), a.Value), StringComparer.Ordinal);
            var result = ConfiguratorEngine.Calculate(check.Compiled!, inputs, new FakeConverter(1m)).Result;
            result.Status.Should().Be(CalculationStatus.Completed);
            var comparison = ScenarioComparer.Compare(scenario.Expected, result.Lines);
            comparison.Status.Should().Be(ScenarioStatus.Equal, $"{scenario.Name}: " + string.Join(", ", comparison.Rows.Where(r => r.Situation != ComparisonSituation.Equal).Select(r => $"{catalog.Find(r.ItemId)?.Info.Code} {r.Expected}x{r.Calculated}")));
        }
    }

    private static InputValue Input(QuestionDoc question, string value) => question.Kind switch
    {
        QuestionKind.Integer or QuestionKind.Decimal => InputValue.Of(decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture)),
        QuestionKind.Boolean => InputValue.Of(value == "true"),
        _ => InputValue.Of(value),
    };

    private sealed class Lookup(Catalog catalog) : IItemLookup
    {
        public ItemInfo? Find(string code) => catalog.FindByCode(code)?.Info;
    }

    [Fact]
    public void Importar_como_configurador_novo_gera_ids_novos_e_refaz_as_referencias_internas()
    {
        var file = Sample();
        var outcome = Run(file, Catalog.Sample());
        var fileIds = file.Questions!.Select(q => q!.Id!.Value).Concat(file.Constants!.Select(c => c!.Id!.Value)).Concat(file.Variables!.Select(v => v!.Id!.Value))
            .Concat(file.Lines!.Select(l => l!.Id!.Value)).Concat(file.Tables!.Select(t => t!.Id!.Value)).ToHashSet();
        var newIds = outcome.Definition.Questions.Select(q => q.Id!.Value).Concat(outcome.Definition.Constants.Select(c => c.Id!.Value)).Concat(outcome.Definition.Variables.Select(v => v.Id!.Value))
            .Concat(outcome.Definition.Lines.Select(l => l.Id!.Value)).Concat(outcome.Tables.Select(t => t.Id!.Value)).ToList();
        newIds.Should().OnlyHaveUniqueItems().And.NotContain(id => fileIds.Contains(id));

        // O cálculo "largura_folha" cita a pergunta "largura" pelo id novo (a frase regerada usa o rótulo, e a fórmula, a chave).
        var folha = outcome.Definition.Variables.Single(v => v.Key == "largura_folha");
        folha.Formula.Should().Be("largura / folhas");
        folha.RuleParams!.Value.GetRawText().Should().Contain(outcome.Definition.Questions.Single(q => q.Key == "largura").Id!.Value.ToString("D"));
        folha.RuleParams!.Value.GetRawText().Should().NotContain(file.Questions!.Single(q => q!.Key == "largura")!.Id!.Value.ToString("D"));
        outcome.Definition.Variables.Single(v => v.Key == "metros_perfil").RuleParams!.Value.GetRawText()
            .Should().Contain(outcome.Tables.Single(t => t.Key == "perfis").Id!.Value.ToString("D"), "o id da tabela também é refeito");
    }

    [Fact]
    public void Reimportar_o_arquivo_exportado_do_mesmo_configurador_preserva_os_ids_que_casam()
    {
        var catalog = Catalog.Sample();
        var first = Run(Sample(), catalog);
        var exported = PortableExporter.Export(new ExportSource("EXEMPLO-PORTAO", "Portão", null, "aviso", first.Definition, first.Tables,
            id => catalog.Find(id)?.Info.Code, id => Units.FirstOrDefault(u => u.Value == id).Key));
        var again = ConfiguratorFileReader.Read(JsonSerializer.SerializeToUtf8Bytes(exported, ConfiguratorFileLimits.Options)).File!;

        var second = Run(again, catalog, new ImportBase(first.Definition, first.Tables));
        second.Bag.Fields.Should().BeEmpty(string.Join(" | ", second.Bag.Fields.Select(f => f.Key + ": " + f.Value[0])));
        second.Definition.Questions.Select(q => q.Id).Should().Equal(first.Definition.Questions.Select(q => q.Id));
        second.Definition.Variables.Select(v => v.Id).Should().Equal(first.Definition.Variables.Select(v => v.Id));
        second.Definition.Lines.Select(l => l.Id).Should().Equal(first.Definition.Lines.Select(l => l.Id));
        second.Definition.Scenarios.Select(s => s.Id).Should().Equal(first.Definition.Scenarios.Select(s => s.Id));
        second.Tables.Select(t => t.Id).Should().Equal(first.Tables.Select(t => t.Id));
        second.Tables.SelectMany(t => t.Columns).Select(c => c.Id).Should().Equal(first.Tables.SelectMany(t => t.Columns).Select(c => c.Id));
        second.Definition.Variables.Select(v => v.Formula).Should().Equal(first.Definition.Variables.Select(v => v.Formula));
        second.Definition.Lines.Select(l => l.Quantity!.Formula).Should().Equal(first.Definition.Lines.Select(l => l.Quantity!.Formula));
        DefinitionHasher.Compute(second.Definition, second.Tables).Should().Be(DefinitionHasher.Compute(first.Definition, first.Tables), "ida e volta no mesmo configurador não muda o conteúdo");
    }

    [Fact]
    public void A_exportacao_nao_leva_id_de_item_nem_de_unidade_nem_validacao_nem_formula_de_regra_pronta()
    {
        var catalog = Catalog.Sample();
        var outcome = Run(Sample(), catalog);
        var constants = outcome.Definition.Constants.Select(c => c with { ValidationStatus = ValidationStatus.Validated, ValidatedAt = DateTimeOffset.UtcNow, ValidatedBy = Guid.NewGuid() }).ToList();
        var exported = PortableExporter.Export(new ExportSource("EXEMPLO-PORTAO", "Portão", null, "aviso", outcome.Definition with { Constants = constants }, outcome.Tables,
            id => catalog.Find(id)?.Info.Code, id => Units.FirstOrDefault(u => u.Value == id).Key));
        var text = Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(exported, ConfiguratorFileLimits.Options));
        foreach (var code in new[] { "PORTAO-PAD", "PERFIL-30", "TRILHO-A" })
        {
            text.Should().Contain(code);
            text.Should().NotContain(FakeItems.IdOf(code).ToString("D"), "o item sai pelo código, nunca pelo id");
        }

        foreach (var unit in Units.Values.Where(u => u != StockUnit))
        {
            text.Should().NotContain(unit.ToString("D"));
        }

        text.Should().NotContain("validatedBy").And.NotContain("validationStatus").And.NotContainEquivalentOf("\"formula\"").And.NotContainEquivalentOf("\"phrase\"").And.NotContain("\"issues\"").And.NotContain("\"unitId\"");
        text.Should().Contain("\"unitCode\": \"M2\"");
    }

    [Fact]
    public void Formula_adulterada_em_regra_pronta_e_descartada_e_a_do_gerador_vence()
    {
        var node = JsonNode.Parse(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!)!.AsObject();
        var area = node["variables"]!.AsArray().Single(v => v!["key"]!.GetValue<string>() == "area")!.AsObject();
        area["formula"] = "999999";
        area["phrase"] = "adulterada";
        area["resultType"] = "Text";
        area["issues"] = new JsonArray();
        var line = node["lines"]![0]!.AsObject();
        line["quantity"]!.AsObject()["formula"] = "ITEM(\"X\")";
        var file = Parse(node.ToJsonString());

        var outcome = Run(file, Catalog.Sample());
        outcome.Bag.Fields.Should().BeEmpty();
        var generated = outcome.Definition.Variables.Single(v => v.Key == "area");
        generated.Formula.Should().Be("largura * altura");
        generated.Phrase.Should().NotBe("adulterada");
        generated.ResultType.Should().Be("Number");
        outcome.Definition.Lines[0].Quantity!.Formula.Should().NotContain("ITEM");
    }

    [Fact]
    public void Versao_de_tipo_desconhecida_tipo_desconhecido_campo_extra_e_texto_com_aspas_sao_recusados()
    {
        JsonObject Edit(Action<JsonObject> change)
        {
            var node = JsonNode.Parse(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!)!.AsObject();
            change(node);
            return node;
        }

        ValidationBag Bag(JsonObject node) => Run(Parse(node.ToJsonString()), Catalog.Sample()).Bag;

        Bag(Edit(n => n["variables"]![0]!["ruleKindVersion"] = 99)).Fields.Keys.Should().Contain(k => k.StartsWith("variables[0]", StringComparison.Ordinal));
        Bag(Edit(n => n["variables"]![0]!["ruleKind"] = "NaoExiste")).Fields.Keys.Should().Contain(k => k.StartsWith("variables[0]", StringComparison.Ordinal));
        Bag(Edit(n => n["variables"]![0]!["ruleParams"]!["campo_novo"] = 1)).Fields.Keys.Should().Contain(k => k.StartsWith("variables[0]", StringComparison.Ordinal));
        Bag(Edit(n => n["questions"]![3]!["options"]![0]!["value"] = "Galva\"nizado")).Fields.Should().NotBeEmpty("opção com aspas é recusada");
        Bag(Edit(n => n["questions"]![0]!["label"] = "Largura\u0007")).Fields.Should().NotBeEmpty("caractere de controle é recusado");
        Bag(Edit(n => n["questions"]![0]!["campo_novo"] = 1)).Fields.Keys.Should().Contain("questions[0]");
        Bag(Edit(n => n["scenarios"]![0]!["rotulo"] = "x")).Fields.Keys.Should().Contain("scenarios[0]");
    }

    [Fact]
    public void Estoura_limite_do_motor_sobre_o_conjunto_final_e_e_recusado()
    {
        var node = JsonNode.Parse(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!)!.AsObject();
        var questions = node["questions"]!.AsArray();
        for (var i = 0; i < EngineLimits.MaxQuestions; i++)
        {
            questions.Add(JsonNode.Parse($"{{\"key\":\"extra_{i}\",\"label\":\"Extra {i}\",\"kind\":\"Integer\",\"isRequired\":false,\"answeredBy\":\"Sales\"}}"));
        }

        Run(Parse(node.ToJsonString()), Catalog.Sample()).Bag.Fields.Keys.Should().Contain("questions");
    }

    [Fact]
    public void Item_sem_par_inativo_e_de_tipo_incompativel_vao_para_o_relatorio_e_a_regra_fica_com_erro()
    {
        var catalog = new Catalog().Add("PORTAO-PAD", RuleItemKind.Finished).Add("PORTAO-AUTO", RuleItemKind.Service) // produto que não é Produto acabado
            .Add("CHAPA-GALV").Add("CHAPA-PINT").Add("CHAPA-INOX", active: false)                                    // inativo
            .Add("PERFIL-30").Add("PERFIL-40").Add("PERFIL-50").Add("MOTOR-300", RuleItemKind.Service)              // Serviço numa regra de material
            .Add("FECHADURA").Add("TRAVA").Add("TRILHO-M").Add("TRILHO-A");                                           // MOTOR-500 não existe
        var outcome = Run(Sample(), catalog);
        outcome.Bag.Fields.Should().BeEmpty(string.Join(" | ", outcome.Bag.Fields.Select(f => f.Key + ": " + f.Value[0])));
        var items = outcome.Prepared.Items.ToDictionary(i => i.Code);
        items["MOTOR-500"].Situation.Should().Be(ItemSituation.NotFound);
        items["CHAPA-INOX"].Situation.Should().Be(ItemSituation.Inactive);
        items["MOTOR-300"].Situation.Should().Be(ItemSituation.Incompatible);
        items["PORTAO-AUTO"].Situation.Should().Be(ItemSituation.Incompatible);
        items["PORTAO-PAD"].Situation.Should().Be(ItemSituation.Matched);

        items["MOTOR-500"].Uses.Should().Contain(u => u.Kind == "rule" && u.Label.Contains("Regra de material 3", StringComparison.Ordinal));
        items["CHAPA-INOX"].Uses.Should().Contain(u => u.Kind == "table" && u.Label.Contains("Chapas", StringComparison.Ordinal) && u.Label.Contains("linha 3", StringComparison.Ordinal));
        items["PORTAO-AUTO"].Uses.Should().Contain(u => u.Kind == "product");
        // A lista esperada do cenário 1 cita CHAPA-INOX e MOTOR-300: sem a lista inteira, o cenário fica só com as respostas.
        items["CHAPA-INOX"].Uses.Should().Contain(u => u.Kind == "scenario");
        outcome.Definition.Scenarios[0].Expected.Should().BeNullOrEmpty();
        outcome.Definition.Scenarios[1].Expected.Should().NotBeNullOrEmpty();

        // Referência vazia, regra "Com erro" (a liberação recusa) e a célula sem item fica "Valor não cadastrado".
        outcome.Definition.ProductRule!.HasIssues.Should().BeTrue();
        outcome.Definition.Lines[2].HasIssues.Should().BeTrue("a regra do motor cita MOTOR-500, que não existe");
        outcome.Definition.Lines[3].HasIssues.Should().BeFalse();
        outcome.Tables.Single(t => t.Key == "chapas").Rows[2][1].Should().BeNull();
        outcome.Tables.Single(t => t.Key == "chapas").Rows[0][1].Should().Be(FakeItems.IdOf("CHAPA-GALV").ToString("D"));
    }

    [Fact]
    public void Itens_escolhidos_a_mao_valem_no_lugar_do_codigo_do_arquivo()
    {
        var catalog = Catalog.Sample().Add("MEU-MOTOR");
        var chosen = new Dictionary<string, Guid> { ["MOTOR-500"] = FakeItems.IdOf("MEU-MOTOR") };
        var bag = new ValidationBag();
        var prepared = PortableImporter.Prepare(Sample(), new ImportServices(Guid.CreateVersion7, new Mapped(catalog, chosen), code => Units.GetValueOrDefault(code), new HashSet<string> { "MOTOR-500" }), null, bag);
        prepared.Items.Single(i => i.Code == "MOTOR-500").Situation.Should().Be(ItemSituation.Mapped);
        prepared.Definition.Lines[2].Item!.RuleParams!.Value.GetRawText().Should().Contain(FakeItems.IdOf("MEU-MOTOR").ToString("D"));
    }

    private sealed class Mapped(Catalog inner, Dictionary<string, Guid> chosen) : IRuleItemCatalog
    {
        public RuleItem? Find(Guid itemId) => inner.Find(itemId);

        public RuleItem? FindByCode(string code) => chosen.TryGetValue(code, out var id) ? inner.Find(id) : inner.FindByCode(code);
    }

    [Fact]
    public void Chave_travada_da_revisao_liberada_recusa_o_arquivo_que_muda_chave_ou_tipo_de_pergunta_existente()
    {
        var catalog = Catalog.Sample();
        var released = Run(Sample(), catalog);
        var exported = PortableExporter.Export(new ExportSource("X", "X", null, "aviso", released.Definition, released.Tables, id => catalog.Find(id)?.Info.Code, id => Units.FirstOrDefault(u => u.Value == id).Key));
        var node = JsonNode.Parse(JsonSerializer.SerializeToUtf8Bytes(exported, ConfiguratorFileLimits.Options))!.AsObject();
        node["questions"]![0]!["key"] = "largura_total";
        var changedKey = Run(Parse(node.ToJsonString()), catalog, new ImportBase(released.Definition, released.Tables));
        changedKey.Bag.KeyLocked.Should().BeTrue();
        changedKey.Bag.Fields.Keys.Should().Contain("questions[0].key");

        node["questions"]![0]!["key"] = "largura";
        node["questions"]![2]!["kind"] = "Decimal";
        var changedKind = Run(Parse(node.ToJsonString()), catalog, new ImportBase(released.Definition, released.Tables));
        changedKind.Bag.KeyLocked.Should().BeTrue();
        changedKind.Bag.Fields.Keys.Should().Contain("questions[2].kind");
    }

    [Fact]
    public void Id_repetido_no_arquivo_e_recusado()
    {
        var node = JsonNode.Parse(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!)!.AsObject();
        node["variables"]![1]!["id"] = node["questions"]![0]!["id"]!.GetValue<string>();
        var bag = Run(Parse(node.ToJsonString()), Catalog.Sample()).Bag;
        bag.Fields.Keys.Should().Contain("variables[1].id");
    }

    [Fact]
    public void Contagem_acima_do_limite_do_motor_e_recusada_antes_de_traduzir()
    {
        PortableImporter.OverLimit(Sample()).Should().BeNull();

        var node = JsonNode.Parse(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!)!.AsObject();
        var table = node["tables"]![0]!.AsObject();
        var columns = table["columns"]!.AsArray();
        var column = columns[0]!.ToJsonString();
        while (columns.Count <= EngineLimits.MaxColumnsPerTable)
        {
            columns.Add(JsonNode.Parse(column));
        }

        PortableImporter.OverLimit(Parse(node.ToJsonString())).Should().Contain("colunas demais");

        var rows = JsonNode.Parse(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!)!.AsObject();
        var many = rows["tables"]![0]!["rows"]!.AsArray();
        var row = many[0]!.ToJsonString();
        while (many.Count <= EngineLimits.MaxRowsPerTable)
        {
            many.Add(JsonNode.Parse(row));
        }

        PortableImporter.OverLimit(Parse(rows.ToJsonString())).Should().Contain("linhas demais");
    }

    [Fact]
    public void Codigo_de_item_longo_ou_com_caractere_de_controle_ou_bidi_e_recusado_com_caminho_e_nao_entra_no_conjunto()
    {
        var text = Encoding.UTF8.GetString(ConfiguratorSamples.Read(ConfiguratorSamples.PortaoKey)!);
        var bag = new ValidationBag();
        var codes = PortableImporter.ItemCodes(Parse(text.Replace("\"item\": \"PORTAO-PAD\"", "\"item\": \"PORTAO\u202ePAD\"", StringComparison.Ordinal)), bag);
        bag.Fields.Keys.Should().Contain("itemCodes");
        codes.Should().NotContain(c => c.Contains('‮'));

        var longBag = new ValidationBag();
        var longCodes = PortableImporter.ItemCodes(Parse(text.Replace("\"item\": \"PORTAO-PAD\"", "\"item\": \"" + new string('A', 101) + "\"", StringComparison.Ordinal)), longBag);
        longBag.Fields.Keys.Should().Contain("itemCodes");
        longCodes.Should().NotContain(c => c.Length > 100);

        var clean = new ValidationBag();
        PortableImporter.ItemCodes(Sample(), clean).Should().Contain("PORTAO-PAD");
        clean.IsEmpty.Should().BeTrue();
    }
}
