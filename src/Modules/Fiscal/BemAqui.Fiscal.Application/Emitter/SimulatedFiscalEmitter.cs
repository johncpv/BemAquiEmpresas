using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Identity.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application.Emitter;

/// <summary>
/// Emissor fiscal simulado da empresa de teste (INT-12b CA 6, 7 e 12): implementação local de <see cref="IFiscalEmitter"/>, sem rede, devolvida pelo
/// <see cref="FiscalEmitterAccess"/> só em empresa de teste. A primeira linha de cada operação é <see cref="SandboxGuard.Require"/> (fora de empresa de
/// teste, lança: falha fechada). Sem tabela própria: o estado sai das notas locais (<c>fiscal.outgoing_invoices</c>, eventos e números gastos) e da
/// própria chave (série e número estão nela). Regras em <see cref="SimulatedFiscalRules"/>: chave com CNPJ fictício, série 999 e dígito inválido;
/// protocolo <c>SIM…</c>; XML com <c>tpAmb</c> 2, sem assinatura e com o marcador; total ,81 rejeita (999), ,82 fica indisponível
/// (<c>fiscal_unavailable</c>), o resto é autorizado na hora. Número: o maior da série 999 (notas e números gastos) + 1, e na NFS-e o maior das NFS-e + 1.
/// A resposta volta pelo mesmo caminho do 201/422 do Emissor (envio → conciliador → efeitos), então os avisos <c>invoice.*</c> saem como em produção.
/// </summary>
public sealed class SimulatedFiscalEmitter(IFiscalDb db, IPdfRenderer renderer, ITenantContext tenant, ICompanyFiscalProfile company, TimeProvider clock) : IFiscalEmitter
{
    public const string AccountName = "Emissor simulado (ambiente de teste)";
    public const string PreviewWarning = "Emissor simulado: a nota não vai à SEFAZ e não tem valor fiscal.";
    public const string CertificateMessage = "O emissor simulado não recebe certificado: no ambiente de teste, certificado real não é aceito.";
    public const string NotFoundMessage = "O emissor simulado não encontrou a nota nesta empresa de teste.";

    private static readonly string[] Scopes = [FiscalScopes.Read, FiscalScopes.IssueNfe, FiscalScopes.NfeEvents, NfseRules.EmitScope];

    public async Task<Result<NfePreview>> PreviewAsync(NfeIssueRequest request, CancellationToken cancellationToken = default)
    {
        Guard();
        ArgumentNullException.ThrowIfNull(request);
        var number = await NextNfeNumberAsync(cancellationToken);
        return new NfePreview(SimulatedFiscalRules.AccessKey(clock.GetUtcNow(), number, "previa-" + number.ToString(CultureInfo.InvariantCulture)), number, SimulatedFiscalRules.Series,
            [PreviewWarning]);
    }

    public async Task<Result<NfeDocument>> IssueNfeAsync(NfeIssueRequest request, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        Guard();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);
        var documentId = SimulatedFiscalRules.DocumentId(TenantId(), idempotencyKey);
        if (await FindAsync(i => i.EmitterDocumentId == documentId, cancellationToken) is { AccessKey: not null } existing)
        {
            return Document(existing); // reenvio com a mesma chave: o mesmo documento, como no Emissor
        }

        var local = SimulatedFiscalRules.InvoiceIdOf(idempotencyKey) is { } invoiceId ? await FindAsync(i => i.Id == invoiceId, cancellationToken) : null;
        var outcome = SimulatedFiscalRules.OutcomeOf(local?.TotalAmount ?? SimulatedFiscalRules.NoteTotal(request));
        if (outcome == SimulatedOutcome.Unavailable)
        {
            return Error.Unavailable(FiscalErrorCodes.Unavailable, SimulatedFiscalRules.UnavailableMessage);
        }

