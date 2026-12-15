using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// A escrita do cache de categorias dos canais (MKT-06b CA 1 a 3, R-07). Usada <b>só</b> pelo job de plataforma (teste de arquitetura): o job lê o canal com a
/// credencial do aplicativo e nunca com a resposta de uma conta de empresa. Confere de novo a forma e os tetos (defesa em profundidade): id fora da forma é
/// descartado, texto passa do tamanho é cortado, atributos e valores acima do teto não entram. Não abre banco de empresa.
/// </summary>
public sealed class ChannelCategoryCacheWriter(IMarketplaceCatalogDb db) : IChannelCategoryCacheWriter
{
    public const int MaxAttributes = 400;
    public const int MaxValues = 500;
    public const int MaxUnits = 20;
    public const int ValueMax = 255;
    public const int MaxAttempts = 5;

    private static readonly string[] KnownTypes = ["Text", "Number", "NumberUnit", "List", "Boolean"];
    private static readonly string[] KnownConditions = ["New", "Used", "Refurbished"];

    public async Task<IReadOnlyList<string>> ChannelsDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
        await db.ChannelCategoryRequests.AsNoTracking().Where(r => r.NextAttemptAt <= now && (r.RunningUntil == null || r.RunningUntil <= now)).Select(r => r.Channel)
            .Distinct().OrderBy(c => c).Take(50).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string?>> ClaimAsync(string channel, int max, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        // B2: pedido que já gastou as tentativas sai antes da reserva (não volta a gastar a cota do aplicativo).
        var exhausted = await db.ChannelCategoryRequests.Where(r => r.Channel == channel && r.Attempts >= MaxAttempts && (r.RunningUntil == null || r.RunningUntil <= now))
            .Take(100).ToListAsync(cancellationToken);
        if (exhausted.Count > 0)
        {
            db.ChannelCategoryRequests.RemoveRange(exhausted);
            await db.SaveChangesAsync(cancellationToken);
        }

        var until = now + lease;
        var take = Math.Clamp(max, 1, 100);
        // Reserva numa escrita só, sem esperar trava de outro trabalhador: dois trabalhadores nunca pegam o mesmo pedido.
        var claimed = await db.Database.SqlQuery<string>(
            $@"UPDATE catalog.channel_category_requests SET running_until = {until}, attempts = attempts + 1
               WHERE id IN (SELECT id FROM catalog.channel_category_requests
                            WHERE channel = {channel} AND next_attempt_at <= {now} AND (running_until IS NULL OR running_until <= {now})
                            ORDER BY requested_at LIMIT {take} FOR UPDATE SKIP LOCKED)
               RETURNING category_id AS ""Value""").ToListAsync(cancellationToken);
        return claimed.Select(c => c == ChannelCategoryRequest.RootKey ? null : c).ToList();
    }

    public async Task SaveChildrenAsync(
        string channel, string site, string? parentId, string parentPath, IReadOnlyList<ChannelCategoryChildWrite> children, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var valid = children.Where(c => IsId(c.Id) && !string.IsNullOrWhiteSpace(c.Name)).GroupBy(c => c.Id, StringComparer.Ordinal).Select(g => g.First()).Take(1000).ToList();
        var ids = valid.Select(c => c.Id).ToArray();
        var existing = await db.ChannelCategories.Where(c => c.Channel == channel && ids.Contains(c.CategoryId)).ToDictionaryAsync(c => c.CategoryId, StringComparer.Ordinal, cancellationToken);
        foreach (var child in valid)
        {
            var name = Cut(child.Name, ChannelCategory.NameMax);
            var path = Cut(string.IsNullOrEmpty(parentPath) ? name : parentPath + " > " + name, ChannelCategory.PathMax);
            if (!existing.TryGetValue(child.Id, out var row))
            {
                db.ChannelCategories.Add(new ChannelCategory
                {
                    Channel = channel, CategoryId = child.Id, Site = Cut(site, ChannelCategory.SiteMax), ParentId = parentId, Name = name, Path = path, IsLeaf = child.IsLeaf == true,
                    ListedAt = now, UpdatedAt = now,
                });
                continue;
            }

            if (row.Name != name || row.Path != path || row.ParentId != parentId)
            {
                row.Name = name;
                row.Path = path;
                row.ParentId = parentId;
                row.UpdatedAt = now;
            }

            row.ListedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveCategoryAsync(
        string channel, ChannelCategoryWrite category, IReadOnlyList<ChannelCategoryAttributeWrite> attributes, bool truncated, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(attributes);
        if (!IsId(category.Id) || (category.ParentId is not null && !IsId(category.ParentId)))
        {
            return;
        }

        var row = await db.ChannelCategories.FirstOrDefaultAsync(c => c.Channel == channel && c.CategoryId == category.Id, cancellationToken);
        if (row is null)
        {
            row = new ChannelCategory { Channel = channel, CategoryId = category.Id, ListedAt = now };
            db.ChannelCategories.Add(row);
        }

        row.Site = Cut(category.Site, ChannelCategory.SiteMax);
        row.Name = Cut(category.Name, ChannelCategory.NameMax);
        row.Path = Cut(category.Path, ChannelCategory.PathMax);
        row.ParentId = category.ParentId;
        row.IsLeaf = category.IsLeaf;
        row.ListingAllowed = category.ListingAllowed;
        row.CatalogOnly = category.CatalogOnly;
        row.MaxTitleLength = Positive(category.MaxTitleLength);
        row.MaxPictures = Positive(category.MaxPictures);
        row.MaxPicturesPerVariation = Positive(category.MaxPicturesPerVariation);
        row.MaxVariations = Positive(category.MaxVariations);
        row.Conditions = category.Conditions.Where(c => KnownConditions.Contains(c, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToArray();
        row.State = "Active";
        row.MigratedTo = null;
        row.DetailAt = now;
        row.UpdatedAt = now;

        var kept = attributes.Where(a => IsId(a.Id) && !string.IsNullOrWhiteSpace(a.Name) && KnownTypes.Contains(a.ValueType, StringComparer.Ordinal))
            .GroupBy(a => a.Id, StringComparer.Ordinal).Select(g => g.First()).ToList();
        row.AttributesTruncated = truncated || kept.Count > MaxAttributes || kept.Any(a => a.Values.Count > MaxValues);

        var old = await db.ChannelCategoryAttributes.Where(a => a.Channel == channel && a.CategoryId == category.Id).ToListAsync(cancellationToken);
        db.ChannelCategoryAttributes.RemoveRange(old);
        var position = 0;
        foreach (var attribute in kept.Take(MaxAttributes))
        {
            var values = attribute.Values.Where(v => IsId(v.Id) && !string.IsNullOrWhiteSpace(v.Name)).Take(MaxValues).ToList();
            db.ChannelCategoryAttributes.Add(new ChannelCategoryFeature
            {
                Channel = channel, CategoryId = category.Id, AttributeId = attribute.Id, Name = Cut(attribute.Name, ChannelCategory.NameMax), ValueType = attribute.ValueType,
                Units = attribute.Units.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => Cut(u, 20)).Distinct(StringComparer.Ordinal).Take(MaxUnits).ToArray(),
                MaxLength = attribute.MaxLength is > 0 and <= ValueMax ? attribute.MaxLength : null,
                Tags = attribute.Tags.Where(t => t.Length <= 40).Distinct(StringComparer.Ordinal).Take(20).ToArray(),
                ValueIds = values.Select(v => v.Id).ToArray(), ValueNames = values.Select(v => Cut(v.Name, ValueMax)).ToArray(), Position = position++,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkGoneAsync(string channel, string categoryId, string? migratedTo, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var row = await db.ChannelCategories.FirstOrDefaultAsync(c => c.Channel == channel && c.CategoryId == categoryId, cancellationToken);
        if (row is null)
        {
            return;
        }

        var target = migratedTo is not null && IsId(migratedTo) && migratedTo != categoryId ? migratedTo : null;
        row.State = target is null ? "Disabled" : "Migrated";
        row.MigratedTo = target;
        row.ListingAllowed = false;
        // M2: marcar como sumida também é uma leitura (sem isto a categoria seria pedida de novo a cada abertura da ficha).
        row.DetailAt = now;
        row.ListedAt = now;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
    }

    public void Discard() => db.ChangeTracker.Clear();

    public async Task DoneAsync(string channel, string? categoryId, CancellationToken cancellationToken = default)
    {
        var key = categoryId ?? ChannelCategoryRequest.RootKey;
        var row = await db.ChannelCategoryRequests.FirstOrDefaultAsync(r => r.Channel == channel && r.CategoryId == key, cancellationToken);
        if (row is not null)
        {
            db.ChannelCategoryRequests.Remove(row);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task FailAsync(string channel, string? categoryId, string code, DateTimeOffset retryAt, bool drop, CancellationToken cancellationToken = default)
    {
        var key = categoryId ?? ChannelCategoryRequest.RootKey;
        if (drop)
        {
            await DoneAsync(channel, categoryId, cancellationToken);
            return;
        }

        var row = await db.ChannelCategoryRequests.FirstOrDefaultAsync(r => r.Channel == channel && r.CategoryId == key, cancellationToken);
        if (row is null)
        {
            return;
        }

        // Tentativas demais: o pedido sai (a próxima leitura de uma empresa pede de novo, coalescido).
        if (row.Attempts >= MaxAttempts)
        {
            db.ChannelCategoryRequests.Remove(row);
        }
        else
        {
            row.NextAttemptAt = retryAt;
            row.RunningUntil = null;
            row.LastError = Cut(code, ChannelCategoryRequest.ErrorMax);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Id de categoria, atributo ou valor do canal: letras, dígitos, <c>_</c> e <c>-</c>, de 1 a 40 (CA 13).</summary>
    public static bool IsId(string? value) =>
        value is { Length: > 0 and <= ChannelCategory.IdMax } && value.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-');

    private static int? Positive(int? value) => value is > 0 and <= 10_000 ? value : null;

    private static string Cut(string? value, int max)
    {
        var text = (value ?? string.Empty).Trim();
        return text.Length > max ? text[..max].Trim() : text;
    }
}
