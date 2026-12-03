using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>Configurador que pode virar memorial: ativo e com revisão liberada.</summary>
public sealed record ConfiguratorForm(Guid Id, string Code, string Name);

/// <summary>As perguntas da revisão liberada vigente, para o "Novo memorial" (só as perguntas: nada de regra, constante ou tabela).</summary>
public sealed record ConfiguratorFormQuestions(Guid Id, string Code, string Name, int Revision, IReadOnlyList<QuestionDoc> Questions);

public sealed partial class ConfigurationService
{
    private const int FormsMax = 50;

    /// <summary>
    /// "Novo memorial" (CFG-03a, Experiência): quem só configura escolhe o configurador sem ler o editor (que pede <c>configurator.view</c>). Só os ativos com
    /// revisão liberada, por código ou nome, até 50.
    /// </summary>
    public async Task<IReadOnlyList<ConfiguratorForm>> FormsAsync(string? q, CancellationToken cancellationToken = default)
    {
        var released = db.ConfiguratorRevisions.Where(r => r.Status == RevisionStatus.Released).Select(r => r.ConfiguratorId);
        var query = db.Configurators.AsNoTracking().Where(c => c.IsActive && released.Contains(c.Id));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = "%" + q.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            query = query.Where(c => EF.Functions.ILike(c.Code, term) || EF.Functions.ILike(c.Name, term));
        }

        return await query.OrderBy(c => c.Code).Take(FormsMax).Select(c => new ConfiguratorForm(c.Id, c.Code, c.Name)).ToListAsync(cancellationToken);
    }

    /// <summary>As perguntas da revisão liberada vigente; inativo ou sem liberada: 409 <c>configurator_not_released</c>.</summary>
    public async Task<Result<ConfiguratorFormQuestions>> FormAsync(Guid configuratorId, CancellationToken cancellationToken = default)
    {
        var configurator = await db.Configurators.AsNoTracking().FirstOrDefaultAsync(c => c.Id == configuratorId, cancellationToken);
        if (configurator is null)
        {
            return ConfigurationRules.ConfiguratorNotFound();
        }

        var revision = configurator.IsActive
            ? await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.ConfiguratorId == configuratorId && r.Status == RevisionStatus.Released, cancellationToken)
            : null;
        return revision is null
            ? ConfigurationRules.NotReleased()
            : new ConfiguratorFormQuestions(configurator.Id, configurator.Code, configurator.Name, revision.Revision, revision.Definition.Questions);
    }
}
