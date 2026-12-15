using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Privacy;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>
/// Mensagens de WhatsApp ao titular (<c>shared.whatsapp_logs</c>, ATD-06a) e a marca de saída do telefone delas (<c>shared.whatsapp_opt_outs</c>): telefone
/// mascarado, modelo, situação e datas. Na anonimização, o telefone e as variáveis das mensagens saem; a marca de saída fica (é o registro de que o titular
/// pediu para não receber, e apagá-la voltaria a mandar).
/// </summary>
[PersonalDataCovers(typeof(WhatsAppLog), typeof(WhatsAppOptOut))]
public sealed class WhatsAppPersonalDataProvider(BemAquiDbContext db) : IPersonalDataProvider
{
    public const string Anonymized = "anonimizado";

    public string Module => "shared.whatsapp";

    public string Title => "Mensagens de WhatsApp";

    public async Task<PersonalDataSection?> ExportAsync(PersonalDataExportContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.PartyId is not { } partyId)
        {
            return null;
        }

        var logs = await Query(partyId).AsNoTracking().OrderBy(l => l.CreatedAt).ToListAsync(cancellationToken);
        if (logs.Count == 0)
        {
            return null;
        }

        var phones = logs.Select(l => l.To).Distinct().ToList();
        var optOuts = await db.WhatsAppOptOuts.AsNoTracking().Where(o => phones.Contains(o.Phone)).ToListAsync(cancellationToken);
        var messages = logs.Select(l => PersonalDataRecord.Of(l.CreatedAt, ("Telefone", IntegrationData.MaskPhone(l.To)), ("Modelo", l.Template),
            ("Situação", l.Status.ToString()), ("Enviada em", PersonalDataMask.At(l.SentAt)))).ToList();
        var exits = optOuts.Select(o => PersonalDataRecord.Of(o.OptedOutAt, ("Telefone", IntegrationData.MaskPhone(o.Phone)), ("Pediu para sair em", PersonalDataMask.At(o.OptedOutAt)),
            ("Pediu para voltar em", PersonalDataMask.At(o.ResumedAt)))).ToList();
        return new PersonalDataSection(Module, Title,
            [new PersonalDataBlock("Mensagens", "shared.whatsapp_logs", messages), new PersonalDataBlock("Pedidos para sair", "shared.whatsapp_opt_outs", exits)]);
    }

    public Task<PersonalDataAnonymizationPlan?> PlanAnonymizationAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, false, cancellationToken);

    public Task<PersonalDataAnonymizationPlan?> AnonymizeAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, true, cancellationToken);

    private async Task<PersonalDataAnonymizationPlan?> RunAsync(PersonalDataAnonymizationContext context, bool apply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Subject.PartyId is not { } partyId)
        {
            return null;
        }

        var query = Query(partyId).Where(l => l.To != Anonymized);
        var logs = await (apply ? query : query.AsNoTracking()).ToListAsync(ct);
        if (logs.Count == 0)
        {
            return null;
        }

        var decision = context.Decide(context.ContactGroup);
        if (apply && !decision.Retained)
        {
            foreach (var log in logs)
            {
                db.Entry(log).Property(l => l.To).CurrentValue = Anonymized;
                log.Variables = "{}";
            }

            await db.SaveChangesAsync(ct);
        }

        return new PersonalDataPlanBuilder(Module, Title).Fields(decision, "Telefone e variáveis das mensagens de WhatsApp", "shared.whatsapp_logs", logs.Count).Build();
    }

    private IQueryable<WhatsAppLog> Query(Guid partyId) => db.WhatsAppLogs.Where(l => l.RelatedType == "Party" && l.RelatedId == partyId);
}
