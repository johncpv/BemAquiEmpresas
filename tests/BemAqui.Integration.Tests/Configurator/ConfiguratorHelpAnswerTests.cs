using BemAqui.BuildingBlocks.Help;
using BemAqui.Identity.Application.Ai;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-E2 CA 8: o "Pergunte ao BemAqui" acha, nas ajudas reais do repositório, a fonte certa para uma pergunta de conferência por fluxo da Entrega 2.
/// A busca é a mesma da rota (<see cref="HelpSearch"/>), sem tela atual (o pior caso); a fonte esperada precisa estar entre os trechos citados na resposta
/// sem IA (os três primeiros). Com IA, a resposta só vale citando um desses trechos (FND-15), então a fonte é a mesma.
/// </summary>
public class ConfiguratorHelpAnswerTests
{
    private const int CitedSnippets = 3;

    private static readonly Lazy<IReadOnlyList<HelpDocument>> Documents = new(() =>
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "Ajuda")))
        {
            folder = folder.Parent;
        }

        folder.Should().NotBeNull();
        return Directory.GetFiles(Path.Combine(folder!.FullName, "Ajuda"), "*.md")
            .Select(f => HelpCatalog.Parse(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f)))
            .ToList();
    });

    [Theory]
    [InlineData("Como promover um cenário do Simular a caso de teste?", "configurador-modelo-casos-de-teste")]
    [InlineData("Como comparar a revisão do configurador com a anterior?", "configurador-modelo-revisoes")]
    [InlineData("Onde quem valida vê os memoriais a validar na Minha pauta?", "configurador-memoriais")]
    [InlineData("Como revisar o memorial depois da visita técnica quando a mudança pede aditivo?", "configurador-memorial")]
    [InlineData("Na OS, de onde vem o checklist Conforme contrato da etapa de qualidade?", "fab-qualidade-etapa", "producao-os")]
    [InlineData("Como marcar vários itens como fabricado de uma vez, avisando quem compra?", "estoque-itens")]
    public void Pergunta_de_conferencia_cita_a_ajuda_do_fluxo(string question, params string[] expectedKeys)
    {
        var hits = HelpSearch.Find(Documents.Value, question, currentKey: null);

        hits.Take(CitedSnippets).Select(h => h.Document.Key).Should().Contain(k => expectedKeys.Contains(k),
            $"a pergunta \"{question}\" precisa citar {string.Join(" ou ", expectedKeys)}; achou: {string.Join(", ", hits.Select(h => h.Document.Key + " › " + h.Section.Title))}");
    }
}
