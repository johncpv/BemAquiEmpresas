using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Identity.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application.Documents;

/// <summary>Termo gerado (EXE-06 CA 1 e 5): o arquivo do sistema, para baixar pelo <c>/attachments/{id}/content</c>.</summary>
public sealed record AcceptanceTermFile(Guid AttachmentId, string FileName, DateTimeOffset CreatedAt);

/// <summary>Envio do termo (CA 5): destinatário e situação da fila; só para quem pode enviar.</summary>
public sealed record AcceptanceTermSend(Guid Id, string To, EmailStatus Status, string? Error, DateTimeOffset CreatedAt, DateTimeOffset? SentAt);

/// <summary>
/// Diálogo do termo (CA 1 e 5): se dá para gerar e enviar agora (projeto entregue sem aceite) e o motivo quando não dá; os termos gerados e, com
/// <c>projects.approve</c>, os envios (nulo sem a permissão).
/// </summary>
public sealed record AcceptanceTermView(bool Available, string? BlockedReason, IReadOnlyList<AcceptanceTermFile> Terms, IReadOnlyList<AcceptanceTermSend>? Sends);

/// <summary>Contato do cliente com e-mail, para o envio (CA 3).</summary>
public sealed record AcceptanceTermContact(Guid Id, string Name, string Email);

/// <summary>Sugestões do envio (CA 3): os contatos do cliente com e-mail, o contato sugerido (o de cobrança, senão o primeiro) e a mensagem padrão.</summary>
public sealed record AcceptanceTermSendDraft(IReadOnlyList<AcceptanceTermContact> Contacts, Guid? DefaultContactId, string Message);

/// <summary>"Baixar PDF" do termo (CA 1): observações opcionais, até 2.000 caracteres.</summary>
public sealed record AcceptanceTermInput(string? Notes);

/// <summary>"Enviar termo" (CA 3 e 4): observações, o contato do cliente (só o id, nunca o endereço) e a mensagem (até 2.000).</summary>
public sealed record AcceptanceTermSendInput(string? Notes, Guid ContactId, string? Message);

