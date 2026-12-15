using BemAqui.Catalog.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Catalog.Application;

/// <summary>
/// Dados de venda do produto (CAT-10a): marca (P6-09), embalagem para envio e prazo de fabricação (P6-10, opcionais no cadastro e cobrados só na
/// publicação) e descrição de venda em texto simples (P6-11). Avisos que não bloqueiam: contato no nome ou na descrição (CA 11) e embalagem irreal
/// (CA 9).
/// </summary>
public sealed partial class ProductService
{
    public const string DescriptionTooLong = "A descrição de venda tem até 5.000 caracteres.";

    /// <summary>
    /// Confere e grava os dados de venda no produto rastreado (sem salvar). Na variação, marca e descrição são do pai: o que vier nelas é ignorado.
    /// A marca tem de existir (outra empresa ou inexistente: 404 igual) e estar ativa, a não ser que já seja a do produto.
    /// </summary>
    private async Task<Error?> ApplySaleDataAsync(Product product, ProductSaleDataInput input, CancellationToken ct)
    {
        var variant = product.VariantOfProductId is not null;
        if (PackageRules.Validate(input.PackageWeightG, input.PackageHeightCm, input.PackageWidthCm, input.PackageLengthCm) is { } bad)
        {
            return Invalid(bad.Field, bad.Message);
        }

        if (!PackageRules.IsValidDays(input.ManufacturingDays))
        {
            return Invalid("manufacturingDays", $"O prazo de fabricação vai de 0 a {PackageRules.DaysMax} dias.");
        }

        var description = SaleDescriptionRules.Clean(input.SaleDescription);
        if (!variant)
        {
            if (description is { Length: > SaleDescriptionRules.Max })
            {
                return Invalid("saleDescription", DescriptionTooLong);
            }

            if (input.BrandNone && input.BrandId is not null)
            {
                return Invalid("brandId", "Escolha uma marca ou \"Sem marca\", não os dois.");
            }

            if (input.BrandId is { } brandId && brandId != product.BrandId)
            {
                var brand = await db.ProductBrands.AsNoTracking().Where(b => b.Id == brandId).Select(b => new { b.IsActive }).FirstOrDefaultAsync(ct);
                if (brand is null)
                {
                    return BrandService.NotFound();
                }

                if (!brand.IsActive)
                {
                    return Invalid("brandId", "Essa marca está desativada. Escolha uma ativa ou reative-a em Catálogo → Marcas.");
                }
            }

            product.BrandId = input.BrandId;
            product.BrandNone = input.BrandNone;
            product.SaleDescription = description;
        }

        product.PackageWeightG = input.PackageWeightG;
        product.PackageHeightCm = input.PackageHeightCm;
        product.PackageWidthCm = input.PackageWidthCm;
        product.PackageLengthCm = input.PackageLengthCm;
        product.ManufacturingDays = (short?)input.ManufacturingDays;
        return null;
    }

    /// <summary>Os dados de venda resolvidos (herança da variação) e os avisos que não bloqueiam.</summary>
    private async Task<(ProductSaleDataView View, IReadOnlyList<ProductWarning> Warnings)> SaleDataAsync(Product p, CancellationToken ct)
    {
        var parent = p.VariantOfProductId is { } parentId ? await db.Products.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == parentId, ct) : null;
        var root = SaleDataInheritance.Root(p, parent);
        var brandName = root.BrandId is { } brandId
            ? await db.ProductBrands.IgnoreQueryFilters().AsNoTracking().Where(b => b.Id == brandId).Select(b => b.Name).FirstOrDefaultAsync(ct)
            : null;
        var own = SaleDataInheritance.OwnPackage(p);
        var effective = SaleDataInheritance.Package(p, parent);
        var view = new ProductSaleDataView(root.BrandId, brandName, root.BrandNone, Package(own), Package(effective), p.ManufacturingDays,
            SaleDataInheritance.ManufacturingDays(p, parent), root.SaleDescription);
        return (view, Warnings(p.SaleName, root.SaleDescription, effective));
    }

    /// <summary>CA 9 e 11: contato no nome de venda ou na descrição; embalagem pequena para o peso.</summary>
    public static IReadOnlyList<ProductWarning> Warnings(string? saleName, string? description, PackageDimensions? package)
    {
        var warnings = new List<ProductWarning>();
        foreach (var kind in ContactDetector.Detect(saleName))
        {
            warnings.Add(new ProductWarning("contact_" + kind.ToString().ToLowerInvariant(), "saleName", ContactDetector.Message("O nome de venda", kind)));
        }

        foreach (var kind in ContactDetector.Detect(description))
        {
            warnings.Add(new ProductWarning("contact_" + kind.ToString().ToLowerInvariant(), "saleDescription", ContactDetector.Message("A descrição", kind)));
        }

        if (package is not null && PackageRules.IsUnrealistic(package.WeightG, package.HeightCm, package.WidthCm, package.LengthCm))
        {
            warnings.Add(new ProductWarning("package_unrealistic", "packageWeightG", PackageRules.UnrealisticMessage));
        }

        return warnings;
    }

    /// <summary>
    /// Importação (CAT-10a CA 12): grava só as colunas que vieram preenchidas (marca já resolvida, embalagem, prazo); a descrição fica fora da
    /// planilha. Na variação, a marca é do pai: a linha com marca dá erro.
    /// </summary>
    internal async Task<Error?> ImportSaleDataAsync(Guid productId, Guid? brandId, bool brandNone, PackageDimensions? package, int? days, CancellationToken ct)
    {
        if (brandId is null && !brandNone && package is null && days is null)
        {
            return null;
        }

        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null)
        {
            return NotFound();
        }

        if (product.VariantOfProductId is not null && (brandId is not null || brandNone))
        {
            return Invalid("brandId", "a marca da variação vem do produto pai: altere-a no produto principal.");
        }

        var input = new ProductSaleDataInput(
            brandNone ? null : brandId ?? product.BrandId, brandNone || (brandId is null && product.BrandNone),
            package?.WeightG ?? product.PackageWeightG, package?.HeightCm ?? product.PackageHeightCm, package?.WidthCm ?? product.PackageWidthCm,
            package?.LengthCm ?? product.PackageLengthCm, days ?? product.ManufacturingDays, product.SaleDescription);
        if (await ApplySaleDataAsync(product, input, ct) is { } invalid)
        {
            return invalid;
        }

        events.Publish(new Contracts.ProductChanged(product.Id));
        await db.SaveChangesAsync(ct);
        return null;
    }

    private static ProductPackageView? Package(PackageDimensions? package) =>
        package is null ? null : new ProductPackageView(package.WeightG, package.HeightCm, package.WidthCm, package.LengthCm);
}
