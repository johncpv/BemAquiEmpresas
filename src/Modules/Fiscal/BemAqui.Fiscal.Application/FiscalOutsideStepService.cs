using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application;

/// <summary>Anotar um passo de fora do fiscal: só a data em que foi feito (o fiscal é um por empresa, sem conta).</summary>
public sealed record FiscalOutsideStepInput(DateOnly? DoneOn);

/// <summary>A anotação gravada (sem quem anotou: isso fica na auditoria).</summary>
public sealed record FiscalOutsideStepView(string StepKey, DateOnly DoneOn);

/// <summary>
/// Checklist do fiscal (ITG-04): anotar e desfazer os passos de fora ("Comprei o A1 em…", "Recebi as respostas da contadora em…", "Recebi os dados da
/// prefeitura em…", "Conferi o CNAE em…"). Só anotação, com <c>settings.edit</c> (no endpoint) e auditoria (<see cref="IAuditable"/>); a regra da data é a
/// comum dos checklists (<see cref="IntegrationOutsideStepRules"/>). Uma gravação por requisição; concorrência vira 409. Cada gravação invalida o cache da
/// Central (o cartão recalcula no próximo GET).
/// </summary>
public sealed class FiscalOutsideStepService(IFiscalDb db, ICurrentUser currentUser, ITenantContext tenant, IIntegrationOverviewCache overviewCache, TimeProvider clock)
{
    public const string UniqueIndex = "ix_fiscal_outside_steps_key_step";

    public async Task<Result<FiscalOutsideStepView>> MarkAsync(string stepKey, FiscalOutsideStepInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (IntegrationOutsideStepRules.StepRefusal(IntegrationCatalog.Fiscal, stepKey) is { } refused)
        {
            return refused;
        }

        if (IntegrationOutsideStepRules.DateRefusal(input.DoneOn, BusinessTime.Today(clock)) is { } invalid)
        {
            return invalid;
        }

        var now = clock.GetUtcNow();
        var user = currentUser.UserId ?? Guid.Empty;
        var row = await FindAsync(stepKey, cancellationToken);
        if (row is null)
        {
            row = new FiscalOutsideStep { IntegrationKey = IntegrationCatalog.Fiscal, StepKey = stepKey, DoneOn = input.DoneOn!.Value, CreatedBy = user, CreatedAt = now };
            db.FiscalOutsideSteps.Add(row);
        }
        else
        {
            row.DoneOn = input.DoneOn!.Value;
            row.UpdatedBy = user;
            row.UpdatedAt = now;
        }

        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        overviewCache.Invalidate(tenant.Tenant?.Id); // Central de integrações: o checklist recalcula no próximo GET
        return new FiscalOutsideStepView(row.StepKey, row.DoneOn);
    }

    /// <summary>Desfazer a anotação: apaga a linha; o antes fica na auditoria. Sem anotação, responde 404.</summary>
    public async Task<Result> UndoAsync(string stepKey, CancellationToken cancellationToken = default)
    {
        if (IntegrationOutsideStepRules.StepRefusal(IntegrationCatalog.Fiscal, stepKey) is { } refused)
        {
            return refused;
        }

        var row = await FindAsync(stepKey, cancellationToken);
        if (row is null)
        {
            return Error.NotFound("integration_step_not_marked", "Este passo não está anotado.");
        }

        db.FiscalOutsideSteps.Remove(row);
        if (await SaveAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        overviewCache.Invalidate(tenant.Tenant?.Id);
        return Result.Success();
    }

    private Task<FiscalOutsideStep?> FindAsync(string stepKey, CancellationToken cancellationToken) =>
        db.FiscalOutsideSteps.FirstOrDefaultAsync(s => s.IntegrationKey == IntegrationCatalog.Fiscal && s.StepKey == stepKey, cancellationToken);

    /// <summary>
    /// Uma única gravação. Duas telas anotando o mesmo passo ao mesmo tempo (índice único) ou desfazendo a mesma anotação (linha já apagada): a segunda
    /// recebe 409 em vez de 500, e nada dela fica gravado.
    /// </summary>
    private async Task<Error?> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return IntegrationOutsideStepRules.Concurrent();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, UniqueIndex))
        {
            return IntegrationOutsideStepRules.Concurrent();
        }
    }
}
