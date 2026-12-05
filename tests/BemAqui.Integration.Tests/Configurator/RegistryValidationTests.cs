using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;
using static BemAqui.Integration.Tests.Configurator.RegistryLab;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01b CA 8, 9, 11 a 18: validação e normalização das perguntas e das constantes técnicas no domínio, antes de gravar.</summary>
public class RegistryValidationTests
{
    private static readonly JsonSerializerOptions Opts = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    [Fact]
    public void Pergunta_nova_recebe_id_no_servidor_e_o_texto_sai_normalizado_em_NFC()
    {
        var decomposed = "Largura do vâo"; // "vão" com til combinante: a letra e o acento separados
        var (content, bag) = Validate(Doc([Number("largura_mm", decomposed)]));

        bag.IsEmpty.Should().BeTrue(bag.First);
        var question = content.Definition.Questions.Single();
        question.Id.Should().NotBeNull().And.NotBe(Guid.Empty);
        question.Label.Should().Be(decomposed.Normalize(System.Text.NormalizationForm.FormC));
        question.Label.Should().NotBe(decomposed);
    }

    [Fact]
    public void Id_desconhecido_e_recusado_e_id_conhecido_e_preservado()
    {
        var known = Guid.CreateVersion7();
        var existing = Doc([Number("largura_mm", "Largura", id: known)]);

        var kept = Validate(Doc([Number("largura_mm", "Largura útil", id: known)]), context: Context(existing));
        kept.Bag.IsEmpty.Should().BeTrue();
        kept.Content.Definition.Questions.Single().Id.Should().Be(known);

        var unknown = Validate(Doc([Number("largura_mm", "Largura", id: Guid.CreateVersion7())]), context: Context(existing));
        unknown.Bag.Fields.Should().ContainKey("questions[0].id");

        var repeated = Validate(Doc([Number("a", "A", id: known), Number("b", "B", id: known)]), context: Context(existing));
        repeated.Bag.Fields.Should().ContainKey("questions[1].id");
    }

    [Theory]
    [InlineData("Largura")]
    [InlineData("1largura")]
    [InlineData("largura mm")]
    [InlineData("")]
    public void Chave_fora_do_formato_e_recusada_no_campo(string key)
    {
        var (_, bag) = Validate(Doc([Number(key, "Largura")]));
        bag.Fields.Should().ContainKey("questions[0].key");
    }

    [Fact]
    public void Chave_repetida_entre_pergunta_e_constante_tecnica_e_recusada()
    {
        var (_, bag) = Validate(Doc([Number("folga", "Folga")], [Constant("folga", "Folga", 2m)]));
        bag.Fields.Should().ContainKey("constants[0].key");
    }

    [Fact]
    public void Minimo_maior_que_o_maximo_e_valor_inicial_fora_da_faixa_sao_recusados()
    {
        Validate(Doc([Number("a", "A", min: 10, max: 5)])).Bag.Fields.Should().ContainKey("questions[0].min");
        Validate(Doc([Number("a", "A", min: 1, max: 5, initial: "9")])).Bag.Fields.Should().ContainKey("questions[0].defaultValue");
        Validate(Doc([Number("a", "A", QuestionKind.Integer, initial: "2,5")])).Bag.Fields.Should().ContainKey("questions[0].defaultValue");
        var ok = Validate(Doc([Number("a", "A", min: 1, max: 5, initial: "2,50")]));
        ok.Bag.IsEmpty.Should().BeTrue();
        ok.Content.Definition.Questions.Single().DefaultValue.Should().Be("2.5", "o valor inicial é guardado no formato invariável");
    }

    [Fact]
    public void Opcao_repetida_sem_opcao_e_valor_inicial_fora_das_opcoes_sao_recusados_e_a_comparacao_ignora_caixa_e_forma_unicode()
    {
        Validate(Doc([Choice("cor", "Cor", ["Preto", "preto"])])).Bag.Fields.Should().ContainKey("questions[0].options[1].value");
        Validate(Doc([Choice("cor", "Cor", [])])).Bag.Fields.Should().ContainKey("questions[0].options");
        Validate(Doc([Choice("cor", "Cor", ["Preto"], initial: "Azul")])).Bag.Fields.Should().ContainKey("questions[0].defaultValue");

        // "é" de um jeito e de outro é a mesma opção (B9 da CFG-01a).
        Validate(Doc([Choice("tipo", "Tipo", ["Elétrico", "Elétrico"])])).Bag.Fields.Should().ContainKey("questions[0].options[1].value");
        var initial = Validate(Doc([Choice("tipo", "Tipo", ["Elétrico", "Manual"], initial: "elétrico")]));
        initial.Bag.IsEmpty.Should().BeTrue(initial.Bag.First);
        initial.Content.Definition.Questions.Single().DefaultValue.Should().Be("Elétrico");
    }

