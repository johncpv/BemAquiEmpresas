using BemAqui.BuildingBlocks.Terms;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Application.Documents;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>CFG-03d: as regras puras do bloco "Especificação técnica" (texto puro e limites, "(estimado)", validação, cópia, snapshot e contagem de linhas), sem banco.</summary>
public class QuoteSpecificationRulesTests
{
    private static readonly Guid Root = Guid.NewGuid();

    private static SnapshotConfiguration Configuration(bool validated = false, params SnapshotSpecLine[] lines) => new(
        Root, "CFG-2026-0001", 1, 3, "r1", validated ? "v1" : null, validated, validated ? "Eng. Maria" : null, validated ? new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero) : null,
        validated ? "CREA 123" : null, "Aviso do tenant.", lines.Length == 0 ? [new SnapshotSpecLine("Largura", "1000", "mm", false)] : lines);

    [Fact]
    public void Texto_e_puro_sem_controle_nem_inversao_de_direcao_e_com_tamanho_limitado()
    {
        SpecificationPdf.Clean("a\u0000b‮c\r\nd\t  e", 80).Should().Be("a b c d e");
        SpecificationPdf.Clean("  {cliente} <b>**x**</b>  ", 80).Should().Be("{cliente} <b>**x**</b>", "nada é interpretado: a marcação sai como está");
        SpecificationPdf.Clean(null, 10).Should().BeEmpty();
        var long80 = SpecificationPdf.Clean(new string('x', 200), SpecificationPdf.LabelMax);
        long80.Should().HaveLength(80).And.EndWith("…");
        SpecificationPdf.Clean(new string('y', 700), SpecificationPdf.NoticeMax).Should().HaveLength(500);
        var emoji = SpecificationPdf.Clean(string.Concat(Enumerable.Repeat("😀", 100)), 10);
        emoji.Length.Should().BeLessThanOrEqualTo(10);
        char.IsHighSurrogate(emoji[^2]).Should().BeFalse("não corta um par substituto ao meio");
    }

    [Fact]
    public void Linha_de_especificacao_leva_valor_unidade_e_marca_de_estimado_e_respeita_os_limites()
    {
        var block = SpecificationPdf.Build(Configuration(false,
            new SnapshotSpecLine("Largura", "1000", "mm", false), new SnapshotSpecLine("Altura", "2100", "mm", true), new SnapshotSpecLine("Cor", "Branco", null, false),
            new SnapshotSpecLine(new string('R', 120), new string('V', 300), "x", false)));
        block.Lines.Should().StartWith(["Largura: 1000 mm", "Altura: 2100 mm (estimado)", "Cor: Branco"]);
        block.Lines[3].Should().HaveLength(80 + 2 + 120 + 2, "rótulo até 80, valor até 120");
        block.EstimateNote.Should().Be("1 medida é estimativa e será confirmada na visita técnica: Altura.");

        var plural = SpecificationPdf.Build(Configuration(false, new SnapshotSpecLine("Altura", "2100", "mm", true), new SnapshotSpecLine("Prumada", "5", "m", true)));
        plural.EstimateNote.Should().Be("2 medidas são estimativas e serão confirmadas na visita técnica: Altura, Prumada.");
        SpecificationPdf.Build(Configuration()).EstimateNote.Should().BeNull();
    }

    [Fact]
    public void Nao_validado_avisa_e_marca_o_preco_e_validado_diz_quem_quando_e_o_registro()
    {
        var subject = SpecificationPdf.Build(Configuration());
        subject.Situation.Should().Be("Especificação sujeita à validação técnica");
        subject.PriceSubjectToValidation.Should().BeTrue();

        var validated = SpecificationPdf.Build(Configuration(true));
        validated.Situation.Should().Be("Validado por Eng. Maria em 02/12/2026, registro CREA 123");
        validated.PriceSubjectToValidation.Should().BeFalse();
        validated.Notice.Should().Be("Aviso do tenant.");
        SpecificationPdf.Build(Configuration() with { ResponsibilityNotice = new string('A', 900) }).Notice.Should().HaveLength(500);
        SpecificationPdf.Build(Configuration() with { ResponsibilityNotice = "  " }).Notice.Should().BeNull();
    }

    [Fact]
    public void Linhas_do_bloco_contam_titulo_linhas_nota_situacao_e_aviso()
    {
        SpecificationPdf.Build(Configuration()).LineCount.Should().Be(1 + 1 + 0 + 1 + 1);
        SpecificationPdf.Build(Configuration(false, new SnapshotSpecLine("A", "1", null, true), new SnapshotSpecLine("B", "2", null, false))).LineCount.Should().Be(1 + 2 + 1 + 1 + 1);
    }

    private static QuoteItem Applied(string? spec = null, string? result = "r1", string? content = "c1") => new()
    {
        ConfigurationRootId = Root, AppliedConfigurationRevision = 1, ConfigurationNumber = "CFG-2026-0001", AppliedResultHash = result, AppliedContentHash = content, ConfigurationSpec = spec,
    };

    private static ConfigurationSpecification Live(string status = "Validated", string result = "r1", string? validatedHash = "c1", int revision = 1) => new(
        Root, "CFG-2026-0001", revision, 3, status, result, validatedHash, [new ConfigurationSpecSummary("Largura", "1000", "mm", false)], "Eng. Maria",
        new DateTimeOffset(2026, 12, 2, 15, 0, 0, TimeSpan.Zero), "CREA 123", "Aviso.");

    [Fact]
    public void Validado_so_quando_o_memorial_lido_e_exatamente_o_aplicado_no_item()
    {
        SpecificationPdf.Of(Applied(), Live())!.Validated.Should().BeTrue();
        SpecificationPdf.Of(Applied(), Live())!.ValidatedHash.Should().Be("c1");
        foreach (var live in new[] { Live("Suggested"), Live("Superseded"), Live(result: "outro"), Live(validatedHash: "diferente"), Live(validatedHash: null) })
        {
            var of = SpecificationPdf.Of(Applied(SpecificationPdf.SerializeCopy(Live())), live)!;
            of.Validated.Should().BeFalse();
            of.ValidatedHash.Should().BeNull("a trava permitiu aprovar sem validar: o hash validado não é inventado");
            of.ValidatedByName.Should().BeNull();
            of.ProfessionalRegister.Should().BeNull();
        }
    }

    [Fact]
    public void Leitura_viva_so_vale_com_o_hash_aplicado_igual_e_nao_nulo_senao_cai_na_copia()
    {
        var copy = SpecificationPdf.SerializeCopy(Live())!;
        var changed = Live(result: "recalculado") with { Lines = [new ConfigurationSpecSummary("Largura", "9999", "mm", false)] };
        var diverged = SpecificationPdf.Of(Applied(copy), changed)!;
        diverged.Validated.Should().BeFalse();
        diverged.Specification.Single().Value.Should().Be("1000", "vale a cópia gravada na aplicação, não o memorial recalculado");
        diverged.ResultHash.Should().Be("r1", "o snapshot grava o hash aplicado do item");

        var nullApplied = SpecificationPdf.Of(Applied(copy, result: null), Live())!;
        nullApplied.Validated.Should().BeFalse();
        nullApplied.Specification.Single().Value.Should().Be("1000");
        SpecificationPdf.Of(Applied(null, result: null), Live()).Should().BeNull("sem hash aplicado e sem cópia, não há o que mostrar");
    }

    [Fact]
    public void Copia_do_item_nunca_conta_como_validada_e_sem_copia_nem_memorial_nao_ha_bloco()
    {
        var copy = SpecificationPdf.SerializeCopy(Live())!;
        copy.Should().NotContainAny("hash", "validated", "cost", "custo", "Eng. Maria");
        var fromCopy = SpecificationPdf.Of(Applied(copy), null)!;
        fromCopy.Validated.Should().BeFalse();
        fromCopy.Specification.Should().ContainSingle().Which.Label.Should().Be("Largura");
        fromCopy.ResponsibilityNotice.Should().Be("Aviso.");

        SpecificationPdf.Of(Applied(), null).Should().BeNull("o item aplicado antes da CFG-03d não tem cópia");
        SpecificationPdf.Of(Applied("{lixo"), null).Should().BeNull();
        SpecificationPdf.Of(Applied(copy), Live(revision: 2)).Should().NotBeNull("a leitura de outra revisão cai na cópia");
        SpecificationPdf.Of(Applied(copy), Live(revision: 2))!.Validated.Should().BeFalse();
        SpecificationPdf.Of(new QuoteItem(), Live()).Should().BeNull("item comum");
        SpecificationPdf.Of(new QuoteItem { ConfigurationRootId = Root }, Live()).Should().BeNull("cópia de orçamento sem revisão aplicada");
    }

    [Fact]
    public void Texto_do_tenant_e_limpo_na_cadeia_inteira()
    {
        var live = Live() with { Lines = [new ConfigurationSpecSummary("Larg‮ura\u0007", new string('9', 400), "m\u0000m", false)], ResponsibilityNotice = "Aviso\u0000 " + new string('x', 700) };
        var of = SpecificationPdf.Of(Applied(), live)!;
        of.Specification.Single().Label.Should().Be("Larg ura");
        of.Specification.Single().Value.Should().HaveLength(120);
        of.Specification.Single().Unit.Should().Be("m m");
        of.ResponsibilityNotice.Should().HaveLength(500);
        var copy = SpecificationPdf.ReadCopy(SpecificationPdf.SerializeCopy(live))!;
        copy.ResponsibilityNotice.Should().HaveLength(500);
        copy.Lines.Single().Value.Should().HaveLength(120);
    }

    [Fact]
    public void Snapshot_sem_memorial_nao_ganha_chave_e_o_antigo_le_sem_a_especificacao()
    {
        var item = new QuoteItem { Sequence = 1, Kind = QuoteItemKind.Equipment, Description = "Portão", Quantity = 1m, UnitPrice = 10m };
        var quote = new Quote();
        var without = ContractSnapshots.Serialize(quote, "Cliente", [item], [], []);
        ContractSnapshots.Serialize(quote, "Cliente", [item], [], [], configurations: new Dictionary<Guid, SnapshotConfiguration>()).Should().Be(without, "idêntico byte a byte");
        without.Should().NotContain("configuration");
        ContractSnapshots.Read(without, false).Items.Single().Configuration.Should().BeNull();

        var withConfiguration = ContractSnapshots.Serialize(quote, "Cliente", [item], [], [], configurations: new Dictionary<Guid, SnapshotConfiguration> { [item.Id] = Configuration(true) });
        withConfiguration.Should().Contain("\"configuration\":{");
        var read = ContractSnapshots.Read(withConfiguration, withCost: false);
        read.Items.Single().Configuration!.RootId.Should().Be(Root, "CA 13: sem custo, a especificação continua vindo");
        read.Items.Single().UnitCost.Should().BeNull();
    }

    [Fact]
    public void Contagem_de_linhas_do_contrato_inclui_o_bloco_e_respeita_o_teto()
    {
        static ContractDetail Detail(IReadOnlyList<SnapshotItem> items) => new(
            Guid.NewGuid(), "CTR-1", ContractStatus.Active, Guid.NewGuid(), "Cliente", null, 10m, new DateOnly(2026, 12, 2), Guid.NewGuid(), null, Guid.NewGuid(), "ORC-1", 0, null, null, null,
            DateTimeOffset.UtcNow, [], new ContractSnapshot("v1", "ORC-1", 0, new SnapshotParty(Guid.NewGuid(), "Cliente"), null, null, "Markup", items, [], 10m, null, null), 0, 1);

        var plain = new SnapshotItem(1, "Equipment", null, "Portão", 1m, 10m, 10m, null, null);
        var configured = plain with { Configuration = Configuration() };
        ContractPdf.Lines(Detail([plain]), 0).Should().Be(1);
        ContractPdf.Lines(Detail([configured]), 0).Should().Be(1 + SpecificationPdf.Build(Configuration()).LineCount);
        ContractPdf.Lines(Detail(Enumerable.Range(0, 80).Select(_ => configured).ToList()), 0).Should().BeGreaterThan(ContractPdf.MaxLines, "o bloco conta para o teto de 300");
    }

    [Fact]
    public void Lista_de_campos_dos_termos_nao_ganha_campo_de_especificacao()
    {
        foreach (var type in TermsDocumentTypes.All)
        {
            type.FieldCodes.Should().NotContain(c => c.Contains("especific", StringComparison.OrdinalIgnoreCase) || c.StartsWith("config", StringComparison.OrdinalIgnoreCase), type.Code);
        }

        TermsDocumentTypes.Find(TermsDocumentTypes.Quote)!.FieldCodes.Should().BeEquivalentTo(["cliente", "cnpj", "empresa", "valor", "marcos", "mensalidade", "fidelidade", "validade", "prazo_entrega"]);
    }

    [Fact]
    public void Snapshot_vazio_do_contrato_externo_e_lido_sem_erro()
    {
        // INT-07b: o contrato externo não tem orçamento e guarda "{}"; a tela do contrato (sem projects.view_cost) quebrava em ContractSnapshots.Read.
        var snapshot = ContractSnapshots.Read("{}", withCost: false);
        snapshot.Items.Should().BeEmpty();
        snapshot.Milestones.Should().BeEmpty();
        snapshot.ExecutionKind.Should().Be("Fabrication");
        ContractSnapshots.Read("{}", withCost: true).Items.Should().BeEmpty();
    }
}
