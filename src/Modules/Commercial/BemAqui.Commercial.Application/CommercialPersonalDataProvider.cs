using BemAqui.BuildingBlocks.Privacy;
using BemAqui.SharedKernel;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Onde o titular aparece no Comercial (LGPD-01a CA 9, ADR 0037 §2): os orçamentos, contratos e projetos do terceiro PF (ou os orçamentos
/// em que o contato é o contato), só número, tipo, situação e data, sem o conteúdo comercial; e os envios do orçamento por e-mail
/// (<c>commercial.quote_dispatches</c>) a ele, com o destinatário de outras pessoas mascarado.
/// </summary>
/// EXE-01a: nome e papel de quem aceitou o serviço (<c>commercial.project_acceptances</c>), pelo nome completo do titular; na anonimização, o nome vira o
/// marcador e o aceite continua válido (execução do contrato, LGPD art. 7º V).
/// EXE-04a: descrição das horas lançadas nas etapas (<c>commercial.project_time_entries</c>) do funcionário titular. Finalidade: apropriar o custo do
/// trabalho ao projeto e provar o esforço; retenção: a dos dados trabalhistas (grupo <c>labor</c>); na anonimização a descrição fica vazia, o nome do
/// funcionário vira o marcador no RH e as horas e o custo ficam.
/// ATD-03b: o texto do pedido de orçamento enviado por aplicativo (observações dos orçamentos com origem fora do backoffice) sai na exportação e, na
/// anonimização, vira o marcador em todos os orçamentos do terceiro, revisões e cópias incluídas (grupo contato). O snapshot do contrato não copia esse
/// texto. O histórico da auditoria (<c>audit_log</c>, antes/depois) não é reescrito: pendência registrada na story.
[PersonalDataCovers(typeof(QuoteDispatch), typeof(ProjectAcceptance), typeof(ProjectTimeEntry))]
public sealed class CommercialPersonalDataProvider(ICommercialDb db) : IPersonalDataProvider
{
    public string Module => "commercial";

    public string Title => "Comercial";

    public async Task<PersonalDataSection?> ExportAsync(PersonalDataExportContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var subject = context.Subject;
        var documents = new List<PersonalDataRecord>();
        if (subject.Kind == PersonalDataSubjectKind.Party && subject.PartyId is { } party)
        {
            documents.AddRange((await db.Quotes.IgnoreQueryFilters().AsNoTracking().Where(q => q.PartyId == party).OrderBy(q => q.CreatedAt).Select(q => new { q.Number, q.Status, q.CreatedAt }).ToListAsync(cancellationToken))
                .Select(q => Document("Orçamento", q.Number, q.Status.ToString(), q.CreatedAt)));
            documents.AddRange((await db.Contracts.AsNoTracking().Where(c => c.PartyId == party).OrderBy(c => c.CreatedAt).Select(c => new { c.Number, c.Status, c.CreatedAt }).ToListAsync(cancellationToken))
                .Select(c => Document("Contrato", c.Number, c.Status.ToString(), c.CreatedAt)));
            documents.AddRange((await db.Projects.AsNoTracking().Where(p => p.PartyId == party).OrderBy(p => p.CreatedAt).Select(p => new { p.Number, p.Status, p.CreatedAt }).ToListAsync(cancellationToken))
                .Select(p => Document("Projeto", p.Number, p.Status.ToString(), p.CreatedAt)));
        }
        else if (subject.Kind == PersonalDataSubjectKind.Contact)
        {
            documents.AddRange((await db.Quotes.IgnoreQueryFilters().AsNoTracking().Where(q => q.ContactId == subject.Id).OrderBy(q => q.CreatedAt).Select(q => new { q.Number, q.Status, q.CreatedAt }).ToListAsync(cancellationToken))
                .Select(q => Document("Orçamento (como contato)", q.Number, q.Status.ToString(), q.CreatedAt)));
        }

        // ATD-03b (M1): o texto que o cliente mandou pelo aplicativo, nas observações dos pedidos de orçamento dele.
        var requests = new List<PersonalDataRecord>();
        if (subject.Kind == PersonalDataSubjectKind.Party && subject.PartyId is { } requester)
        {
            requests.AddRange((await db.Quotes.IgnoreQueryFilters().AsNoTracking()
                    .Where(q => q.PartyId == requester && q.Origin != QuoteOrigin.Backoffice).OrderBy(q => q.CreatedAt)
                    .Select(q => new { q.Number, q.Origin, q.Notes, q.CreatedAt }).ToListAsync(cancellationToken))
                .Select(q => PersonalDataRecord.Of(q.CreatedAt, ("Orçamento", q.Number), ("Origem", q.Origin == QuoteOrigin.Conecta ? "Conecta" : "Aplicativo"),
                    ("Pedido", QuoteRequestRules.RequestTextOf(q.Notes) ?? q.Notes ?? "—"), ("Recebido em", PersonalDataMask.At(q.CreatedAt)))));
        }

        var dispatches = new List<PersonalDataRecord>();
        var seen = new HashSet<Guid>();
        foreach (var email in subject.Emails)
        {
            var pattern = "%" + email.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            var rows = await (from d in db.QuoteDispatches.AsNoTracking()
                              join q in db.Quotes.IgnoreQueryFilters().AsNoTracking() on d.QuoteId equals q.Id
                              where EF.Functions.ILike(d.To, PersonalDataQuery.Exact(email)) || (d.Cc != null && EF.Functions.ILike(d.Cc, pattern))
                              orderby d.CreatedAt
                              select new { d.Id, d.To, d.Cc, d.CreatedAt, q.Number }).ToListAsync(cancellationToken);
            dispatches.AddRange(rows.Where(r => seen.Add(r.Id)).Select(r => PersonalDataRecord.Of(r.CreatedAt,
                ("Orçamento", r.Number), ("Destinatário", PersonalDataMask.Recipients(r.To, subject.Emails)), ("Cópia", PersonalDataMask.Recipients(r.Cc, subject.Emails)),
                ("Enviado em", PersonalDataMask.At(r.CreatedAt)))));
        }

        var acceptances = (await AcceptancesOf(context.Subject).AsNoTracking()
                .Join(db.Projects.AsNoTracking(), a => a.ProjectId, p => p.Id, (a, p) => new { p.Number, a.OccurredOn, a.AcceptedByRole, a.RecordedAt })
                .OrderBy(x => x.RecordedAt).ToListAsync(cancellationToken))
            .Select(x => PersonalDataRecord.Of(x.RecordedAt, ("Projeto", x.Number), ("Aceite em", x.OccurredOn.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)),
                ("Papel", x.AcceptedByRole ?? "—"))).ToList();
        var hours = (await TimeEntriesOf(context.Subject).AsNoTracking()
                .Join(db.Projects.AsNoTracking(), e => e.ProjectId, p => p.Id, (e, p) => new { p.Number, e.WorkDate, e.Minutes, e.Description, e.DeletedAt, e.CreatedAt })
                .OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken))
            .Select(x => PersonalDataRecord.Of(x.CreatedAt, ("Projeto", x.Number), ("Dia", PersonalDataMask.Date(x.WorkDate)),
                ("Horas", (x.Minutes / 60m).ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))), ("Descrição", x.Description),
                ("Excluído", PersonalDataMask.YesNo(x.DeletedAt is not null)))).ToList();
        var validated = (await ValidatorContracts(context.Subject).OrderBy(c => c.CreatedAt).Select(c => new { c.Number, c.Status, c.CreatedAt }).ToListAsync(cancellationToken))
            .Select(c => Document("Contrato", c.Number, c.Status.ToString(), c.CreatedAt)).ToList();
        return new PersonalDataSection(Module, Title,
        [
            new PersonalDataBlock("Horas lançadas nos projetos", "commercial.project_time_entries", hours),
            new PersonalDataBlock("Documentos em que aparece", "commercial.quotes, commercial.contracts, commercial.projects", documents),
            new PersonalDataBlock("Pedidos de orçamento enviados pelo aplicativo", "commercial.quotes", requests),
            new PersonalDataBlock("Orçamentos enviados por e-mail", "commercial.quote_dispatches", dispatches),
            new PersonalDataBlock("Contratos com a especificação técnica validada por você", "commercial.contracts.snapshot", validated),
            new PersonalDataBlock("Aceites de serviço registrados em seu nome", "commercial.project_acceptances", acceptances),
        ]);
    }

    /// <summary>Data do último contrato ou projeto do terceiro PF (documentos com obrigação; o orçamento não conta), para a retenção (CA 3).</summary>
    public async Task<IReadOnlyDictionary<string, DateOnly>> RetentionAnchorsAsync(PersonalDataSubject subject, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.Kind != PersonalDataSubjectKind.Party || subject.PartyId is not { } party)
        {
            return new Dictionary<string, DateOnly>();
        }

        var dates = (await db.Contracts.Where(c => c.PartyId == party).Select(c => c.CreatedAt).ToListAsync(cancellationToken))
            .Concat(await db.Projects.Where(p => p.PartyId == party).Select(p => p.CreatedAt).ToListAsync(cancellationToken))
            .Select(at => DateOnly.FromDateTime(BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(at).DateTime)).ToList();
        return dates.Count == 0 ? new Dictionary<string, DateOnly>() : new Dictionary<string, DateOnly> { [RetentionAnchors.LastDocument] = dates.Max() };
    }

    public Task<PersonalDataAnonymizationPlan?> PlanAnonymizationAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, false, cancellationToken);

    public Task<PersonalDataAnonymizationPlan?> AnonymizeAsync(PersonalDataAnonymizationContext context, CancellationToken cancellationToken = default) =>
        RunAsync(context, true, cancellationToken);

    /// <summary>
    /// LGPD-01b CA 2 e 9: orçamentos, contratos e projetos ficam (o nome mora no cadastro do terceiro); nos envios do orçamento por e-mail
    /// (<c>commercial.quote_dispatches</c>), o endereço do titular no destinatário e na cópia vira o marcador.
    /// </summary>
    private async Task<PersonalDataAnonymizationPlan?> RunAsync(PersonalDataAnonymizationContext context, bool apply, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var subject = context.Subject;
        var plan = new PersonalDataPlanBuilder(Module, Title);
        if (subject.Kind == PersonalDataSubjectKind.Party && subject.PartyId is { } party)
        {
            plan.Keep("Orçamentos: mantidos", "commercial.quotes", await db.Quotes.IgnoreQueryFilters().CountAsync(q => q.PartyId == party, ct))
                .Keep("Contratos: mantidos", "commercial.contracts", await db.Contracts.CountAsync(c => c.PartyId == party, ct))
                .Keep("Projetos: mantidos", "commercial.projects", await db.Projects.CountAsync(p => p.PartyId == party, ct));
        }
        else if (subject.Kind == PersonalDataSubjectKind.Contact)
        {
            plan.Keep("Orçamentos em que é o contato: mantidos (o nome do contato vira o marcador no cadastro)", "commercial.quotes",
                await db.Quotes.IgnoreQueryFilters().CountAsync(q => q.ContactId == subject.Id, ct));
        }

        // CFG-03d: o snapshot do contrato congela o nome e o registro de quem validou o memorial (documento técnico; execução de contrato, LGPD art. 7º V): ficam.
        var validatedContracts = subject.Kind == PersonalDataSubjectKind.User ? await ValidatorContracts(subject).CountAsync(ct) : 0;
        if (validatedContracts > 0)
        {
            plan.Keep("Contratos com a especificação validada: nome e registro do validador mantidos", "commercial.contracts.snapshot", validatedContracts);
        }

        var dispatches = new Dictionary<Guid, QuoteDispatch>();
        foreach (var email in subject.Emails)
        {
            var pattern = PersonalDataQuery.Contains(email);
            foreach (var d in await db.QuoteDispatches.Where(d => EF.Functions.ILike(d.To, PersonalDataQuery.Exact(email)) || (d.Cc != null && EF.Functions.ILike(d.Cc, pattern))).ToListAsync(ct))
            {
                dispatches[d.Id] = d;
            }
        }

        var decision = context.Decide(context.ContactGroup);
        if (apply && !decision.Retained && dispatches.Count > 0)
        {
            foreach (var d in dispatches.Values)
            {
                var entry = db.Entry(d);
                entry.Property(x => x.To).CurrentValue = PersonalDataMarker.Recipients(d.To, subject.Emails, context.Marker)!;
                entry.Property(x => x.Cc).CurrentValue = PersonalDataMarker.HasAny(d.Cc, subject.Emails) ? PersonalDataMarker.Recipients(d.Cc, subject.Emails, context.Marker) : d.Cc;
            }

            await db.SaveChangesAsync(ct);
        }

        // EXE-01a: o nome de quem aceitou vira o marcador e o papel some; o aceite continua valendo.
        var acceptances = await AcceptancesOf(subject).ToListAsync(ct);
        if (apply && !decision.Retained && acceptances.Count > 0)
        {
            foreach (var a in acceptances)
            {
                a.AcceptedByName = context.Marker;
                a.AcceptedByRole = null;
            }

            await db.SaveChangesAsync(ct);
        }

        // EXE-04a: a descrição das horas lançadas fica vazia (o grupo do nome do titular: labor no funcionário); horas e custo ficam.
        var timeDecision = context.Decide(context.IdentityGroup);
        var described = await TimeEntriesOf(subject).Where(e => e.Description != null).ToListAsync(ct);
        if (apply && !timeDecision.Retained && described.Count > 0)
        {
            foreach (var e in described)
            {
                e.Description = null;
            }

            await db.SaveChangesAsync(ct);
        }

        // ATD-03b (M1): o texto que o cliente mandou pelo aplicativo vira o marcador em todos os orçamentos dele (original, revisões e cópias);
        // o prefixo e o resto do orçamento ficam. Grupo "contato" do terceiro (telefone, e-mail e observações).
        var requested = new List<Quote>();
        if (subject.Kind == PersonalDataSubjectKind.Party && subject.PartyId is { } owner)
        {
            requested = (await db.Quotes.IgnoreQueryFilters()
                    .Where(q => q.PartyId == owner && q.Notes != null
                        && (q.Notes.StartsWith(QuoteRequestRules.NotesPrefix) || q.Notes.StartsWith(QuoteRequestRules.ApiNotesPrefix)))
                    .ToListAsync(ct))
                .Where(q => QuoteRequestRules.HasRequestText(q.Notes) && QuoteRequestRules.RedactRequest(q.Notes, context.Marker) != q.Notes).ToList();
        }

        if (apply && !decision.Retained && requested.Count > 0)
        {
            foreach (var q in requested)
            {
                q.Notes = QuoteRequestRules.RedactRequest(q.Notes, context.Marker);
            }

            await db.SaveChangesAsync(ct);
        }

        plan.Fields(decision, "Texto do pedido de orçamento enviado pelo aplicativo", "commercial.quotes", requested.Count);
        plan.Fields(timeDecision, "Descrição das horas lançadas nos projetos", "commercial.project_time_entries", described.Count);
        plan.Fields(decision, "Nome de quem aceitou o serviço", "commercial.project_acceptances", acceptances.Count);
        var built = plan.Fields(decision, "Destinatário dos orçamentos enviados por e-mail", "commercial.quote_dispatches", dispatches.Count).Build();
        return built.Items.Count == 0 ? null : built;
    }

    /// <summary>Contratos cujo snapshot congelou o titular (usuário) como validador do memorial: casa pelo nome completo gravado no snapshot (<c>validatedByName</c>).</summary>
    private IQueryable<Contract> ValidatorContracts(PersonalDataSubject subject)
    {
        var name = subject.Name?.Trim();
        if (subject.Kind != PersonalDataSubjectKind.User || string.IsNullOrEmpty(name) || !name.Contains(' ', StringComparison.Ordinal) || PersonalDataMarker.IsMarker(name))
        {
            return db.Contracts.Where(_ => false);
        }

        var pattern = "%\"validatedByName\": \"" + PersonalDataQuery.Exact(name) + "\"%";
        return db.Contracts.FromSql($"SELECT * FROM commercial.contracts WHERE snapshot::text ILIKE {pattern}").AsNoTracking();
    }

    /// <summary>Aceites com o nome completo do titular; para o terceiro, só nos projetos dele.</summary>
    private IQueryable<ProjectAcceptance> AcceptancesOf(PersonalDataSubject subject)
    {
        var name = subject.Name?.Trim();
        if (string.IsNullOrEmpty(name) || !name.Contains(' ', StringComparison.Ordinal) || PersonalDataMarker.IsMarker(name))
        {
            return db.ProjectAcceptances.Where(_ => false);
        }

        var exact = PersonalDataQuery.Exact(name);
        var rows = db.ProjectAcceptances.Where(a => a.AcceptedByName != null && EF.Functions.ILike(a.AcceptedByName, exact));
        return subject.Kind == PersonalDataSubjectKind.Party && subject.PartyId is { } party
            ? rows.Where(a => db.Projects.Any(p => p.Id == a.ProjectId && p.PartyId == party))
            : rows;
    }

    /// <summary>Horas lançadas pelo funcionário titular (o funcionário do pedido ou o ligado ao usuário titular).</summary>
    private IQueryable<ProjectTimeEntry> TimeEntriesOf(PersonalDataSubject subject)
    {
        var employeeId = subject.EmployeeId ?? (subject.Kind == PersonalDataSubjectKind.Employee ? subject.Id : null);
        return employeeId is { } id ? db.ProjectTimeEntries.Where(e => e.EmployeeId == id) : db.ProjectTimeEntries.Where(_ => false);
    }

    private static PersonalDataRecord Document(string kind, string number, string status, DateTimeOffset at) =>
        PersonalDataRecord.Of(at, ("Tipo", kind), ("Número", number), ("Situação", status), ("Criado em", PersonalDataMask.At(at)));
}