    [Theory]
    [InlineData("Aço \"inox\"")]
    [InlineData("linha1\nlinha2")]
    [InlineData("a‮b")]
    [InlineData("a\u0000b")]
    public void Aspas_quebra_de_linha_e_caractere_de_controle_sao_recusados_em_opcao_rotulo_e_observacao(string text)
    {
        Validate(Doc([Choice("cor", "Cor", [text])])).Bag.Fields.Should().ContainKey("questions[0].options[0].value");
        Validate(Doc([Number("a", text)])).Bag.Fields.Should().ContainKey("questions[0].label");
        var constant = Validate(Doc(constants: [Constant("k", "K", 1m) with { Notes = text }]));
        constant.Bag.Fields.Should().ContainKey("constants[0].notes");
    }

    [Fact]
    public void Limites_de_tamanho_de_texto_e_de_quantidade_sao_conferidos()
    {
        Validate(Doc([Number("a", new string('x', 81))])).Bag.Fields.Should().ContainKey("questions[0].label");
        Validate(Doc([Number("a", "A") with { UnitLabel = new string('u', 13) }])).Bag.Fields.Should().ContainKey("questions[0].unitLabel");
        var many = Doc(Enumerable.Range(0, EngineLimits.MaxQuestions + 1).Select(i => Number("p" + i, "P" + i)));
        Validate(many).Bag.Fields.Should().ContainKey("questions");
        var tooMany = Doc(constants: Enumerable.Range(0, EngineLimits.MaxConstants + 1).Select(i => Constant("c" + i, "C" + i, 1m)));
        Validate(tooMany).Bag.Fields.Should().ContainKey("constants");
    }

    [Fact]
    public void Campo_desconhecido_e_versao_de_documento_desconhecida_sao_recusados()
    {
        var json = """{"schemaVersion":1,"questions":[{"key":"a","label":"A","kind":"Decimal","isRequired":true,"answeredBy":"Sales","inSpecification":true,"campoNovo":1}],"constants":[],"xpto":true}""";
        var doc = JsonSerializer.Deserialize<DefinitionDoc>(json, Opts)!;
        var (_, bag) = Validate(doc);
        bag.Fields.Keys.Should().Contain(["definition", "questions[0]"]);

        Validate(Doc() with { SchemaVersion = DefinitionDoc.CurrentSchemaVersion + 1 }).Bag.Fields.Should().ContainKey("definition.schemaVersion");
    }

