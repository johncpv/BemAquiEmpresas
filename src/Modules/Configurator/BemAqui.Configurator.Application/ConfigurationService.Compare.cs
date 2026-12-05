using BemAqui.Configurator.Domain.Memorials;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfigurationService
{
    /// <summary>
    /// "Comparar" (CFG-04b CA 2 e 4): o memorial lado a lado com outra revisão da <b>mesma raiz</b> (<paramref name="againstRevision"/>; sem ela, a revisão de onde
    /// este nasceu). Lê só o que a pessoa já pode ler (mesma visibilidade do memorial, sem custo, sem explicação para quem não tem <c>configurator.view</c>); a
    /// outra revisão de outra raiz não existe para a rota (404). As perguntas "muda o que foi vendido" vêm da revisão do configurador do memorial novo.
    /// </summary>
    public async Task<Result<ConfigurationComparison>> CompareAsync(Guid id, int? againstRevision, CancellationToken cancellationToken = default)
    {
        var canSee = await CanSeeAllAsync(cancellationToken);
        var configuration = await VisibleAsync(id, canSee, tracked: false, cancellationToken);
        // CFG-04b CA 12: memorial de projeto só se compara com o acesso ao projeto (projects.view e item ativo do projeto); sem ele, 404 como no revisar.
        if (configuration is null || await ProjectAccessGuardAsync(configuration, cancellationToken) is not null)
        {
            return ConfigurationRules.NotFound();
        }

        Configuration? other;
        if (againstRevision is { } wanted)
        {
            other = await db.Configurations.AsNoTracking().FirstOrDefaultAsync(c => c.RootId == configuration.RootId && c.Revision == wanted && c.Status != ConfigurationStatus.Cancelled, cancellationToken);
        }
        else
        {
            other = configuration.ParentConfigurationId is { } parent
                ? await db.Configurations.AsNoTracking().FirstOrDefaultAsync(c => c.Id == parent && c.RootId == configuration.RootId, cancellationToken)
                : null;
        }

        // A outra revisão da mesma raiz também pode ser de projeto (a vendida já vinculada): mesma checagem, sem distinguir de inexistente.
        if (other is null || other.Id == configuration.Id || await ProjectAccessGuardAsync(other, cancellationToken) is not null)
        {
            return Error.NotFound("configuration_not_found", "Não há outra revisão deste memorial para comparar.");
        }

        var current = await ViewOfAsync(configuration, canSee, cancellationToken);
        var against = await ViewOfAsync(other, canSee, cancellationToken);
        if (current.IsFailure || against.IsFailure)
        {
            return (current.Error ?? against.Error)!;
        }

        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstAsync(r => r.Id == configuration.ConfiguratorRevisionId, cancellationToken);
        var commercialKeys = revision.Definition.Questions.Where(q => q.IsCommercial).Select(q => q.Key).ToHashSet(StringComparer.Ordinal);
        return ConfigurationComparer.Compare(current.Value, against.Value, commercialKeys);
    }
}
