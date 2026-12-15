using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Implementação de <see cref="IConfigurationRouting"/> (CFG-06). O memorial é achado pelo item do projeto gravado nele (a validada vigente, como na BOM da
/// CFG-04a); a revisão do configurador é a daquele memorial (nunca a liberada de agora) e as respostas são as dele. O cálculo passa pela porta de concorrência
/// e pelo prazo do <see cref="ConfiguratorCalculator"/>. Qualquer falha devolve nulo: a criação da OS nunca falha por causa da regra (CA 7).
/// </summary>
public sealed partial class ConfigurationRoutingContract(
    IConfiguratorDb db, ConfiguratorDefinitionLoader loader, ConfiguratorCalculator calculator, TenantContextHolder tenant, ILogger<ConfigurationRoutingContract> logger)
    : IConfigurationRouting
{
    private const string Module = "configurator";

    public async Task<ConfiguredRouting?> RoutingAsync(Guid projectItemId, IReadOnlyList<RoutingStepInput> steps, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (tenant.Resolved?.IsReleased(Module) != true || projectItemId == Guid.Empty || steps.Count == 0)
        {
            return null;
        }

        var configuration = await db.Configurations.AsNoTracking()
            .Where(c => c.ProjectItemId == projectItemId && c.Status == ConfigurationStatus.Validated && c.IsCurrent)
            .OrderByDescending(c => c.ValidatedAt).ThenByDescending(c => c.Id).FirstOrDefaultAsync(cancellationToken);
        if (configuration is null)
        {
            return null;
        }

        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == configuration.ConfiguratorRevisionId, cancellationToken);
        if (revision is null || revision.Definition.RoutingRules.Count == 0)
        {
            return null;
        }

        var configurator = await db.Configurators.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(c => c.Id == revision.ConfiguratorId, cancellationToken);
        var doc = revision.Definition;
        var questions = doc.Questions.ToDictionary(q => q.Key, StringComparer.Ordinal);
        var informed = MemorialRules.FromDocs(configuration.Inputs, configuration.EstimatedKeys)
            .Where(a => questions.ContainsKey(a.Key))
            .ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);
        var (inputs, _) = MemorialRules.FillEstimates(doc, informed);

        CalculationOutput output;
        try
        {
            var calculated = await calculator.CalculateAsync(
                async ct =>
                {
                    var compiled = await loader.CompileRevisionAsync(revision, ct);
                    return compiled.IsFailure ? compiled.Error! : new PreparedCalculation(compiled.Value, inputs, null);
                },
                includeExplanation: false,
                cancellationToken);
            if (calculated.IsFailure || calculated.Value.Result.Status != CalculationStatus.Completed)
            {
                LogSkipped(configuration.Id, calculated.IsFailure ? calculated.Error!.Code : calculated.Value.Result.Status.ToString());
                return null;
            }

            output = calculated.Value;
        }
#pragma warning disable CA1031 // CA 7: a criação da OS nunca falha por causa da regra; a falha vira "sem roteiro pelo memorial".
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(ex, configuration.Id);
            return null;
        }
#pragma warning restore CA1031

        // CA 12: só as letras das etapas passadas contam; a regra de outra letra é ignorada (e listada para o aviso do CA 10).
        var planner = steps.Select(s => new PlannerStep((s.Code ?? string.Empty).Trim().ToUpperInvariant(), s.StandardHours, s.IsQualityStep, s.RequiresApproval)).ToList();
        var plan = RoutingPlanner.Plan(output.Result.Routing, planner);
        return new ConfiguredRouting(configuration.RootId, configuration.Number, configuration.Revision, revision.ConfiguratorId, configurator?.Name ?? string.Empty,
            plan.Steps.Select(p => new RoutingStepDecision(p.Code, p.Included, p.Hours)).ToList(), plan.MissingCodes, plan.Warnings);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Roteiro pelo memorial {ConfigurationId} não aplicado: {Reason}.")]
    private partial void LogSkipped(Guid configurationId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Roteiro pelo memorial {ConfigurationId} falhou; a OS segue o roteiro.")]
    private partial void LogFailed(Exception exception, Guid configurationId);
}
