using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Application;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Catalog.Infrastructure;

public static class CatalogInfrastructure
{
    /// <summary>
    /// Catálogo de produtos (CAT-01): serviços, os contratos <see cref="ISellableProducts"/> e <see cref="ICatalogLookup"/>, o provedor de uso do
    /// item (item com produto não é excluído no Estoque), a auditoria de produto, categoria, código de barras, tabela e preço e o dono de anexo
    /// <c>ProductPhoto</c>, gravado só pela rota do produto.
    /// </summary>
    public static IServiceCollection AddCatalogInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<CatalogDefaults>();
        services.TryAddScoped<CategoryService>();
        services.TryAddScoped<BrandService>();
        services.TryAddScoped<PriceListPrices>(); // CAT-03a: preço efetivo (derivada)
        services.TryAddScoped<PriceService>();
        services.TryAddScoped<PriceListService>(); // CAT-03a: tabelas por canal, cliente e promoção
        services.TryAddScoped<IPriceResolver, PriceResolver>(); // CAT-03a: resolvedor para os outros módulos
        services.TryAddScoped<KitsContract>(); // CAT-09: composição e disponível do kit
        services.TryAddScoped<IKits>(sp => sp.GetRequiredService<KitsContract>());
        services.TryAddScoped<KitService>();
        services.AddAuditableEntity<KitComponent>(ProductService.Module);
        services.TryAddScoped<ProductPricingService>(); // CAT-08: formação de preço no produto
        services.TryAddScoped<IItemListPrices, ItemListPricesContract>(); // PRC-05: "Preços a revisar" lê e aplica na tabela padrão
        services.TryAddScoped<IItemListPriceReader, ItemListPricesContract>(); // PRC-05 (M5): o recálculo só lê
        services.TryAddScoped<ProductPhotoService>();
        services.TryAddScoped<IProductPhotos>(sp => sp.GetRequiredService<ProductPhotoService>()); // CAT-10b: galeria para o módulo de canais
        services.AddAuditableEntity<ProductPhoto>(ProductService.Module);
        services.TryAddScoped<ProductService>();
        services.TryAddScoped<ProductExportService>();
        services.TryAddScoped<ProductImportService>();
        services.TryAddScoped<CatalogReadContract>();
        services.TryAddScoped<ISellableProducts>(sp => sp.GetRequiredService<CatalogReadContract>());
        services.TryAddScoped<ICatalogLookup>(sp => sp.GetRequiredService<CatalogReadContract>());
        services.TryAddScoped<ICatalogStatus>(sp => sp.GetRequiredService<CatalogReadContract>());
        services.TryAddScoped<IProductBarcodes>(sp => sp.GetRequiredService<CatalogReadContract>()); // PRC-00: GTIN na busca do orçamento
        services.TryAddScoped<IProductGrades>(sp => sp.GetRequiredService<CatalogReadContract>()); // MKT-06e: a grade para o anúncio com variações
        services.TryAddScoped<ICatalogCategoryMargins, CatalogCategoryMarginsContract>(); // PRC-01: cópia da margem por categoria na Precificação
        services.TryAddScoped<IPriceLists, PriceListsContract>(); // PDV-01: a tabela padrão da loja
        services.TryAddScoped<IPosCatalogFeed, PosCatalogFeed>(); // OFF-01: fonte do modelo de leitura do caixa
        services.TryAddScoped<IProductSelection, ProductSelectionContract>(); // MKT-06g: seleção de produtos para publicar em lote
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IItemUsageProvider, CatalogItemUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IItemBarcodeProvider, CatalogItemBarcodes>()); // PDV-17: código de barras em Estoque → Itens
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IProfileSeedPackage, CatalogRetailSeedPackage>()); // PERF-04
        services.AddAuditableEntity<Product>(ProductService.Module);
        services.AddAuditableEntity<ProductCategory>(ProductService.Module);
        services.AddAuditableEntity<ProductBarcode>(ProductService.Module);
        services.AddAuditableEntity<PriceList>(ProductService.Module);
        services.AddAuditableEntity<PriceListItem>(ProductService.Module);
        services.AddAuditableEntity<CustomerPriceList>(ProductService.Module);
        services.AddAttachmentOwner(ProductPhotoService.Owner, new AttachmentOwnerRules(ProductService.Module, ["image/png", "image/jpeg", "image/webp"], 5 * 1024 * 1024,
            AttachmentImageLimits.PhotoMaxSide, OwnerExists: ProductExists, CanAttach: ByProductOnly, StripImageMetadata: true, MaxImagePixels: AttachmentImageLimits.PhotoMaxPixels,
            CheckedOnly: true)); // CAT-10b B1: as rotas genéricas de anexos recusam sempre; leitura e escrita só pela rota do produto
        return services;
    }

    private static async Task<bool> ProductExists(IServiceProvider services, Guid id, CancellationToken cancellationToken) =>
        await services.GetRequiredService<ICatalogDb>().Products.AnyAsync(p => p.Id == id, cancellationToken);

    // A rota genérica de anexos não grava a foto do produto: o envio é pela rota do produto (catalog.edit).
    private static Task<Error?> ByProductOnly(IServiceProvider services, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<Error?>(Error.Validation("attachment.by_product_only", "Envie a foto pela ficha do produto."));
}
