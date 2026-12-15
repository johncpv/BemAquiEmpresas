using BemAqui.BuildingBlocks.Paging;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

public sealed partial class PartyService
{
    /// <summary>
    /// Lista (CA 16 a 18): busca por nome (sem acento, pg_trgm), CNPJ parcial e CPF só exato; filtro por papel e
    /// "Inativos". O CPF sai mascarado do servidor.
    /// </summary>
    public async Task<PagedList<PartyListItem>> ListAsync(PartyListQuery query, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(page);
        var masks = !await SeesBuyerDataAsync(cancellationToken);
        var parties = Filter(db.Parties.AsNoTracking(), query.Q, masks);
        if (!query.IncludeInactive)
        {
            parties = parties.Where(p => p.IsActive);
        }

        if (query.Role is { } role)
        {
            parties = parties.Where(p => p.Roles.Any(r => r.Role == role));
        }

        parties = page.ParseSort() switch
        {
            ("createdAt", true) => parties.OrderByDescending(p => p.CreatedAt),
            ("createdAt", false) => parties.OrderBy(p => p.CreatedAt),
            // MKT-00o (revisão M2): na ordem por nome, o comprador mascarado vai para o fim (a posição revelaria o nome inteiro).
            ("name", true) => masks ? parties.OrderBy(p => p.ChannelBuyer).ThenByDescending(p => p.SearchText) : parties.OrderByDescending(p => p.SearchText),
            _ => masks ? parties.OrderBy(p => p.ChannelBuyer).ThenBy(p => p.SearchText) : parties.OrderBy(p => p.SearchText),
        };

        var paged = await parties.Select(p => new
        {
            p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.IsActive, p.LogoAttachmentId, p.Origin, p.ChannelBuyer,
            Roles = p.Roles.Select(r => r.Role).ToList(),
            Address = p.Addresses.Where(a => a.Kind == AddressKind.Billing).OrderByDescending(a => a.IsDefault).Select(a => new { a.City, a.State }).FirstOrDefault(),
        }).ToPagedListAsync(page, cancellationToken);
        // CAD-07 CA 2: miniatura só do logo limpo, numa consulta só para a página.
        var logoStatus = await logos.StatusAsync(paged.Items.Where(p => p.LogoAttachmentId != null).Select(p => (p.Id, p.LogoAttachmentId!.Value)).ToList(), cancellationToken);
        // MKT-00o CA 3: o comprador de canal mascarado na lista (e na exportação, que usa esta consulta) para quem não tem marketplaces.view_buyer_data.
        var items = new List<PartyListItem>(paged.Items.Count);
        foreach (var p in paged.Items)
        {
            var item = new PartyListItem(p.Id, p.Kind, p.LegalName, p.TradeName, DisplayDocument(p.Document, full: false), p.Roles.Order().ToList(), p.Address?.City, p.Address?.State,
                p.IsActive, logoStatus.GetValueOrDefault(p.Id)?.LogoId, p.Origin);
            items.Add(masks && p.ChannelBuyer ? MaskBuyer(item) with { Document = BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Document(p.Document) } : item);
        }

        return new PagedList<PartyListItem>(items, paged.Page, paged.PageSize, paged.Total);
    }

    /// <summary>Busca da topbar (CA 19): a partir de 3 caracteres, até 5 ativos, CPF mascarado.</summary>
    public async Task<IReadOnlyList<PartySearchHit>> SearchHitsAsync(string? q, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 3)
        {
            return [];
        }

        var masks = !await SeesBuyerDataAsync(cancellationToken);
        var hits = await Filter(db.Parties.AsNoTracking().Where(p => p.IsActive), q, masks).OrderBy(p => p.SearchText).Take(5)
            .Select(p => new { p.Id, p.LegalName, p.TradeName, p.Document, Roles = p.Roles.Select(r => r.Role).ToList(), p.ChannelBuyer }).ToListAsync(cancellationToken);
        var result = new List<PartySearchHit>(hits.Count);
        foreach (var h in hits)
        {
            // MKT-00o CA 3: o comprador de canal mascarado também na busca da topbar.
            result.Add(masks && h.ChannelBuyer
                ? new PartySearchHit(h.Id, BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Name(h.LegalName) ?? "Comprador do canal", BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Document(h.Document), h.Roles.Order().ToList())
                : new PartySearchHit(h.Id, h.TradeName is { Length: > 0 } t ? $"{h.LegalName} ({t})" : h.LegalName, DisplayDocument(h.Document, full: false), h.Roles.Order().ToList()));
        }

        return result;
    }

    /// <summary>
    /// Termo: nome normalizado em qualquer parte; documento de PJ em qualquer parte (CNPJ é dado público); CPF só
    /// inteiro, com ou sem máscara: parte de um CPF não encontra nada (CA 17).
    /// </summary>
    private static IQueryable<Party> Filter(IQueryable<Party> parties, string? q, bool masksBuyer)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return parties;
        }

        // MKT-00o (revisão M2): sem acesso ao comprador do canal, ele não é achado pelo nome nem pelo documento (o acerto confirmaria quem é).
        if (masksBuyer)
        {
            parties = parties.Where(p => !p.ChannelBuyer);
        }

        var text = Party.Normalize(q);
        var doc = BrazilianDocuments.Normalize(q);
        var exactCpf = doc.Length == 11 && doc.All(char.IsAsciiDigit) ? doc : null;
        var partialCnpj = doc.Length >= 3 ? doc : null;
        return parties.Where(p =>
            p.SearchText.Contains(text)
            || (partialCnpj != null && p.Kind == PartyKind.PJ && p.Document != null && p.Document.Contains(partialCnpj))
            || (exactCpf != null && p.Document == exactCpf));
    }
}