/// <summary>
/// Termo de aceite do projeto de serviço (EXE-06 CA 1 a 5): PDF gerado pelo sistema (QuestPDF, modelo único) gravado como arquivo do projeto
/// (<see cref="OwnerType"/>) e enviado pela fila (<see cref="IEmailSender"/> → Hangfire com o tenant) só ao contato do cliente do contrato, com o
/// limite diário de envios de documentos. O projeto é lido pelo banco do tenant do request: id de outro tenant, 404.
/// </summary>
public sealed class AcceptanceTermService(
    ICommercialDb db, IParties parties, ICompanyIdentity company, PdfFrameFactory frames, IPdfRenderer renderer, AttachmentService attachments, IEmailSender email,
    EmailLogReader emailLogs, EmailDispatchLimiter limiter, ITenantParameters tenantParameters, IUserDirectory users, ICurrentUser currentUser, IPermissionChecker permissions,
    IAuditWriter audit, TimeProvider clock)
{
    public const string OwnerType = "ProjectAcceptanceTerm";
    public const string Template = "project-acceptance-term";
    public const int MessageMaxLength = 2000;

    public async Task<Result<AcceptanceTermView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        return await ViewAsync(loaded.Value, cancellationToken);
    }

    /// <summary>Sugestões do envio (CA 3), com <c>projects.approve</c> na rota: os contatos do cliente do contrato que têm e-mail.</summary>
    public async Task<Result<AcceptanceTermSendDraft>> SendDraftAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var project = loaded.Value;
        var contacts = await ContactsAsync(project, forDisplay: true, cancellationToken);
        var billing = await parties.BillingContactUnmaskedAsync(await PartyIdAsync(project, cancellationToken), cancellationToken);
        var info = await company.GetAsync(cancellationToken);
        var name = EmailAddresses.OneLine(info.TradeName ?? info.LegalName);
        return new AcceptanceTermSendDraft(contacts, contacts.FirstOrDefault(c => c.Id == billing?.Id)?.Id ?? contacts.FirstOrDefault()?.Id,
            $"Olá,\n\nSegue o termo de aceite do projeto {project.Number} em anexo. Por favor, confira, assine e nos devolva.\n\nFicamos à disposição para qualquer dúvida.\n\n{name}");
    }

    /// <summary>"Baixar PDF" (CA 1 e 2): gera o termo, grava como arquivo do sistema do projeto e registra a exportação.</summary>
    public async Task<Result<AcceptanceTermFile>> GenerateAsync(Guid id, AcceptanceTermInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var built = await BuildAsync(id, input.Notes, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var file = built.Value;
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordExportAsync(OwnerType, id.ToString(), "pdf", 1, cancellationToken);
        return new AcceptanceTermFile(file.Id, file.FileName, file.CreatedAt);
    }

    /// <summary>
    /// "Enviar termo" (CA 3 e 4): só a um contato do cliente do contrato com e-mail (422 <c>contactId</c> fora disso, nada enfileirado), sem cópia,
    /// com o limite diário de envios de documentos sob a trava do tenant; gera o termo de novo com as observações e enfileira com o PDF anexo.
    /// </summary>
    public async Task<Result<AcceptanceTermView>> SendAsync(Guid id, AcceptanceTermSendInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var message = (input.Message ?? string.Empty).Trim();
        if (message.Length > MessageMaxLength)
        {
            return QuoteService.Invalid("message", "Escreva a mensagem com até 2.000 caracteres.");
        }

        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var project = loaded.Value;
        var contact = (await ContactsAsync(project, forDisplay: false, cancellationToken)).FirstOrDefault(c => c.Id == input.ContactId);
        if (contact is null)
        {
            return QuoteService.Invalid("contactId", "Escolha um contato do cliente com e-mail cadastrado.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (await limiter.CheckAsync(currentUser.UserId, await tenantParameters.EmailDispatchMaxPerUserDayAsync(cancellationToken), cancellationToken) is { } limit)
        {
            return limit;
        }

        var built = await BuildAsync(id, input.Notes, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var info = await company.GetAsync(cancellationToken);
        var name = EmailAddresses.OneLine(info.TradeName ?? info.LegalName);
        var me = currentUser.UserId;
        var sender = me is { } u ? await users.DisplayNameAsync(u, cancellationToken) : null;
        var replyTo = me is { } r ? await users.EmailOfAsync(r, cancellationToken) : null;
        var model = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tenant_name"] = name, ["project_number"] = project.Number, ["project_name"] = EmailAddresses.OneLine(project.Name), ["message"] = message,
            ["sender_name"] = sender ?? name,
        };
        email.Enqueue(new EmailRequest(Template, contact.Email, model, OwnerType, project.Id, [built.Value.Id], null, replyTo, $"{name} via BemAqui", me));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await ViewAsync(project, cancellationToken);
    }

    private async Task<AcceptanceTermView> ViewAsync(Project project, CancellationToken ct)
    {
        var blocked = await BlockedAsync(project, ct);
        var files = await attachments.ListAsync(OwnerType, project.Id, ct);
        var terms = files.IsSuccess
            ? files.Value.OrderByDescending(f => f.CreatedAt).Select(f => new AcceptanceTermFile(f.Id, f.FileName, f.CreatedAt)).ToList()
            : [];
        IReadOnlyList<AcceptanceTermSend>? sends = await permissions.HasPermissionAsync("projects", "approve", ct)
            ? (await emailLogs.ForAsync(OwnerType, project.Id, ct)).Select(l => new AcceptanceTermSend(l.Id, l.To, l.Status, l.Error, l.CreatedAt, l.SentAt)).ToList()
            : null;
        return new AcceptanceTermView(blocked is null, blocked, terms, sends);
    }

    /// <summary>O termo é do projeto entregue e ainda sem aceite vigente (CA 1 e 4).</summary>
    private async Task<string?> BlockedAsync(Project project, CancellationToken ct)
    {
        if (project.Status != ProjectStatus.Delivered)
        {
            return "O termo de aceite é gerado com o projeto entregue.";
        }

        return await db.ProjectAcceptances.AsNoTracking().AnyAsync(a => a.ProjectId == project.Id && a.RevertedAt == null, ct)
            ? "O cliente já deu o aceite neste projeto."
            : null;
    }

    /// <summary>Gera o PDF e grava o arquivo do sistema na unidade de trabalho (o chamador salva).</summary>
    private async Task<Result<Attachment>> BuildAsync(Guid id, string? notes, CancellationToken ct)
    {
        var trimmed = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmed is { Length: > AcceptanceTermPdf.NotesMaxLength })
        {
            return QuoteService.Invalid("notes", "Escreva as observações com até 2.000 caracteres.");
        }

        var loaded = await LoadAsync(id, ct);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var project = loaded.Value;
        if (await BlockedAsync(project, ct) is { } blocked)
        {
            return Error.Conflict("acceptance_term_unavailable", blocked);
        }

        var contract = await db.Contracts.AsNoTracking().FirstAsync(c => c.Id == project.ContractId, ct);
        var party = await parties.FindUnmaskedAsync(contract.PartyId, ct);
        var stages = await db.ProjectServiceStages.AsNoTracking().Where(s => s.ProjectId == project.Id).OrderBy(s => s.Sequence).ToListAsync(ct);
        var stageIds = stages.Select(s => s.Id).ToList();
        var checks = (await db.ProjectServiceStageChecks.AsNoTracking().Where(c => stageIds.Contains(c.StageId)).OrderBy(c => c.Sequence).ToListAsync(ct))
            .ToLookup(c => c.StageId);
        var items = await db.ProjectItems.AsNoTracking().Where(i => i.ProjectId == project.Id).OrderBy(i => i.Sequence).ToListAsync(ct);
        var model = new AcceptanceTermPdfModel(
            project.Number, project.Name, contract.Number, party?.LegalName ?? "—", party?.Document, project.DeliveredOn, BusinessTime.Today(clock),
            stages.Select(s => new AcceptanceTermStage(s.Code, s.Name, AcceptanceTermPdf.RoleText(s.Role), AcceptanceTermPdf.StatusText(s.Status), s.CompletedOn,
                checks[s.Id].Select(c => new AcceptanceTermCheck(c.Text, AcceptanceTermPdf.CheckText(c.Result))).ToList())).ToList(),
            items.Select(i => new AcceptanceTermItem(i.Sequence, i.Description, i.Quantity)).ToList(),
            trimmed);
        var bytes = await renderer.RenderAsync(new AcceptanceTermPdfDocument(await frames.CreateAsync(ct), model), ct);
        var count = await attachments.CountAsync(OwnerType, [project.Id], ct);
        return await attachments.StoreGeneratedAsync(OwnerType, project.Id, AcceptanceTermPdf.FileName(project.Number, count + 1), "application/pdf", bytes, ct);
    }

    /// <summary>Contatos do cliente do contrato com e-mail válido (CA 3 e 4): a única lista de destinatários possível.</summary>
    /// <remarks>
    /// MKT-00o (revisão 2): o envio usa o contato inteiro; a lista mostrada a quem não vê o comprador do canal leva o nome reduzido e o e-mail oculto, e o
    /// contato continua escolhível pelo id.
    /// </remarks>
    private async Task<List<AcceptanceTermContact>> ContactsAsync(Project project, bool forDisplay, CancellationToken ct)
    {
        var partyId = await PartyIdAsync(project, ct);
        var full = (await parties.ContactsUnmaskedAsync(partyId, ct)).Where(c => EmailAddresses.IsPlain(c.Email)).ToList();
        var shown = forDisplay && full.Count > 0 ? (await parties.ContactsAsync(partyId, ct)).ToDictionary(c => c.Id) : null;
        return full.Select(c => shown is not null && shown.TryGetValue(c.Id, out var m) && m.Email is null
                ? new AcceptanceTermContact(c.Id, m.Name, "•••")
                : new AcceptanceTermContact(c.Id, c.Name, c.Email!.Trim()))
            .ToList();
    }

    private async Task<Guid> PartyIdAsync(Project project, CancellationToken ct) =>
        await db.Contracts.AsNoTracking().Where(c => c.Id == project.ContractId).Select(c => c.PartyId).FirstAsync(ct);

    /// <summary>Projeto do tenant do request (404 fora dele) e de serviço (409 no de fabricação: a Konebras não muda).</summary>
    private async Task<Result<Project>> LoadAsync(Guid id, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (project is null)
        {
            return ProjectService.NotFound();
        }

        return project.ExecutionKind != ExecutionKind.Service
            ? Error.Conflict("not_a_service_project", "O termo de aceite é do projeto de serviço.")
            : project;
    }
}
