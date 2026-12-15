using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Onde o usuário aparece no Configurador (LGPD, CFG-03a M6): os memoriais de cálculo que ele validou, com o número, a revisão, a data e a cópia do registro
/// profissional gravada na validação (<c>configurator.configurations.responsible_register</c>). Na anonimização, a cópia fica (S-6: o memorial validado é
/// documento técnico assinado; base legal de execução de contrato e exercício regular de direito) e o validador segue só pelo id.
/// </summary>
[PersonalDataCovers(typeof(Configuration))]
public sealed class ConfiguratorPersonalDataProvider(IConfiguratorDb db) : IPersonalDataProvider
{
    private const string Source = "configurator.configurations";

    public string Module => "configurator";

    public string Title => "Configurador de produto";

    public async Task<PersonalDataSection?> ExportAsync(PersonalDataExportContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.UserId is not { } user)
        {
            return null;
        }

        var validated = await ValidatedBy(user).OrderBy(c => c.ValidatedAt)
            .Select(c => new { c.Number, c.Revision, c.ValidatedAt, c.ResponsibleRegister }).ToListAsync(cancellationToken);
        return validated.Count == 0
            ? null
            : new PersonalDataSection(Module, Title,
            [
                new PersonalDataBlock("Memoriais de cálculo validados", Source, validated.Select(c => PersonalDataRecord.Of(c.ValidatedAt,
                    ("Memorial", c.Number), ("Revisão", c.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("Validado em", PersonalDataMask.At(c.ValidatedAt)),
                    ("Registro profissional", c.ResponsibleRegister))).ToList()),
            ]);
    }

    public Task<PersonalDataAnonymizationPlan?> PlanAnonymizationAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        PlanAsync(context, cancellationToken);

    /// <summary>Nada é trocado: a cópia do registro fica no memorial validado (S-6). O plano só informa o que continua existindo.</summary>
    public Task<PersonalDataAnonymizationPlan?> AnonymizeAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        PlanAsync(context, cancellationToken);

    private async Task<PersonalDataAnonymizationPlan?> PlanAsync(PersonalDataAnonymizationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.Kind != PersonalDataSubjectKind.User || context.Subject.UserId is not { } user)
        {
            return null;
        }

        var count = await ValidatedBy(user).CountAsync(ct);
        return count == 0
            ? null
            : new PersonalDataPlanBuilder(Module, Title)
                .Keep("Memoriais de cálculo validados: mantidos com a cópia do registro profissional (documento técnico assinado)", Source, count)
                .Build();
    }

    private IQueryable<Configuration> ValidatedBy(Guid user) =>
        db.Configurations.AsNoTracking().Where(c => c.ValidatedBy == user && c.ValidatedAt != null);
}
