using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProductGalleryCat10b : Migration
    {
        /// <summary>
        /// CAT-10b CA 1: cada produto raiz com foto ganha a foto atual (a limpa mais recente do dono <c>ProductPhoto</c>) na posição 0, com o id do
        /// próprio anexo; dimensões ficam nulas (lidas do cabeçalho na leitura). Idempotente: produto que já tem galeria fica como está.
        /// </summary>
        public const string BackfillSql = """
            INSERT INTO catalog_products.product_photos (id, product_id, attachment_id, position, content_type, file_name, sha256, created_at)
            SELECT DISTINCT ON (a.owner_id) a.id, a.owner_id, a.id, 0, a.content_type, a.file_name, a.sha256, a.created_at
            FROM shared.attachments a
            JOIN catalog_products.products p ON p.id = a.owner_id AND p.variant_of_product_id IS NULL
            WHERE a.owner_type = 'ProductPhoto' AND a.scan_status = 'Clean' AND a.content_removed_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM catalog_products.product_photos g WHERE g.product_id = a.owner_id)
            ORDER BY a.owner_id, a.created_at DESC, a.id DESC;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "product_photos",
                schema: "catalog_products",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attachment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    variant_attribute = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    variant_value = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    content_type = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    width = table.Column<int>(type: "integer", nullable: true),
                    height = table.Column<int>(type: "integer", nullable: true),
                    file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_photos", x => x.id);
                    table.ForeignKey(
                        name: "fk_product_photos_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog_products",
                        principalTable: "products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_product_photos_attachment_id",
                schema: "catalog_products",
                table: "product_photos",
                column: "attachment_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_product_photos_product_position",
                schema: "catalog_products",
                table: "product_photos",
                columns: new[] { "product_id", "position" });

            // CA 1: a foto de hoje (a limpa mais recente de cada produto raiz) vira a principal da galeria, sem copiar arquivo nem mudar o anexo.
            migrationBuilder.Sql(BackfillSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "product_photos",
                schema: "catalog_products");
        }
    }
}
