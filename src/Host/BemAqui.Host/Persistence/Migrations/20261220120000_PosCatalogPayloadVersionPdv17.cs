using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PosCatalogPayloadVersionPdv17 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // PDV-17: as lojas já montadas ficam na versão 1 e refazem a carga do catálogo do caixa na próxima sincronização (o código interno do item).
            migrationBuilder.AddColumn<int>(
                name: "payload_version",
                schema: "pos",
                table: "catalog_store_builds",
                type: "integer",
                nullable: false,
                defaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "payload_version",
                schema: "pos",
                table: "catalog_store_builds");
        }
    }
}
