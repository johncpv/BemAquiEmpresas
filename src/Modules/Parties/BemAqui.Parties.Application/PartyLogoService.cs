using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using BemAqui.BuildingBlocks.Pdf;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Parties.Application;

/// <summary>Logo atual do terceiro na ficha (CAD-07 CA 1): id e se ainda espera o antivírus.</summary>
public sealed record PartyLogoDto(Guid? LogoId, bool Pending);

/// <summary>
/// Logo do terceiro (CAD-07): dono <c>PartyLogo</c> (PNG, JPG ou WebP, 1 MB, 1024 px, 1 MP; regras da UX-01; SVG nunca, o navegador converte), só pela rota do terceiro.
/// Enviar aponta o terceiro para o anexo novo (auditado em <c>Party.LogoAttachmentId</c>); remover desfaz o vínculo. O logo anterior (removido ou
/// trocado) fica só se algum documento aprovado o congelou (<see cref="IPartyLogoReferences"/>); senão o arquivo é apagado (revisão de segurança B3). Ler e baixar conferem o par terceiro + logo (IDOR).
/// </summary>
public sealed class PartyLogoService(IPartiesDb db, AttachmentService attachments, ITenantContext tenant, IEnumerable<IPartyLogoReferences> references,
    ILogger<PartyLogoService> logger) : IPartyLogos
{
    public const string Owner = "PartyLogo";

    public async Task<Result<PartyLogoDto>> UploadAsync(Guid partyId, string fileName, Stream content, CancellationToken cancellationToken = default)
    {
        var party = await db.Parties.FirstOrDefaultAsync(p => p.Id == partyId, cancellationToken);
        if (party is null)
        {
            return PartyService.NotFound();
        }

        if (party.AnonymizedAt is not null)
        {
            return PartyService.Anonymized();
        }

        var uploaded = await attachments.UploadCheckedAsync(Owner, partyId, fileName, content, (tenant.Tenant?.Id ?? Guid.Empty).ToString("N"), cancellationToken);
        if (uploaded.IsFailure)
        {
            return uploaded.Error!;
        }

        var previous = party.LogoAttachmentId;
        party.LogoAttachmentId = uploaded.Value.Id;
        await DiscardIfUnusedAsync(partyId, previous, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new PartyLogoDto(uploaded.Value.Id, uploaded.Value.ScanStatus != ScanStatus.Clean);
    }

    public async Task<Result<PartyLogoDto>> RemoveAsync(Guid partyId, CancellationToken cancellationToken = default)
    {
        var party = await db.Parties.FirstOrDefaultAsync(p => p.Id == partyId, cancellationToken);
        if (party is null)
        {
            return PartyService.NotFound();
        }

        if (party.AnonymizedAt is not null)
        {
            return PartyService.Anonymized();
        }

        var previous = party.LogoAttachmentId;
        party.LogoAttachmentId = null;
        await DiscardIfUnusedAsync(partyId, previous, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new PartyLogoDto(null, false);
    }

    /// <summary>Marcador do arquivo apagado (o nome original não fica).</summary>
    public const string RemovedMarker = "logo-removido";

    /// <summary>Logo que saiu do terceiro: apaga o arquivo quando nenhum documento aprovado o congelou (B3); o chamador salva.</summary>
    private async Task DiscardIfUnusedAsync(Guid partyId, Guid? logoId, CancellationToken cancellationToken)
    {
        if (logoId is not { } id)
        {
            return;
        }

        foreach (var module in references)
        {
            if (await module.IsReferencedAsync(id, cancellationToken))
            {
                return;
            }
        }

        await attachments.RemoveContentAsync(Owner, partyId, id, RemovedMarker, cancellationToken);
    }

    /// <summary>
    /// Download pela rota do terceiro: o logo precisa ser deste terceiro (outro = 404) e estar limpo. Terceiro anonimizado (LGPD) = 404 (revisão de
    /// segurança M1).
    /// </summary>
    public async Task<Result<AttachmentContent>> DownloadAsync(Guid partyId, Guid logoId, CancellationToken cancellationToken = default) =>
        await db.Parties.AnyAsync(p => p.Id == partyId && p.AnonymizedAt == null, cancellationToken)
            ? await attachments.DownloadCheckedAsync(Owner, partyId, logoId, cancellationToken)
            : PartyService.NotFound();

    /// <summary>Situação do logo atual de cada terceiro (para a ficha e a lista): o id só quando limpo; pendente quando ainda na varredura.</summary>
    public async Task<IReadOnlyDictionary<Guid, PartyLogoDto>> StatusAsync(IReadOnlyCollection<(Guid PartyId, Guid LogoId)> logos, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(logos);
        if (logos.Count == 0)
        {
            return new Dictionary<Guid, PartyLogoDto>();
        }

        var clean = await attachments.ScanStatesAsync(Owner, logos.Select(l => l.LogoId).ToList(), cancellationToken);
        return logos.ToDictionary(l => l.PartyId, l => clean.TryGetValue(l.LogoId, out var isClean) && isClean ? new PartyLogoDto(l.LogoId, false) : new PartyLogoDto(null, clean.ContainsKey(l.LogoId)));
    }

    public async Task<Guid?> CurrentAsync(Guid partyId, CancellationToken cancellationToken = default) =>
        await db.Parties.AsNoTracking().Where(p => p.Id == partyId).Select(p => p.LogoAttachmentId).FirstOrDefaultAsync(cancellationToken);

    public async Task<byte[]?> ContentAsync(Guid partyId, Guid logoId, CancellationToken cancellationToken = default)
    {
        var content = await attachments.DownloadCheckedAsync(Owner, partyId, logoId, cancellationToken);
        if (content.IsFailure)
        {
            return null;
        }

        await using var stream = content.Value.Content;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        // Revisão de segurança da UX-01: só raster vai ao PDF; outro conteúdo sai sem logo, com aviso no log.
        return PdfLogo.Drawable(buffer.ToArray(), logger, "terceiro");
    }
}
