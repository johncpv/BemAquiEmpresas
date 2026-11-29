using BemAqui.Commercial.Application.Documents;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>EXE-06: etapas de retorno e a sugerida da recusa, quando a recusa existe e os textos do termo de aceite (sem banco).</summary>
public class RefusalRulesTests
{
    private sealed record S(int Sequence, string Code, StageRole Role, ProjectStageStatus Status);

    private static IReadOnlyList<S> Options(params S[] stages) => RefusalRules.ReturnOptions(stages, s => (s.Sequence, s.Role, s.Status));

    [Fact]
    public void Retorno_e_so_etapa_concluida_de_execucao_ou_entrega_e_a_sugerida_e_a_ultima_de_execucao()
    {
        var options = Options(
            new S(4, "A", StageRole.Acceptance, ProjectStageStatus.Ready),
            new S(2, "T", StageRole.Execution, ProjectStageStatus.Done),
            new S(3, "G", StageRole.Delivery, ProjectStageStatus.Done),
            new S(1, "K", StageRole.Execution, ProjectStageStatus.Done));
        options.Select(o => o.Code).Should().Equal("K", "T", "G");
        RefusalRules.Suggested(options, o => o.Role)!.Code.Should().Be("T");
    }

    [Fact]
    public void Sem_execucao_concluida_sugere_a_entrega_e_sem_opcao_nada()
    {
        var options = Options(new S(1, "K", StageRole.Execution, ProjectStageStatus.InProgress), new S(2, "G", StageRole.Delivery, ProjectStageStatus.Done));
        RefusalRules.Suggested(options, o => o.Role)!.Code.Should().Be("G");
        RefusalRules.Suggested(Options(), o => o.Role).Should().BeNull();
    }

    [Theory]
    [InlineData(ProjectStatus.Delivered, false, true)]
    [InlineData(ProjectStatus.Delivered, true, false)]
    [InlineData(ProjectStatus.InProgress, false, false)]
    [InlineData(ProjectStatus.Closed, false, false)]
    public void Recusa_so_no_entregue_sem_aceite(ProjectStatus status, bool accepted, bool allowed) =>
        RefusalRules.Allows(status, accepted).Should().Be(allowed);

    [Fact]
    public void Termo_usa_textos_por_extenso_e_numera_o_arquivo()
    {
        AcceptanceTermPdf.CheckText(StageChecklistResult.Done).Should().Be("Feito");
        AcceptanceTermPdf.CheckText(StageChecklistResult.NotApplicable).Should().Be("Não se aplica");
        AcceptanceTermPdf.CheckText(null).Should().Be("Pendente");
        AcceptanceTermPdf.StatusText(ProjectStageStatus.Done).Should().Be("Concluída");
        AcceptanceTermPdf.RoleText(StageRole.Acceptance).Should().Be("Aceite do cliente");
        AcceptanceTermPdf.FileName("PRJ-2026-0007", 2).Should().Be("TERMO-PRJ-2026-0007-2.pdf");
        RefusalRules.TimelineText("Faltou o módulo fiscal", "T", "Treinamento").Should().Be("Recusa do cliente: Faltou o módulo fiscal. Volta para a etapa T Treinamento");
    }
}
