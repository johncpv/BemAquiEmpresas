using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// De onde vem a especificação dos documentos (CFG-03d): com o Configurador liberado, a leitura viva da revisão aplicada ao item (origem conferida pelo contrato);
/// com ele desligado, ou quando a leitura não acha o memorial, a cópia que o item guarda (<c>quote_items.configuration_spec</c>), que nunca conta como validada.
/// Orçamento aprovado: o que o snapshot do contrato congelou, nunca a leitura de agora.
/// </summary>
public sealed class QuoteSpecificationService(ICommercialDb db, IProductConfigurations configurations, TenantContextHolder tenant)
{
    private bool Released => tenant.Resolved?.IsReleased("configurator") == true;

    /// <summary>A especificação de cada item configurado (chave: o id do item); itens sem memorial ou sem nada a mostrar ficam de fora.</summary>
    public async Task<Dictionary<Guid, SnapshotConfiguration>> ForItemsAsync(IReadOnlyCollection<QuoteItem> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        var configured = items.Where(i => i.ConfigurationRootId != null && i.AppliedConfigurationRevision != null).ToList();
        var result = new Dictionary<Guid, SnapshotConfiguration>();
        if (configured.Count == 0)
        {
            return result;
        }

        var live = Released
            ? await configurations.SpecificationsAsync(configured.Select(i => new QuoteItemMemorial(i.Id, i.ConfigurationRootId!.Value, i.AppliedConfigurationRevision!.Value)).ToList(), cancellationToken)
            : new Dictionary<Guid, ConfigurationSpecification>();
        foreach (var item in configured)
        {
            if (SpecificationPdf.Of(item, live.GetValueOrDefault(item.Id)) is { } configuration)
            {
                result[item.Id] = configuration;
            }
        }

        return result;
    }

    /// <summary>O orçamento inteiro, para o PDF: aprovado, o congelado no snapshot do contrato (por sequência); senão, o de agora.</summary>
    public async Task<Dictionary<Guid, SnapshotConfiguration>> ForQuoteAsync(Quote quote, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quote);
        var items = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quote.Id && i.ConfigurationRootId != null).ToListAsync(cancellationToken);
        if (items.Count == 0)
        {
            return [];
        }

        if (quote.Status == QuoteStatus.Approved
            && await db.Contracts.AsNoTracking().Where(c => c.QuoteId == quote.Id).Select(c => c.Snapshot).FirstOrDefaultAsync(cancellationToken) is { } json)
        {
            var frozen = ContractSnapshots.Read(json, false).Items.Where(i => i.Configuration is not null).ToDictionary(i => i.Sequence, i => i.Configuration!);
            return items.Where(i => frozen.ContainsKey(i.Sequence)).ToDictionary(i => i.Id, i => frozen[i.Sequence]);
        }

        return await ForItemsAsync(items, cancellationToken);
    }
}
