using BemAqui.BuildingBlocks.Export;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

/// <summary>Linha do Excel da aba Horas (EXE-04b CA 9): sem a descrição (dado pessoal), nunca o custo-hora.</summary>
public sealed record ProjectTimeExportRow(DateOnly WorkDate, string Stage, string Employee, decimal Hours, string Origin, decimal? Amount);

/// <summary>
/// "Exportar Excel" da aba Horas (EXE-04b CA 9): as linhas são as que a aba mostra (todas para quem vê por pessoa; as próprias para os demais). A coluna
/// por pessoa sai do arquivo sem <c>projects.edit</c> nem <c>projects.view_cost</c>; o valor em reais, sem <c>projects.view_cost</c>. A descrição nunca sai.
/// </summary>
public sealed partial class ProjectTimeService
{
    public static readonly ExportSensitivity ByPersonColumn = new(["projects.edit", "projects.view_cost"]) { Omit = true };

    public static readonly ExportSpec<ProjectTimeExportRow> ExportSpec = new ExportSpec<ProjectTimeExportRow>("ProjectTimeEntry", "horas-do-projeto", "Horas do projeto")
        .Date("Data", r => r.WorkDate)
        .Text("Etapa", r => r.Stage)
        .Text("Funcionário", r => r.Employee, ByPersonColumn)
        .Quantity("Horas", r => r.Hours)
        .Text("Origem", r => r.Origin)
        .Money("Valor", r => r.Amount, ExportSensitivity.Omitted("projects.view_cost"));

    public async Task<Result<ExportData<ProjectTimeExportRow>>> ExportAsync(Guid id, int max, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var project = loaded.Value;
        var view = await ViewAsync(project, cancellationToken);
        var stages = view.Stages.ToDictionary(s => s.Id, s => $"{s.Code} {s.Name}");
        var rows = view.Entries.Take(max + 1).Select(e => new ProjectTimeExportRow(e.WorkDate, stages.GetValueOrDefault(e.StageId, e.StageCode), e.EmployeeName,
            ProjectTimeRules.Hours(e.Minutes), e.Origin == TimeEntryOrigin.Timer ? "Cronômetro" : "Manual", e.Amount)).ToList();
        ExportFilter[] filters = [new("Projeto", $"{project.Number} {project.Name}")];
        return new ExportData<ProjectTimeExportRow>(ExportSpec, filters, new ExportRows<ProjectTimeExportRow>(view.Entries.Count, rows));
    }
}
