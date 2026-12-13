using BemAqui.Catalog.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BemAqui.Catalog.Application;

/// <summary>Dados do módulo Catalog (ADR 0006): os handlers do módulo só enxergam estas tabelas (schema <c>catalog_products</c>).</summary>
public interface ICatalogDb
{
    DbSet<ProductCategory> ProductCategories { get; }

    DbSet<Product> Products { get; }

    DbSet<ProductBarcode> ProductBarcodes { get; }

    /// <summary>Marcas (CAT-10a): tabela simples por empresa.</summary>
    DbSet<Brand> ProductBrands { get; }

    /// <summary>Componentes dos kits (CAT-09).</summary>
    DbSet<KitComponent> KitComponents { get; }

    /// <summary>Galeria de fotos do produto raiz (CAT-10b): ordem, principal e marca de variação.</summary>
    DbSet<ProductPhoto> ProductPhotos { get; }

    DbSet<PriceList> PriceLists { get; }

    DbSet<PriceListItem> PriceListItems { get; }

    /// <summary>Histórico do preço (CA 8): só inclusão.</summary>
    DbSet<PriceChange> PriceChanges { get; }

    /// <summary>Cliente → tabela (CAT-03a): uma por cliente.</summary>
    DbSet<CustomerPriceList> CustomerPriceLists { get; }

    /// <summary>Importações por planilha (CAT-02): prévia, progresso e resultado.</summary>
    DbSet<ProductImportRun> ProductImportRuns { get; }

    /// <summary>A importação limpa o contexto entre as linhas (milhares de linhas sem acumular entidades rastreadas).</summary>
    ChangeTracker ChangeTracker { get; }

    /// <summary>Transação da criação com item novo (CA 3) e trava da tabela de preço (CA 8).</summary>
    DatabaseFacade Database { get; }

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
