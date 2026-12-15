using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-03a, regras puras do memorial: estimativas (S-7), hash validado (S-3), ajuste de linha, o que impede validar e as transições.</summary>
public class MemorialRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static QuestionDoc Question(string key, AnsweredBy by, string? defaultValue) =>
        new(null, key, key, QuestionKind.Decimal, "mm", false, null, null, null, defaultValue, null, by, false, true, false, null);

    private static readonly Guid RevisionId = Guid.CreateVersion7();

    private static Configuration Memorial(IReadOnlyList<AnswerDoc>? inputs = null, bool withProduct = true, PendingKind productPending = PendingKind.None, bool blocked = false, int notes = 0)
    {
        var c = new Configuration { RootId = Guid.CreateVersion7(), Number = "CFG-2026-0001", ConfiguratorId = Guid.CreateVersion7(), Origin = ConfigurationOrigin.Standalone, CreatedAt = Now };
        c.ApplyCalculation(new MemorialCalculation(RevisionId, 1, "abc", 1, inputs ?? [new AnswerDoc("largura_mm", InputKind.Number, "1000")], [], "[]", "[]", "{}", "[]", notes,
            withProduct ? Guid.CreateVersion7() : null, productPending, null, [], blocked, "hash"), Now, null);
        return c;
    }

    private static ConfigurationLine RuleLine(Guid configurationId, int sequence, decimal? quantity = 10m, PendingKind pending = PendingKind.None) =>
        ConfigurationLine.FromRule(configurationId, new MaterialLine(sequence, null, Guid.CreateVersion7(), "X", quantity, Guid.CreateVersion7(), 0m, pending, null, null, []), pending == PendingKind.None ? null : "Medir no local");

    [Fact]
    public void Estimativa_so_preenche_pergunta_de_Engenharia_com_valor_inicial_nao_informada()
    {
        var definition = DefinitionDoc.Empty with
        {
            Questions = [Question("largura_mm", AnsweredBy.Sales, "1000"), Question("altura_mm", AnsweredBy.Engineering, "2100"), Question("vao_mm", AnsweredBy.Engineering, null)],
        };

        var (inputs, estimated) = MemorialRules.FillEstimates(definition, new Dictionary<string, InputValue> { ["largura_mm"] = InputValue.Of(1200m) });
        estimated.Should().Equal("altura_mm");
        inputs["altura_mm"].Number.Should().Be(2100m);
        inputs.Should().NotContainKey("vao_mm");
        inputs["largura_mm"].Number.Should().Be(1200m);

        var (_, informed) = MemorialRules.FillEstimates(definition, new Dictionary<string, InputValue> { ["altura_mm"] = InputValue.Of(2000m) });
        informed.Should().BeEmpty("informar a medida tira a marca de estimado");

        // As estimativas não voltam como resposta: são preenchidas de novo pelo valor inicial vigente.
        var docs = MemorialRules.ToDocs(inputs);
        MemorialRules.FromDocs(docs, estimated).Should().ContainKey("largura_mm").And.NotContainKey("altura_mm");
    }

    [Fact]
    public void Hash_validado_e_estavel_normaliza_numero_e_muda_com_ajuste()
    {
        var a = Memorial([new AnswerDoc("largura_mm", InputKind.Number, "1000.0")]);
        var lines = new[] { RuleLine(a.Id, 1), RuleLine(a.Id, 2) };
        var first = MemorialRules.ValidatedHash(a, lines);
        first.Should().HaveLength(64).And.Be(MemorialRules.ValidatedHash(a, lines.Reverse()));

        // 1000.0 e 1000.00 dão o mesmo hash (número normalizado), com o mesmo produto.
        var product = a.ProductItemId;
        a.ApplyCalculation(new MemorialCalculation(RevisionId, 1, "abc", 1, [new AnswerDoc("largura_mm", InputKind.Number, "1000.00")], [], "[]", "[]", "{}", "[]", 0,
            product, PendingKind.None, null, [], false, "hash"), Now, null);
        MemorialRules.ValidatedHash(a, lines).Should().Be(first);
        a.ApplyCalculation(new MemorialCalculation(RevisionId, 1, "abc", 1, [new AnswerDoc("largura_mm", InputKind.Number, "1001")], [], "[]", "[]", "{}", "[]", 0,
            product, PendingKind.None, null, [], false, "hash"), Now, null);
        MemorialRules.ValidatedHash(a, lines).Should().NotBe(first);
        a.ApplyCalculation(new MemorialCalculation(RevisionId, 1, "abc", 1, [new AnswerDoc("largura_mm", InputKind.Number, "1000")], [], "[]", "[]", "{}", "[]", 0,
            product, PendingKind.None, null, [], false, "hash"), Now, null);

        lines[0].Adjust(lines[0].ItemId!.Value, 12m, lines[0].UnitId!.Value, "Perda");
        MemorialRules.ValidatedHash(a, lines).Should().NotBe(first);
    }

    [Fact]
    public void Hash_validado_amarra_a_raiz_e_a_revisao_do_memorial()
    {
        // M2: o mesmo conteúdo em outro memorial (outra raiz) ou em outra revisão da mesma raiz dá outro hash.
        var a = Memorial();
        var lines = new[] { RuleLine(a.Id, 1) };
        var hash = MemorialRules.ValidatedHash(a, lines);
        var other = Memorial();
        other.ApplyCalculation(new MemorialCalculation(RevisionId, 1, "abc", 1, [new AnswerDoc("largura_mm", InputKind.Number, "1000")], [], "[]", "[]", "{}", "[]", 0,
            a.ProductItemId, PendingKind.None, null, [], false, "hash"), Now, null);
        MemorialRules.ValidatedHash(other, lines).Should().NotBe(hash, "outra raiz");

        a.Recount(lines);
        a.Validate(hash, null, null, Now, null);
        var next = a.Revise(1, Now, null);
        next.ApplyCalculation(new MemorialCalculation(RevisionId, 1, "abc", 1, [new AnswerDoc("largura_mm", InputKind.Number, "1000")], [], "[]", "[]", "{}", "[]", 0,
            a.ProductItemId, PendingKind.None, null, [], false, "hash"), Now, null);
        MemorialRules.ValidatedHash(next, lines).Should().NotBe(hash, "outra revisão da mesma raiz");
    }

    [Fact]
    public void Texto_sem_explicacao_tira_as_chaves_das_marcas()
    {
        MemorialRules.Plain("A largura {largura_mm} passa de {folga}.").Should().Be("A largura … passa de ….");
        MemorialRules.Plain("Sem marca").Should().Be("Sem marca");
        MemorialRules.Plain("  ").Should().Be("Verificação");
        MemorialRules.Plain("chave aberta {sem fim").Should().Be("chave aberta {sem fim");
    }

    [Fact]
    public void Ajuste_guarda_o_original_uma_vez_e_resolve_a_pendencia()
    {
        var c = Memorial();
        var line = RuleLine(c.Id, 1, null, PendingKind.Consult);
        var item = Guid.CreateVersion7();
        line.Adjust(item, 5m, Guid.CreateVersion7(), "Medido");
        line.Adjust(item, 6m, Guid.CreateVersion7(), "Medido de novo");
        line.OriginalQuantity.Should().BeNull();
        line.OriginalPending.Should().Be(PendingKind.Consult);
        line.Pending.Should().Be(PendingKind.None);
        line.Quantity.Should().Be(6m);
        line.IsAdjusted.Should().BeTrue();

        var act = () => line.Adjust(item, 0m, Guid.CreateVersion7(), "x");
        act.Should().Throw<ArgumentOutOfRangeException>();
        var noReason = () => line.Remove(" ");
        noReason.Should().Throw<ArgumentException>();

        var manual = ConfigurationLine.Manual(c.Id, 9, null, item, 1m, Guid.CreateVersion7(), "Reserva");
        manual.Adjust(item, 2m, Guid.CreateVersion7(), "Duas");
        manual.OriginalQuantity.Should().BeNull("linha manual não tem calculado");
    }

    [Fact]
    public void Impede_validar_por_regras_bloqueio_produto_linha_e_calculo_mas_alerta_nao()
    {
        var clean = Memorial();
        var warn = new ConfigurationCheck { ConfigurationId = clean.Id, CheckId = Guid.NewGuid(), Severity = CheckSeverity.Warn, State = CheckState.Failed, Label = "Reforço" };
        MemorialRules.Issues(clean, [RuleLine(clean.Id, 1)], [warn], rulesOutdated: false, notePendings: 0).Should().BeEmpty();

        var c = Memorial(withProduct: false, productPending: PendingKind.Consult);
        var block = new ConfigurationCheck { ConfigurationId = c.Id, CheckId = Guid.NewGuid(), Severity = CheckSeverity.Block, State = CheckState.Failed, Label = "Largura" };
        var pending = RuleLine(c.Id, 2, null, PendingKind.Consult);
        var removed = RuleLine(c.Id, 3, null, PendingKind.ToDefine);
        removed.Remove("Não usa");
        var issues = MemorialRules.Issues(c, [pending, removed], [block, warn], rulesOutdated: true, notePendings: 2);
        issues.Select(i => i.Kind).Should().Equal("outdated", "blocked", "product", "line", "calculation");
        issues.Single(i => i.Kind == "line").LineId.Should().Be(pending.Id);
    }

    [Fact]
    public void Transicoes_validado_e_imutavel_revisao_e_substituicao()
    {
        var c = Memorial();
        c.Recount([RuleLine(c.Id, 1)]);
        c.HasPending.Should().BeFalse();
        c.Validate("h", "ok", new string('R', 60), Now, null);
        c.Status.Should().Be(ConfigurationStatus.Validated);
        c.ResponsibleRegister.Should().HaveLength(Configuration.RegisterMax);

        var mutate = () => c.RequestValidation(Now, null);
        mutate.Should().Throw<InvalidOperationException>();
        var cancel = () => c.Cancel("x", Now, null);
        cancel.Should().Throw<InvalidOperationException>();

        var next = c.Revise(1, Now, null);
        next.RootId.Should().Be(c.RootId);
        next.Number.Should().Be(c.Number);
        next.Revision.Should().Be(1);
        next.IsCurrent.Should().BeFalse();
        next.ParentConfigurationId.Should().Be(c.Id);
        next.Status.Should().Be(ConfigurationStatus.Suggested);
        c.Revise(3, Now, null).Revision.Should().Be(3, "I-1: a próxima revisão vem da raiz (maior + 1), não do validado + 1");
        var backwards = () => c.Revise(0, Now, null);
        backwards.Should().Throw<ArgumentOutOfRangeException>();

        c.Supersede(Now, null);
        c.Status.Should().Be(ConfigurationStatus.Superseded);
        c.IsCurrent.Should().BeFalse();
        var again = () => c.Supersede(Now, null);
        again.Should().Throw<InvalidOperationException>();
    }
}
