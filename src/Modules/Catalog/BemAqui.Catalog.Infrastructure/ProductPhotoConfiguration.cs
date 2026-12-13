using BemAqui.Catalog.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Catalog.Infrastructure;

/// <summary>
/// <c>catalog_products.product_photos</c> (CAT-10b): galeria do produto raiz; um anexo entra uma vez (o anexo é do dono <c>ProductPhoto</c>, em
/// <c>shared.attachments</c>, só pelo id). Índice pelo produto e posição para ler a galeria em ordem.
/// </summary>
internal sealed class ProductPhotoConfiguration : IEntityTypeConfiguration<ProductPhoto>
{
    public void Configure(EntityTypeBuilder<ProductPhoto> b)
    {
        b.ToTable("product_photos", CatalogSchema.Name);
        b.Property(e => e.VariantAttribute).HasMaxLength(ProductPhotoRules.AttributeMax);
        b.Property(e => e.VariantValue).HasMaxLength(ProductPhotoRules.ValueMax);
        b.Property(e => e.ContentType).HasMaxLength(128);
        b.Property(e => e.FileName).HasMaxLength(200);
        b.Property(e => e.Sha256).HasMaxLength(64);
        b.HasOne<Product>().WithMany().HasForeignKey(e => e.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ProductId, e.Position }).HasDatabaseName("ix_product_photos_product_position");
        b.HasIndex(e => e.AttachmentId).IsUnique().HasDatabaseName("ix_product_photos_attachment_id");
    }
}
