using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Identity.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application.Documents;

/// <summary>
/// PDF e envio do orçamento (COM-03): o PDF sai do DTO sem custo, é gravado como anexo do sistema da revisão e vai por e-mail
/// pela fila, com cópia e "Responder para" de quem enviou.
/// </summary>
public sealed partial class QuoteDocumentService(
    ICommercialDb db, QuoteService quotes, IParties parties, IItems items, ICompanyIdentity company, PdfFrameFactory frames, IPdfRenderer renderer, AttachmentService attachments,
    IEmailSender email, EmailLogReader emailLogs, EmailDispatchLimiter limiter, ITenantParameters tenantParameters, IUserDirectory users, ICurrentUser currentUser,
    IEventPublisher events, IAuditWriter audit, TimeProvider clock, QuoteTermsService terms, IPartyLogos partyLogos,
    QuoteConfigurationGate configGate, QuoteSpecificationService specifications)
{
    public const string OwnerType = "Quote";
    public const int MaxItems = 300;

    /// <summary>Limite do tenant, somado com os pedidos de compra (CMP-03b CA 5, <see cref="EmailDispatchLimiter"/>).</summary>
    public const int DailyLimit = EmailDispatchLimiter.TenantDailyLimit;

    /// <summary>Gerar PDF (CA 1 a 5): 422 acima de 300 itens ou observações acima de 2.000 caracteres, antes de gerar.</summary>
    public async Task<Result<AttachmentDto>> GeneratePdfAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var built = await BuildAsync(id, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var stored = await StoreAsync(built.Value, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new AttachmentDto(stored.Id, stored.FileName, stored.ContentType, stored.Size, stored.ScanStatus, stored.CreatedAt, Origin: stored.Origin);
    }

    /// <summary>
    /// "Baixar PDF" do cabeçalho (EXP-03 CA 7 e 8): o mesmo montador do "Gerar PDF", da revisão corrente, gerado na hora e <b>sem</b> gravar
    /// anexo; nome <c>{número}-rev{n}.pdf</c>. O download fica na auditoria de exportação.
    /// </summary>
    public async Task<Result<(byte[] Content, string FileName)>> PdfAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var built = await BuildAsync(id, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var (quote, model) = built.Value;
        var bytes = await renderer.RenderAsync(new QuotePdfDocument(await FrameAsync(quote, cancellationToken), model), cancellationToken);
        await audit.RecordExportAsync(OwnerType, quote.Id.ToString(), "pdf", model.Items.Count, cancellationToken);
        return (bytes, $"{quote.Number}-rev{quote.Revision}.pdf");
    }

    private async Task<Attachment> StoreAsync((Quote Quote, QuotePdfModel Model) built, CancellationToken ct)
    {
        var bytes = await renderer.RenderAsync(new QuotePdfDocument(await FrameAsync(built.Quote, ct), built.Model), ct);
        return await attachments.StoreGeneratedAsync(OwnerType, built.Quote.Id, $"{built.Quote.Number}-rev{built.Quote.Revision}.pdf", "application/pdf", bytes, ct);
    }

    /// <summary>CAD-07 CA 6 e 7: o logo do cliente ao lado do da empresa; aprovado, o congelado na aprovação.</summary>
    private async Task<PdfFrame> FrameAsync(Quote quote, CancellationToken ct) =>
        await frames.CreateAsync(ct) with { PartyLogo = await partyLogos.ForDocumentAsync(quote.PartyId, quote.Status == QuoteStatus.Approved, quote.PartyLogoId, ct) };

    private async Task<Result<(Quote Quote, QuotePdfModel Model)>> BuildAsync(Guid id, CancellationToken ct)
    {
        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(q => q.Id == id, ct);
        if (quote is null)
        {
            return QuoteService.NotFound();
        }

        var detail = (await quotes.GetAsync(id, ct)).Value;
        if (detail.Items.Count > MaxItems)
        {
            return QuoteService.Invalid("items", $"O PDF aceita até {MaxItems} itens.");
        }

        if (detail.Notes is { Length: > BemAqui.Commercial.Domain.QuoteRequestRules.NotesMaxLength })
        {
            return QuoteService.Invalid("notes", "As observações do PDF têm até 2.200 caracteres.");
        }

        // CFG-03d: a especificação do memorial aplicado vira bloco do item; sem item configurado, o PDF não muda. O teto de linhas conta o bloco.
        var specs = await specifications.ForQuoteAsync(quote, ct);
        if (specs.Count > 0 && detail.Items.Count + specs.Values.Sum(c => SpecificationPdf.Build(c).LineCount) > MaxItems)
        {
            return QuoteService.Invalid("items", $"O PDF aceita até {MaxItems} linhas (itens e especificações técnicas).");
        }

        var conditions = (await quotes.ConditionsAsync(id, ct)).Value;
        var units = (await items.FindAsync(detail.Items.Where(i => i.ItemId != null).Select(i => i.ItemId!.Value).Distinct().ToList(), ct)).ToDictionary(i => i.Id, i => i.UnitCode);
        var party = await parties.FindUnmaskedAsync(quote.PartyId, ct);
        var contact = quote.ContactId is { } c ? (await parties.ContactsUnmaskedAsync(quote.PartyId, ct)).FirstOrDefault(x => x.Id == c) : null;
        var site = quote.SiteAddressId is { } s ? (await parties.AddressesUnmaskedAsync(quote.PartyId, ct)).FirstOrDefault(x => x.Id == s) : null;
        var model = new QuotePdfModel(
            quote.Number, quote.Revision, BusinessTime.Today(clock),
            new QuotePdfCustomer(party is null ? detail.PartyName : party.TradeName ?? party.LegalName, party?.Document, site is null ? null : $"{site.Street}, {site.Number} — {site.District} — {site.City}/{site.State}",
                contact is null ? null : string.Join(" · ", new[] { contact.Name, contact.Email, contact.Phone }.Where(x => !string.IsNullOrWhiteSpace(x)))),
            detail.Items.Where(i => !i.IsSubscription).Select(i => new QuotePdfItem(i.Sequence, i.Description, i.Quantity, i.ItemId is { } it ? units.GetValueOrDefault(it) : null, i.UnitPrice, i.Total,
                specs.TryGetValue(i.Id, out var spec) ? SpecificationPdf.Build(spec) : null)).ToList(),
            detail.TotalPrice,
            conditions.Milestones.Select(m => new QuotePdfMilestone(m.Description, m.Percent, m.Amount, When(m, detail.ExecutionKind))).ToList(),
            detail.ValidUntil, detail.DeliveryDays, detail.Notes);
        var (mark, notice) = QuotePdf.Mark(quote.Status, quote.ValidUntil, quote.ExpiredAt);
        // REC-01a CA 11: o bloco "Assinatura" só existe com plano (sem plano, o PDF não muda).
        var plans = await db.QuoteSubscriptions.AsNoTracking().Where(s => s.QuoteId == id).ToListAsync(ct);
        var blocks = plans.Count == 0 ? null : detail.Items.Where(i => i.IsSubscription).Join(plans, i => i.Id, p => p.QuoteItemId, (i, p) =>
            SubscriptionPdf.Block(i.Description, p.Terms, detail.ExecutionKind, MilestoneStages.NameOf(conditions.Stages ?? [], p.TriggerStageCode), null, i.Quantity, i.UnitPrice)).ToList();
        // COM-10a CA 14: termos do orçamento (congelados no aprovado); sem termos, nada muda.
        return (quote, model with { Mark = mark, Notice = notice, Subscriptions = blocks, Terms = await terms.QuoteBlocksAsync(quote, ct) });
    }

    // EXE-01b CA 15: no serviço, "aceite do cliente" e "conclusão da execução (antes: fabricação concluída)".
    internal static string When(QuoteMilestoneView m, ExecutionKind kind) => m.Trigger == MilestoneTrigger.Date
        ? $"em {m.DueDate:dd/MM/yyyy}"
        : $"{(m.DaysAfterEvent is > 0 ? $"{m.DaysAfterEvent} dias após " : "na ")}{(kind == ExecutionKind.Service ? MilestoneEventLabels.Lower(m.TriggerEvent, kind, m.TriggerStageCode, m.TriggerStageName) : m.TriggerEvent switch
        {
            TriggerEvent.Signature => "assinatura do contrato",
            TriggerEvent.FabricationDone => "fabricação concluída",
            TriggerEvent.Delivered => "entrega",
            _ => "aceite técnico",
        })}";
}
