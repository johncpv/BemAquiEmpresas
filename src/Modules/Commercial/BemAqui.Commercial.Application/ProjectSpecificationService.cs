using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Um item do projeto com memorial validado, para o bloco "Especificação" do Projeto 360 (CFG-04b). <c>SoldRevision</c> é a revisão do memorial no snapshot do
/// contrato (o vendido); <c>SameRoot</c> diz se o vigente é da mesma raiz (a comparação revisão a revisão só existe então). <c>AmendmentPending</c>: o vigente muda
/// o que foi vendido e ainda não há aditivo aprovado criado depois da validação.
/// </summary>
public sealed record ProjectSpecificationItem(
    Guid ProjectItemId, int Sequence, string Description, Guid ConfigurationId, Guid RootId, string Number, int Revision, DateTimeOffset ValidatedAt, string? ValidatedByName,
    bool CommercialChanged, bool AmendmentPending, Guid? SoldRootId, int? SoldRevision, bool SameRoot);

/// <summary>
/// O bloco "Especificação" do projeto (CFG-04b CA 1, 7 e 8): só com memorial validado vinculado ao item; calculado na leitura, sem coluna de estado. Nunca leva custo,
/// regra nem resposta. <c>CanRevise</c> exige <c>configurator.approve</c> e projeto ativo; <c>CanCreateAmendment</c>, a permissão do aditivo (<c>projects.edit</c>) e
/// contrato ativo.
/// </summary>
public sealed record ProjectSpecification(
    IReadOnlyList<ProjectSpecificationItem> Items, bool AmendmentPending, bool CanRevise, bool CanCreateAmendment, Guid ContractId);

/// <summary>Leitura do bloco "Especificação" do Projeto 360 (CFG-04b). O Configurador só é lido pelo contrato (A-12); o contrato, o snapshot e os aditivos nunca mudam aqui.</summary>
public sealed class ProjectSpecificationService(ICommercialDb db, IProductConfigurations configurations, IPermissionChecker permissions)
{
    public async Task<Result<ProjectSpecification>> GetAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var project = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => new { p.ContractId, p.Status }).FirstOrDefaultAsync(cancellationToken);
        if (project is null)
        {
            return Error.NotFound("project_not_found", "Projeto não encontrado.");
        }

        var empty = new ProjectSpecification([], false, false, false, project.ContractId);
        if (!await permissions.HasPermissionAsync("configurator", "view", cancellationToken))
        {
            return empty;
        }

        var projectItems = await db.ProjectItems.AsNoTracking().Where(i => i.ProjectId == projectId && i.ConfigurationRootId != null).OrderBy(i => i.Sequence)
            .Select(i => new { i.Id, i.Sequence, i.Description }).ToListAsync(cancellationToken);
        if (projectItems.Count == 0)
        {
            return empty;
        }

        var contract = await db.Contracts.AsNoTracking().Where(c => c.Id == project.ContractId).Select(c => new { c.Snapshot, c.Status }).FirstOrDefaultAsync(cancellationToken);
        IReadOnlyDictionary<int, SnapshotConfiguration> sold = contract is null ? new Dictionary<int, SnapshotConfiguration>() : ContractSnapshotReader.Memorials(contract.Snapshot);
        var approvedAt = await db.ContractAmendments.AsNoTracking().Where(a => a.ContractId == project.ContractId && a.Status == AmendmentStatus.Approved)
            .Select(a => a.CreatedAt).ToListAsync(cancellationToken);
        var items = new List<ProjectSpecificationItem>();
        foreach (var item in projectItems)
        {
            if (await configurations.ValidatedForProjectItemAsync(item.Id, cancellationToken) is not { } memorial)
            {
                continue;
            }

            var soldMemorial = sold.GetValueOrDefault(item.Sequence);
            var pending = memorial.CommercialChanged && !approvedAt.Any(created => created >= memorial.ValidatedAt);
            items.Add(new ProjectSpecificationItem(item.Id, item.Sequence, item.Description, memorial.ConfigurationId, memorial.RootId, memorial.Number, memorial.Revision,
                memorial.ValidatedAt, memorial.ValidatedByName, memorial.CommercialChanged, pending, soldMemorial?.RootId, soldMemorial?.Revision, soldMemorial?.RootId == memorial.RootId));
        }

        var active = project.Status is not ProjectStatus.Closed and not ProjectStatus.Cancelled;
        return new ProjectSpecification(items, items.Any(i => i.AmendmentPending), active && items.Count > 0 && await permissions.HasPermissionAsync("configurator", "approve", cancellationToken),
            contract?.Status == ContractStatus.Active && await permissions.HasPermissionAsync("projects", "edit", cancellationToken), project.ContractId);
    }
}

/// <summary>Lê só o memorial vendido de cada item do snapshot do contrato (CFG-03d), sem custo.</summary>
internal static class ContractSnapshotReader
{
    public static IReadOnlyDictionary<int, SnapshotConfiguration> Memorials(string json)
    {
        try
        {
            return ContractSnapshots.Read(json, withCost: false).Items.Where(i => i.Configuration is not null).GroupBy(i => i.Sequence).ToDictionary(g => g.Key, g => g.First().Configuration!);
        }
        catch (System.Text.Json.JsonException)
        {
            return new Dictionary<int, SnapshotConfiguration>();
        }
        catch (InvalidOperationException)
        {
            return new Dictionary<int, SnapshotConfiguration>();
        }
    }
}
