using BemAqui.BuildingBlocks.Help;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Pdf;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>
/// ITG-06, roteiro em PDF: texto dos passos da ajuda com os termos do perfil, situação de hoje com a data anotada, Marque/Não marque, texto de cobrança só
/// quando o prazo pede, nome do arquivo sanitizado e o PDF sem contato da empresa, sem quem baixou e sem nada além do que o cartão traz.
/// </summary>
public class IntegrationRoadmapTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 13, 5, 0, TimeSpan.Zero);

    private static HelpDocument Help() => new("configuracoes-integracoes-inter", "Banco Inter", "/app/x", null, true, "settings",
    [
        new HelpSection("Passos na Central", "- Integração pedida no **Internet Banking**.\n- Aprovação do banco.\n- Conta da {{area.factory|fábrica}} cadastrada."),
        new HelpSection("Marque no Inter", "- **Cobrança**: Emitir.\n- `Extrato`: Consultar."),
        new HelpSection("Não marque no Inter", "- **Pagamentos**."),
        new HelpSection("Internet Banking do Inter", "Peça no [Internet Banking](https://exemplo.test/)."),
        new HelpSection("Texto para cobrar o Inter", "Em __/__/____ pedimos a integração."),
    ]);

    private static IntegrationStepState[] Steps(bool chase) =>
    [
        new("bank_request", IntegrationStepOrigin.Outside, true, new DateOnly(2026, 11, 20)),
        new("bank_approval", IntegrationStepOrigin.Outside, false, Wait: new IntegrationStepWait(20, 30, chase, false)),
        new("account", IntegrationStepOrigin.Data, true, Who: "o suporte", Pending: 2, Note: "Situação da fonte."),
    ];

    private static IntegrationCard Card(IntegrationStepState[] steps, IReadOnlyList<IntegrationItem> items) =>
        new("inter", "finance", "Banco Inter", "/app/x", "configuracoes-integracoes-inter", IntegrationCardState.Ready, IntegrationTone.Info, "Aguardando o Inter",
            "Pedido ao Inter há 20 dias úteis.", "1 conta", null, steps, items, []);

    [Fact]
    public void Passos_com_o_texto_da_ajuda_a_situacao_e_os_detalhes()
    {
        var help = IntegrationRoadmapRules.Localize(Help(), new Dictionary<string, string>(StringComparer.Ordinal) { ["area.factory"] = "Retaguarda" });

        var steps = IntegrationRoadmapRules.Steps(Steps(chase: false), help);

        steps.Select(s => s.Text).Should().Equal("Integração pedida no Internet Banking.", "Aprovação do banco.", "Conta da retaguarda cadastrada.");
        steps[0].Situation.Should().Be("Feito em 20/11/2026");
        steps[1].Situation.Should().Be("A fazer (fora do sistema)");
        steps[1].Details.Should().ContainSingle().Which.Should().Contain("20 dias úteis").And.Contain("até 30");
        steps[2].Details.Should().Equal("Quem faz: o suporte.", "Faltam 2 itens.", "Situação da fonte.");
        IntegrationRoadmapRules.Steps(Steps(false), null)[0].Text.Should().Be("bank_request", "sem a ajuda, o código fica no lugar");
    }

    [Fact]
    public void Marque_nao_marque_e_cobranca_so_com_o_prazo_pedindo()
    {
        var card = Card(Steps(chase: true), []);

        var model = IntegrationRoadmapRules.Model(card, null, Help(), false, Now);

        model.Mark.Should().Equal("Cobrança: Emitir.", "Extrato: Consultar.");
        model.DontMark.Should().Equal("Pagamentos.");
        model.ChaseText.Should().Be("Em 20/11/2026 pedimos a integração.");
        IntegrationRoadmapRules.Model(Card(Steps(chase: false), []), null, Help(), false, Now).ChaseText.Should().BeNull();
        IntegrationRoadmapRules.Plain("[Internet Banking](https://exemplo.test/)").Should().Be("Internet Banking (https://exemplo.test/)");
    }

    [Fact]
    public void Conta_do_Inter_usa_a_linha_do_cartao()
    {
        var account = Guid.NewGuid();
        var item = new IntegrationItem("Conta Principal", IntegrationTone.Ok, "Produção", "Funcionando.", "/app/x", Steps(false), account,
            [new IntegrationFact("certificate_not_after", "Certificado válido até", new DateTimeOffset(2027, 3, 1, 2, 0, 0, TimeSpan.Zero))]);

        var model = IntegrationRoadmapRules.Model(Card([], [item]), item, Help(), false, Now);

        model.Subject.Should().Be("Conta Principal");
        model.Label.Should().Be("Produção");
        model.NextStep.Should().Be("Funcionando.");
        model.Steps.Should().HaveCount(3);
        model.Facts.Should().ContainSingle().Which.Should().Be(("Certificado válido até", "28/02/2027"), "a data é a de São Paulo");
    }

    [Theory]
    [InlineData("inter", "Conta Ação/PJ \"x\"\r\n", "roteiro-inter-conta-acao-pj-x-2026-12-18.pdf")]
    [InlineData("fiscal", null, "roteiro-fiscal-2026-12-18.pdf")]
    [InlineData("inter", "../..", "roteiro-inter-2026-12-18.pdf")]
    public void Nome_do_arquivo_sanitizado(string key, string? subject, string expected) =>
        IntegrationRoadmapRules.FileName(key, subject, new DateOnly(2026, 12, 18)).Should().Be(expected);

    [Fact]
    public async Task Pdf_sem_contato_da_empresa_e_sem_quem_baixou_com_a_data_de_Sao_Paulo()
    {
        var frame = new PdfFrame(new PdfCompany("Empresa Teste", "Empresa Teste Ltda", "11.222.333/0001-81", "Rua A, 1", "(11) 99999-0000 · contato@empresa.test", null, true),
            "Fulana Baixou", Now);
        var model = IntegrationRoadmapRules.Model(Card(Steps(chase: true), []), null, Help(), false, Now);

        var pdf = await new QuestPdfRenderer().RenderAsync(new IntegrationRoadmapDocument(IntegrationRoadmapRules.SafeFrame(frame), model));

        var text = PdfFrameTests.Text(pdf, out _);
        text.Should().Contain("EmpresaTesteLtda").And.Contain("Roteirodeintegração:BancoInter").And.Contain("18/12/202610:05")
            .And.Contain("Integraçãopedidano").And.Contain("Feitoem20/11/2026").And.Contain("Nãomarque").And.Contain("Em20/11/2026pedimos");
        text.Should().NotContain("99999").And.NotContain("contato@").And.NotContain("Fulana");
    }
}
