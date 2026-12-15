using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// Marcas do Catálogo (CAT-10a, P6-09): tabela simples por empresa, criada também no próprio campo do produto. Nome único sem diferença de
/// maiúsculas, acentos e espaços (409 <c>brand_exists</c> com a existente, para a tela oferecer "Usar esta"). Renomear publica
/// <see cref="ProductChanged"/> dos produtos da marca (e das variações deles), por página. Com produto, não é excluída, só desativada.
/// </summary>
public sealed class BrandService(ICatalogDb db, IEventPublisher events, TimeProvider clock)
{
    public const string NameIndex = "ix_brands_normalized_name";
    public const int ChoicesMax = 20;
    public const int ListMax = 1000;
    private const int EventPage = 500;

    /// <summary>
    /// Busca por trecho sem acento. <paramref name="includeInactive"/> é a tela de Marcas (todas, até 1.000); falso é o campo do produto (só ativas,
    /// as 20 primeiras).
    /// </summary>
    public async Task<IReadOnlyList<BrandView>> ListAsync(string? q, bool includeInactive, CancellationToken cancellationToken = default)
    {
        var brands = db.ProductBrands.AsNoTracking();
        if (!includeInactive)
        {
            brands = brands.Where(b => b.IsActive);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var text = BrandRules.Normalize(q);
            brands = brands.Where(b => b.NormalizedName.Contains(text));
        }

        return await brands.OrderBy(b => b.Name).Take(includeInactive ? ListMax : ChoicesMax)
            .Select(b => new BrandView(b.Id, b.Name, b.IsActive, db.Products.Count(p => p.BrandId == b.Id)))
            .ToListAsync(cancellationToken);
    }

    public async Task<Result<BrandView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var view = await db.ProductBrands.AsNoTracking().Where(b => b.Id == id)
            .Select(b => new BrandView(b.Id, b.Name, b.IsActive, db.Products.Count(p => p.BrandId == b.Id)))
            .FirstOrDefaultAsync(cancellationToken);
        return view is null ? NotFound() : view;
    }

    public async Task<Result<BrandView>> CreateAsync(BrandInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (BrandRules.Validate(input.Name) is { } invalid)
        {
            return Invalid(invalid);
        }

        var name = BrandRules.Clean(input.Name);
        if (await ExistingAsync(name, null, cancellationToken) is { } taken)
        {
            return taken;
        }

        var brand = new Brand { Name = name, CreatedAt = clock.GetUtcNow() };
        db.ProductBrands.Add(brand);
        if (await SaveUniqueAsync(name, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        return new BrandView(brand.Id, brand.Name, brand.IsActive, 0);
    }

    /// <summary>Renomear é auditado e avisa os canais: <see cref="ProductChanged"/> de cada produto da marca e das variações deles, 500 por vez.</summary>
    public async Task<Result<BrandView>> RenameAsync(Guid id, BrandInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var brand = await db.ProductBrands.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (brand is null)
        {
            return NotFound();
        }

        if (BrandRules.Validate(input.Name) is { } invalid)
        {
            return Invalid(invalid);
        }

        var name = BrandRules.Clean(input.Name);
        if (name == brand.Name)
        {
            return await GetAsync(id, cancellationToken);
        }

        if (await ExistingAsync(name, id, cancellationToken) is { } taken)
        {
            return taken;
        }

        brand.Name = name;
        if (await SaveUniqueAsync(name, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        await PublishProductsAsync(id, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    /// <summary>Desativada some da escolha nova e continua nos produtos que já a usam.</summary>
    public async Task<Result<BrandView>> SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken = default)
    {
        var brand = await db.ProductBrands.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (brand is null)
        {
            return NotFound();
        }

        if (active && await ExistingAsync(brand.Name, id, cancellationToken) is { } taken)
        {
            return taken;
        }

        brand.IsActive = active;
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    /// <summary>Exclusão lógica só sem produto; com produto, 409 <c>brand_in_use</c> e a tela oferece "Desativar".</summary>
    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var brand = await db.ProductBrands.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (brand is null)
        {
            return NotFound();
        }

        if (await db.Products.AnyAsync(p => p.BrandId == id, cancellationToken))
        {
            return Error.Conflict("brand_in_use", "A marca está em produtos. Desative-a.");
        }

        brand.MarkDeleted(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>A marca de mesmo nome normalizado (ativa ou não), com o 409 que a tela usa para "Usar esta".</summary>
    private async Task<Error?> ExistingAsync(string name, Guid? self, CancellationToken ct)
    {
        var key = BrandRules.Normalize(name);
        var existing = await db.ProductBrands.AsNoTracking().Where(b => b.NormalizedName == key && b.Id != self).Select(b => new { b.Id, b.Name, b.IsActive }).FirstOrDefaultAsync(ct);
        return existing is null ? null : Exists(existing.Id, existing.Name, existing.IsActive);
    }

    private async Task<Error?> SaveUniqueAsync(string name, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, NameIndex))
        {
            db.ChangeTracker.Clear();
            return await ExistingAsync(name, null, ct) ?? Error.Conflict("brand_exists", "Essa marca acabou de ser cadastrada. Escolha-a na lista.");
        }
    }

    private async Task PublishProductsAsync(Guid brandId, CancellationToken ct)
    {
        var roots = db.Products.Where(p => p.BrandId == brandId).Select(p => p.Id);
        var family = db.Products.IgnoreQueryFilters().Where(p => !p.IsDeleted && (roots.Contains(p.Id) || (p.VariantOfProductId != null && roots.Contains(p.VariantOfProductId.Value))));
        for (var page = 0; ; page++)
        {
            var ids = await family.OrderBy(p => p.Id).Select(p => p.Id).Skip(page * EventPage).Take(EventPage).ToListAsync(ct);
            foreach (var id in ids)
            {
                events.Publish(new ProductChanged(id));
            }

            if (ids.Count > 0)
            {
                await db.SaveChangesAsync(ct);
            }

            if (ids.Count < EventPage)
            {
                return;
            }
        }
    }

    internal static Error Exists(Guid id, string name, bool active) =>
        Error.Conflict("brand_exists", active ? $"A marca {name} já existe. Use a existente." : $"A marca {name} já existe e está desativada. Reative-a em Catálogo → Marcas.")
            with { Data = new Dictionary<string, object?> { ["brandId"] = id, ["brandName"] = name, ["brandActive"] = active } };

    private static Error Invalid(string message) =>
        Error.Validation("validation", message, new Dictionary<string, string[]> { ["name"] = [message] });

    internal static Error NotFound() => Error.NotFound("brand_not_found", "Marca não encontrada.");
}
