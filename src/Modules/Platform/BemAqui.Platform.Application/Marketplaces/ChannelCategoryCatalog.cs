using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// O cache de categorias dos canais visto pelas empresas (MKT-06b CA 2 e 14, R-07): <b>só leitura</b>. O único INSERT daqui é o pedido de leitura ao job de
/// plataforma (canal e id, coalescido pelo índice único): nada vindo da empresa vira dado do cache. As tabelas do cache são escritas só pelo
/// <see cref="ChannelCategoryCacheWriter"/>, usado só pelo job de plataforma.
/// </summary>
public sealed class ChannelCategoryCatalog(IMarketplaceCatalogDb db) : IChannelCategoryCatalog
{
    /// <summary>Teto global de pedidos pendentes.</summary>
    public const int PendingCap = 5000;

    /// <summary>Teto de pedidos pendentes abertos por uma empresa (revisão M1): uma empresa não esgota a fila nem a cota do aplicativo das outras.</summary>
    public const int TenantPendingCap = 100;

    public const int SearchMax = 30;

    public async Task<IReadOnlyList<ChannelCategoryNode>> ChildrenAsync(string channel, string? parentId, CancellationToken cancellationToken = default)
    {
        var rows = await db.ChannelCategories.AsNoTracking().Where(c => c.Channel == channel && c.ParentId == parentId).OrderBy(c => c.Name).Take(500)
            .ToListAsync(cancellationToken);
        return rows.Select(Node).ToList();
    }

    public async Task<IReadOnlyList<ChannelCategoryNode>> SearchAsync(string channel, string text, int limit, CancellationToken cancellationToken = default)
    {
        var term = (text ?? string.Empty).Trim();
        if (term.Length < 2)
        {
            return [];
        }

        term = term.Length > 60 ? term[..60] : term;
        var pattern = "%" + term.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var take = Math.Clamp(limit, 1, SearchMax);
        var rows = await db.ChannelCategories.AsNoTracking().Where(c => c.Channel == channel && EF.Functions.ILike(c.Name, pattern))
            .OrderByDescending(c => c.IsLeaf).ThenBy(c => c.Name).Take(take).ToListAsync(cancellationToken);
        return rows.Select(Node).ToList();
    }

    public async Task<IReadOnlyDictionary<string, ChannelCategoryNode>> FindAsync(string channel, IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        var wanted = ids.Where(i => !string.IsNullOrEmpty(i)).Distinct(StringComparer.Ordinal).Take(500).ToArray();
        if (wanted.Length == 0)
        {
            return new Dictionary<string, ChannelCategoryNode>();
        }

        var rows = await db.ChannelCategories.AsNoTracking().Where(c => c.Channel == channel && wanted.Contains(c.CategoryId)).ToListAsync(cancellationToken);
        return rows.ToDictionary(c => c.CategoryId, Node, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, ChannelCategoryDetail>> DetailsAsync(string channel, IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        var wanted = ids.Where(i => !string.IsNullOrEmpty(i)).Distinct(StringComparer.Ordinal).Take(200).ToArray();
        if (wanted.Length == 0)
        {
            return new Dictionary<string, ChannelCategoryDetail>();
        }

        var rows = await db.ChannelCategories.AsNoTracking().Where(c => c.Channel == channel && wanted.Contains(c.CategoryId)).ToListAsync(cancellationToken);
        var loaded = rows.Where(r => r.DetailAt is not null).Select(r => r.CategoryId).ToArray();
        var attributes = loaded.Length == 0 ? []
            : await db.ChannelCategoryAttributes.AsNoTracking().Where(a => a.Channel == channel && loaded.Contains(a.CategoryId)).OrderBy(a => a.Position)
                .ToListAsync(cancellationToken);
        var byCategory = attributes.GroupBy(a => a.CategoryId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        return rows.ToDictionary(c => c.CategoryId, c => new ChannelCategoryDetail(Node(c), c.Site, c.MaxTitleLength, c.MaxPictures, c.MaxPicturesPerVariation,
            c.MaxVariations, c.Conditions, c.AttributesTruncated, c.DetailAt,
            (byCategory.GetValueOrDefault(c.CategoryId) ?? []).Select(a => new ChannelCategoryAttributeInfo(a.AttributeId, a.Name, a.ValueType, a.Units, a.MaxLength,
                a.Tags, a.ValueIds.Zip(a.ValueNames, (id, name) => new ChannelAttributeValueInfo(id, name)).ToList())).ToList()), StringComparer.Ordinal);
    }

    public async Task<ChannelCategoryRequestOutcome> RequestAsync(
        string channel, string? categoryId, Guid? tenantId, bool fromChannel, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(channel);
        var key = categoryId ?? ChannelCategoryRequest.RootKey;
        if (channel.Length > ChannelCategory.ChannelMax || (categoryId is not null && !ChannelCategoryCacheWriter.IsId(categoryId)))
        {
            return ChannelCategoryRequestOutcome.Unknown;
        }

        // M1: a empresa só pede leitura do que o cache já conhece (nó visto na árvore) ou da raiz; id novo só vem do canal.
        if (categoryId is not null && !fromChannel && !await db.ChannelCategories.AsNoTracking().AnyAsync(c => c.Channel == channel && c.CategoryId == categoryId, cancellationToken))
        {
            return ChannelCategoryRequestOutcome.Unknown;
        }

        if (await db.ChannelCategoryRequests.AsNoTracking().AnyAsync(r => r.Channel == channel && r.CategoryId == key, cancellationToken))
        {
            return ChannelCategoryRequestOutcome.Queued;
        }

        if (tenantId is { } tenant && await db.ChannelCategoryRequests.AsNoTracking().Where(r => r.TenantId == tenant).Take(TenantPendingCap).CountAsync(cancellationToken) >= TenantPendingCap)
        {
            return ChannelCategoryRequestOutcome.TenantLimit;
        }

        if (await db.ChannelCategoryRequests.AsNoTracking().Take(PendingCap).CountAsync(cancellationToken) >= PendingCap)
        {
            return ChannelCategoryRequestOutcome.Full;
        }

        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO catalog.channel_category_requests (id, channel, category_id, requested_at, next_attempt_at, attempts, tenant_id)
               VALUES ({id}, {channel}, {key}, {now}, {now}, 0, {tenantId})
               ON CONFLICT (channel, category_id) DO NOTHING", cancellationToken);
        return ChannelCategoryRequestOutcome.Queued;
    }

    private static ChannelCategoryNode Node(ChannelCategory c) =>
        new(c.CategoryId, c.Name, c.Path, c.ParentId, c.IsLeaf, c.ListingAllowed, c.CatalogOnly, c.State, c.MigratedTo, c.DetailAt is not null, c.UpdatedAt, c.ListedAt, c.DetailAt);
}