    [Fact]
    public void Chave_e_tipo_da_pergunta_liberada_ficam_travados_mas_rotulo_e_faixa_mudam()
    {
        var id = Guid.CreateVersion7();
        var released = Doc([Number("largura_mm", "Largura", id: id, min: 1, max: 10)], [Constant("folga", "Folga", 2m, Guid.CreateVersion7())]);
        var context = Context(released, released);

        var renamedKey = Validate(Doc([Number("largura", "Largura", id: id)], released.Constants), context: context);
        renamedKey.Bag.Fields.Should().ContainKey("questions[0].key");
        renamedKey.Bag.KeyLocked.Should().BeTrue();

        var otherType = Validate(Doc([Number("largura_mm", "Largura", QuestionKind.Integer, id)], released.Constants), context: context);
        otherType.Bag.Fields.Should().ContainKey("questions[0].kind");
        otherType.Bag.KeyLocked.Should().BeTrue();

        var constantKey = Validate(Doc(released.Questions, [Constant("folga_nova", "Folga", 2m, released.Constants[0].Id)]), context: context);
        constantKey.Bag.Fields.Should().ContainKey("constants[0].key");

        var free = Validate(Doc([Number("largura_mm", "Largura útil", id: id, min: 2, max: 20)], released.Constants), context: context);
        free.Bag.IsEmpty.Should().BeTrue(free.Bag.First);

        // Pergunta nova (que não existia na liberada) escolhe a chave livremente; excluir é permitido.
        Validate(Doc([Number("nova_chave", "Nova")]), context: context).Bag.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Constante_nova_ou_com_valor_mudado_fica_A_validar_e_valor_igual_guarda_a_validacao()
    {
        var id = Guid.CreateVersion7();
        var by = Guid.CreateVersion7();
        var at = DateTimeOffset.UtcNow;
        var existing = Doc(constants: [Constant("folga", "Folga", 2m, id) with { ValidationStatus = ValidationStatus.Validated, ValidatedAt = at, ValidatedBy = by }]);

        var same = Validate(Doc(constants: [Constant("folga", "Folga útil", 2.00m, id)]), context: Context(existing));
        same.Content.Definition.Constants.Single().Should().Match<ConstantDoc>(c => c.ValidationStatus == ValidationStatus.Validated && c.ValidatedBy == by && c.ValidatedAt == at);

        var changed = Validate(Doc(constants: [Constant("folga", "Folga", 2.5m, id)]), context: Context(existing));
        changed.Content.Definition.Constants.Single().Should().Match<ConstantDoc>(c => c.ValidationStatus == ValidationStatus.ToValidate && c.ValidatedBy == null);

        // O que o cliente manda como "validado" é ignorado: quem decide é o servidor.
        var forged = Validate(Doc(constants: [Constant("nova", "Nova", 1m) with { ValidationStatus = ValidationStatus.Validated, ValidatedBy = by }]));
        forged.Content.Definition.Constants.Single().ValidationStatus.Should().Be(ValidationStatus.ToValidate);
    }

    [Fact]
    public void Constante_aceita_vazio_ate_seis_casas_e_recusa_mais_casas_e_numero_gigante()
    {
        Validate(Doc(constants: [Constant("k", "K", null)])).Bag.IsEmpty.Should().BeTrue();
        Validate(Doc(constants: [Constant("k", "K", 0.123456m)])).Bag.IsEmpty.Should().BeTrue();
        Validate(Doc(constants: [Constant("k", "K", 0.1234567m)])).Bag.Fields.Should().ContainKey("constants[0].value");
        Validate(Doc(constants: [Constant("k", "K", 1_000_000_000_000m)])).Bag.Fields.Should().ContainKey("constants[0].value");
    }

    [Fact]
    public void Constante_validada_volta_a_validar_quando_muda_a_chave_a_unidade_ou_trocam_as_chaves()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var by = Guid.CreateVersion7();
        var at = DateTimeOffset.UtcNow;
        ConstantDoc Valid(string key, decimal value, Guid id) => Constant(key, key, value, id) with { ValidationStatus = ValidationStatus.Validated, ValidatedAt = at, ValidatedBy = by };
        var existing = Doc(constants: [Valid("folga", 2m, a), Valid("perda", 3m, b)]);

        var swapped = Validate(Doc(constants: [Constant("perda", "perda", 2m, a), Constant("folga", "folga", 3m, b)]), context: Context(existing));
        swapped.Content.Definition.Constants.Should().OnlyContain(c => c.ValidationStatus == ValidationStatus.ToValidate, "trocar as chaves entre constantes de mesmo valor não herda a validação");

        var renamed = Validate(Doc(constants: [Constant("folga_nova", "folga", 2m, a)]), context: Context(existing));
        renamed.Content.Definition.Constants.Single().ValidationStatus.Should().Be(ValidationStatus.ToValidate);

        var otherUnit = Validate(Doc(constants: [Constant("folga", "folga", 2m, a) with { UnitLabel = "m" }]), context: Context(existing));
        otherUnit.Content.Definition.Constants.Single().ValidationStatus.Should().Be(ValidationStatus.ToValidate);

        var same = Validate(Doc(constants: [Constant("folga", "Rótulo novo", 2m, a)]), context: Context(existing));
        same.Content.Definition.Constants.Single().ValidationStatus.Should().Be(ValidationStatus.Validated, "só rótulo mudou");
    }

    [Fact]
    public void Pergunta_nova_com_a_chave_de_uma_liberada_e_tipo_diferente_da_key_locked()
    {
        var released = Doc([Number("largura_mm", "Largura", id: Guid.CreateVersion7())]);
        var context = Context(released, released);

        var otherType = Validate(Doc([Number("largura_mm", "Largura", QuestionKind.Integer)]), context: context);
        otherType.Bag.KeyLocked.Should().BeTrue();
        otherType.Bag.Fields.Should().ContainKey("questions[0].kind");

        Validate(Doc([Number("largura_mm", "Largura")]), context: context).Bag.KeyLocked.Should().BeFalse("mesmo tipo é só uma pergunta nova");
    }
}