        var now = clock.GetUtcNow();
        var number = await NextNfeNumberAsync(cancellationToken);
        var key = SimulatedFiscalRules.AccessKey(now, number, idempotencyKey);
        return outcome == SimulatedOutcome.Rejected
            ? new NfeDocument(documentId, FiscalDocumentStatus.Rejected, key, SimulatedFiscalRules.Series, number, null, null, Rejection(), now)
            : new NfeDocument(documentId, FiscalDocumentStatus.Authorized, key, SimulatedFiscalRules.Series, number, SimulatedFiscalRules.Protocol(1, now, number), now, null, now);
    }

    public Task<Result<NfeDocument>> GetNfeAsync(string accessKey, CancellationToken cancellationToken = default) => StateAsync(accessKey, cancellationToken);

    public Task<Result<NfeDocument>> ForceConsultAsync(string accessKey, CancellationToken cancellationToken = default) => StateAsync(accessKey, cancellationToken);

    public async Task<Result<FiscalFile>> GetXmlAsync(string accessKey, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await IssuedAsync(accessKey, cancellationToken) is not { } invoice)
        {
            return NotFound();
        }

        var content = SimulatedFiscalRules.NfeXml(invoice.AccessKey!, invoice.Number ?? 0, invoice.NatureOfOperation, invoice.TotalAmount, invoice.AuthorizedAt ?? invoice.CreatedAt,
            invoice.Protocol, invoice.AuthorizedAt);
        return new FiscalFile(content, "application/xml", invoice.AccessKey + "-nfe.xml");
    }

    public async Task<Result<FiscalFile>> GetDanfePdfAsync(string accessKey, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await IssuedAsync(accessKey, cancellationToken) is not { } invoice)
        {
            return NotFound();
        }

        var lines = await db.OutgoingInvoiceItems.AsNoTracking().Where(i => i.InvoiceId == invoice.Id).OrderBy(i => i.Sequence)
            .Select(i => new SimulatedFiscalPdfLine(i.Code, i.Description, i.Quantity, i.Total)).ToListAsync(cancellationToken);
        var model = new SimulatedFiscalPdfModel("DANFE simulado", invoice.Number?.ToString(CultureInfo.InvariantCulture), SimulatedFiscalRules.Series, invoice.AccessKey, invoice.Protocol, null,
            invoice.RecipientName, invoice.TotalAmount, lines, invoice.Status == OutgoingInvoiceStatus.Cancelled);
        return new FiscalFile(await RenderAsync(model, cancellationToken), "application/pdf", invoice.AccessKey + "-danfe.pdf");
    }

    public async Task<Result<NfeEventResult>> CancelNfeAsync(string accessKey, string justification, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await IssuedAsync(accessKey, cancellationToken) is not { } invoice)
        {
            return NotFound();
        }

        if (invoice.Status == OutgoingInvoiceStatus.Cancelled && invoice.CancellationProtocol is not null)
        {
            var registered = await EventsOfAsync(invoice, cancellationToken);
            return registered.LastOrDefault(e => e.Type == NfeEventType.Cancellation) is { } previous ? previous : Event(NfeEventType.Cancellation, invoice.Number ?? 0);
        }

        return Event(NfeEventType.Cancellation, invoice.Number ?? 0);
    }

    public async Task<Result<NfeEventResult>> CorrectNfeAsync(string accessKey, string correction, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await IssuedAsync(accessKey, cancellationToken) is not { Status: OutgoingInvoiceStatus.Authorized } invoice)
        {
            return NotFound();
        }

        return Event(NfeEventType.CorrectionLetter, invoice.Number ?? 0);
    }

    public Task<Result<NumberRangeInvalidationResult>> InvalidateRangeAsync(NumberRangeInvalidation request, CancellationToken cancellationToken = default)
    {
        Guard();
        ArgumentNullException.ThrowIfNull(request);
        var result = new NumberRangeInvalidationResult(true, request.Series, request.FirstNumber, request.LastNumber,
            SimulatedFiscalRules.Protocol(3, clock.GetUtcNow(), request.LastNumber), 102, "Inutilização homologada (" + SimulatedFiscalRules.Marker + ")", null);
        return Task.FromResult(Result<NumberRangeInvalidationResult>.Success(result));
    }

    public async Task<Result<IReadOnlyList<NfeEventResult>>> GetEventsAsync(string accessKey, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await IssuedAsync(accessKey, cancellationToken) is not { } invoice)
        {
            return NotFound();
        }

        return Result<IReadOnlyList<NfeEventResult>>.Success(await EventsOfAsync(invoice, cancellationToken));
    }

    public async Task<Result<FiscalFile>> GetEventXmlAsync(string accessKey, Guid eventId, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await IssuedAsync(accessKey, cancellationToken) is not { } invoice)
        {
            return NotFound();
        }

        var events = await EventsOfAsync(invoice, cancellationToken);
        if (events.FirstOrDefault(e => e.Id == eventId) is not { } evt)
        {
            return NotFound();
        }

        return new FiscalFile(SimulatedFiscalRules.EventXml(invoice.AccessKey!, evt.Type, evt.Protocol, evt.RegisteredAt), "application/xml",
            invoice.AccessKey + "-evento-" + eventId.ToString("N")[..8] + ".xml");
    }

    public Task<Result<SefazStatus>> SefazStatusAsync(string? issuerDocument, CancellationToken cancellationToken = default)
    {
        Guard();
        return Task.FromResult(Result<SefazStatus>.Success(new SefazStatus(true, "SP", "homologacao", AccountName + ": responde na hora.", 0, null, clock.GetUtcNow())));
    }

    public async Task<Result<EmitterAccount>> GetAccountAsync(CancellationToken cancellationToken = default)
    {
        Guard();
        var profile = await company.GetFiscalProfileAsync(cancellationToken);
        var tenantId = TenantId();
        var city = profile.CityIbge is { Length: 7 } ibge ? ibge : null;
        // Sem certificado (Present = false): no ambiente de teste não há A1, e o simulado não aceita um (CA 7).
        var issuer = new EmitterIssuer(SandboxDocuments.CompanyCnpj, profile.LegalName, profile.State ?? "SP", city ?? string.Empty, FiscalEnvironment.Homologation, true,
            new EmitterCertificate(false, null, null, null, null, null, false));
        return new EmitterAccount(SimulatedFiscalRules.DocumentId(tenantId, "conta"), AccountName, tenantId, Scopes, false, null, [issuer], city is null ? [] : [city]);
    }

    /// <summary>Sempre falha (CA 7): certificado real não entra no ambiente de teste, nem por aqui.</summary>
    public Task<Result<CertificateUploadResult>> UploadCertificateAsync(string issuerDocument, ReadOnlyMemory<byte> pfx, Secret password, CancellationToken cancellationToken = default)
    {
        Guard();
        return Task.FromResult(Result<CertificateUploadResult>.Failure(SandboxErrors.LiveOnly(CertificateMessage)));
    }

    public async Task<Result<NfseDocument>> IssueNfseAsync(NfseIssueRequest request, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        Guard();
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(idempotencyKey);
        var documentId = SimulatedFiscalRules.DocumentId(TenantId(), idempotencyKey);
        if (await FindAsync(i => i.EmitterDocumentId == documentId, cancellationToken) is { } existing)
        {
            return Nfse(existing);
        }

        var outcome = SimulatedFiscalRules.OutcomeOf(request.Service.ServicesAmount);
        if (outcome == SimulatedOutcome.Unavailable)
        {
            return Error.Unavailable(FiscalErrorCodes.Unavailable, SimulatedFiscalRules.UnavailableMessage);
        }

        if (outcome == SimulatedOutcome.Rejected)
        {
            return new NfseDocument(documentId, FiscalDocumentStatus.Rejected, null, null, null, Rejection());
        }

        var number = await NextNfseNumberAsync(cancellationToken);
        return new NfseDocument(documentId, FiscalDocumentStatus.Authorized, number.ToString(CultureInfo.InvariantCulture), SimulatedFiscalRules.VerificationCode(idempotencyKey), null, null);
    }

    public Task<Result<NfseDocument>> GetNfseAsync(Guid documentId, CancellationToken cancellationToken = default) => NfseStateAsync(documentId, cancellationToken);

    public Task<Result<NfseDocument>> ForceConsultNfseAsync(Guid documentId, CancellationToken cancellationToken = default) => NfseStateAsync(documentId, cancellationToken);

    public async Task<Result<FiscalFile>> GetNfseXmlAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await NfseIssuedAsync(documentId, cancellationToken) is not { } invoice)
        {
            return NotFound();
        }

        var content = SimulatedFiscalRules.NfseXml(invoice.Number ?? 0, invoice.VerificationCode ?? string.Empty, invoice.TotalAmount, invoice.AuthorizedAt ?? invoice.CreatedAt);
        return new FiscalFile(content, "application/xml", documentId.ToString("D") + "-nfse.xml");
    }

    public async Task<Result<FiscalFile>> GetNfsePdfAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        Guard();
        if (await NfseIssuedAsync(documentId, cancellationToken) is not { } invoice)
        {
            return NotFound();
        }

        var model = new SimulatedFiscalPdfModel("NFS-e simulada", invoice.Number?.ToString(CultureInfo.InvariantCulture), null, null, null, invoice.VerificationCode, invoice.RecipientName,
            invoice.TotalAmount, [], invoice.Status == OutgoingInvoiceStatus.Cancelled);
        return new FiscalFile(await RenderAsync(model, cancellationToken), "application/pdf", documentId.ToString("D") + "-nfse.pdf");
    }

    // ---------- apoio ----------

    /// <summary>Segunda barreira (CA 6): só empresa de teste resolvida; o resto lança.</summary>
    private void Guard() => SandboxGuard.Require(tenant);

    private Guid TenantId() => SandboxEffects.Of(tenant)!.Tenant.Id;

    private static FiscalRejection Rejection() => new(SimulatedFiscalRules.RejectionCode, SimulatedFiscalRules.RejectionReason, SimulatedFiscalRules.RejectionAction);

    private static Error NotFound() => Error.NotFound(FiscalErrorCodes.NotFound, NotFoundMessage);

    private NfeEventResult Event(NfeEventType type, long number)
    {
        var now = clock.GetUtcNow();
        return new NfeEventResult(Guid.CreateVersion7(), type, true, SimulatedFiscalRules.Protocol(2, now, number), 135, "Evento registrado (" + SimulatedFiscalRules.Marker + ")", null, now);
    }

    /// <summary>A nota local (as mudanças ainda não gravadas do escopo valem: o conciliador pede o XML e o DANFE antes do <c>SaveChanges</c>).</summary>
    private async Task<OutgoingInvoice?> FindAsync(System.Linq.Expressions.Expression<Func<OutgoingInvoice, bool>> predicate, CancellationToken ct) =>
        db.OutgoingInvoices.Local.FirstOrDefault(predicate.Compile()) ?? await db.OutgoingInvoices.FirstOrDefaultAsync(predicate, ct);

    /// <summary>NF-e emitida por este simulado (tem chave e documento); chave fora do formato, de outra empresa ou desconhecida: nada.</summary>
    private async Task<OutgoingInvoice?> IssuedAsync(string accessKey, CancellationToken ct)
    {
        if (accessKey is not { Length: 44 } || !accessKey.All(char.IsAsciiDigit))
        {
            return null;
        }

        return await FindAsync(i => i.AccessKey == accessKey && i.Type == InvoiceType.NFe, ct) is { EmitterDocumentId: not null } invoice ? invoice : null;
    }

    private async Task<OutgoingInvoice?> NfseIssuedAsync(Guid documentId, CancellationToken ct) =>
        await FindAsync(i => i.EmitterDocumentId == documentId && i.Type == InvoiceType.NFSe, ct) is { Status: OutgoingInvoiceStatus.Authorized or OutgoingInvoiceStatus.Cancelled } invoice
            ? invoice
            : null;

    private async Task<Result<NfeDocument>> StateAsync(string accessKey, CancellationToken ct)
    {
        Guard();
        return await IssuedAsync(accessKey, ct) is { } invoice ? Document(invoice) : NotFound();
    }

    private async Task<Result<NfseDocument>> NfseStateAsync(Guid documentId, CancellationToken ct)
    {
        Guard();
        return await FindAsync(i => i.EmitterDocumentId == documentId && i.Type == InvoiceType.NFSe, ct) is { } invoice ? Nfse(invoice) : NotFound();
    }

    private static NfeDocument Document(OutgoingInvoice invoice) => new(invoice.EmitterDocumentId!.Value, StatusOf(invoice), invoice.AccessKey, invoice.Series ?? SimulatedFiscalRules.Series,
        invoice.Number ?? 0, invoice.Protocol, invoice.AuthorizedAt,
        invoice.Status == OutgoingInvoiceStatus.Rejected ? new FiscalRejection(invoice.RejectionCode ?? SimulatedFiscalRules.RejectionCode, invoice.RejectionReason ?? SimulatedFiscalRules.RejectionReason,
            invoice.SuggestedAction) : null,
        invoice.CreatedAt);

    private static NfseDocument Nfse(OutgoingInvoice invoice) => new(invoice.EmitterDocumentId!.Value, StatusOf(invoice), invoice.Number?.ToString(CultureInfo.InvariantCulture),
        invoice.VerificationCode, null,
        invoice.Status == OutgoingInvoiceStatus.Rejected ? new FiscalRejection(invoice.RejectionCode ?? SimulatedFiscalRules.RejectionCode, invoice.RejectionReason ?? SimulatedFiscalRules.RejectionReason,
            invoice.SuggestedAction) : null);

    private static FiscalDocumentStatus StatusOf(OutgoingInvoice invoice) => invoice.Status switch
    {
        OutgoingInvoiceStatus.Authorized => FiscalDocumentStatus.Authorized,
        OutgoingInvoiceStatus.Cancelled => FiscalDocumentStatus.Cancelled,
        OutgoingInvoiceStatus.Rejected => FiscalDocumentStatus.Rejected,
        OutgoingInvoiceStatus.Denied => FiscalDocumentStatus.Denied,
        OutgoingInvoiceStatus.ContingencyPending => FiscalDocumentStatus.ContingencyPending,
        _ => FiscalDocumentStatus.Processing,
    };

    private async Task<IReadOnlyList<NfeEventResult>> EventsOfAsync(OutgoingInvoice invoice, CancellationToken ct)
    {
        // O evento recém-registrado ainda não foi gravado (os efeitos pedem o XML dele na mesma unidade de trabalho): vale o do escopo.
        var stored = await db.FiscalEvents.AsNoTracking()
            .Where(e => e.InvoiceId == invoice.Id && e.Status == FiscalEventStatus.Registered && e.EmitterEventId != null && e.Type != FiscalEventType.Invalidation)
            .ToListAsync(ct);
        var events = db.FiscalEvents.Local
            .Where(e => e.InvoiceId == invoice.Id && e.Status == FiscalEventStatus.Registered && e.EmitterEventId != null && e.Type != FiscalEventType.Invalidation)
            .Concat(stored).DistinctBy(e => e.EmitterEventId).OrderBy(e => e.RegisteredAt).ToList();
        return events.Select(e => new NfeEventResult(e.EmitterEventId!.Value, e.Type == FiscalEventType.Cancel ? NfeEventType.Cancellation : NfeEventType.CorrectionLetter, true, e.Protocol, 135,
            null, null, e.RegisteredAt ?? e.RequestedAt)).ToList();
    }

    /// <summary>Próximo número da série 999: o maior entre as NF-e e os números gastos (rejeitada, denegada) da série, mais 1.</summary>
    private async Task<long> NextNfeNumberAsync(CancellationToken ct)
    {
        const int series = SimulatedFiscalRules.Series;
        var invoices = await db.OutgoingInvoices.AsNoTracking().Where(i => i.Type == InvoiceType.NFe && i.Series == series).MaxAsync(i => i.Number, ct) ?? 0;
        var gaps = await db.NumberGaps.AsNoTracking().Where(g => g.Series == series).Select(g => (long?)g.Number).MaxAsync(ct) ?? 0;
        var local = db.OutgoingInvoices.Local.Where(i => i.Type == InvoiceType.NFe && i.Series == series).Select(i => i.Number ?? 0).DefaultIfEmpty(0).Max();
        return Math.Max(Math.Max(invoices, gaps), local) + 1;
    }

    private async Task<long> NextNfseNumberAsync(CancellationToken ct)
    {
        var stored = await db.OutgoingInvoices.AsNoTracking().Where(i => i.Type == InvoiceType.NFSe).MaxAsync(i => i.Number, ct) ?? 0;
        var local = db.OutgoingInvoices.Local.Where(i => i.Type == InvoiceType.NFSe).Select(i => i.Number ?? 0).DefaultIfEmpty(0).Max();
        return Math.Max(stored, local) + 1;
    }

    private async Task<byte[]> RenderAsync(SimulatedFiscalPdfModel model, CancellationToken ct)
    {
        var profile = await company.GetFiscalProfileAsync(ct);
        var document = SandboxDocuments.CompanyCnpj;
        var formatted = $"{document[..2]}.{document[2..5]}.{document[5..8]}/{document[8..12]}-{document[12..]}";
        var frame = new PdfFrame(new PdfCompany(profile.LegalName, profile.LegalName, formatted, profile.Address, null, null, true), AccountName, clock.GetUtcNow());
        return await renderer.RenderAsync(new SimulatedFiscalPdfDocument(frame, model), ct);
    }
}
