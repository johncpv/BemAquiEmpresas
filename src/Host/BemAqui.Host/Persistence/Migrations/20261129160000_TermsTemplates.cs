using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TermsTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "contract_terms_template_id",
                schema: "commercial",
                table: "quotes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "contract_terms_template_revision",
                schema: "commercial",
                table: "quotes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "contract_terms_text",
                schema: "commercial",
                table: "quotes",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_frozen",
                schema: "commercial",
                table: "quotes",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "commercial",
                table: "quotes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "commercial",
                table: "quotes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_text",
                schema: "commercial",
                table: "quotes",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms",
                schema: "commercial",
                table: "contracts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "commercial",
                table: "contracts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "commercial",
                table: "contracts",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "terms_templates",
                schema: "shared",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    profile = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    text = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terms_templates", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_terms_templates_document_type_name",
                schema: "shared",
                table: "terms_templates",
                columns: new[] { "document_type", "name" });

            migrationBuilder.CreateIndex(
                name: "ux_terms_templates_default",
                schema: "shared",
                table: "terms_templates",
                column: "document_type",
                unique: true,
                filter: "is_default AND NOT is_deleted");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "terms_templates",
                schema: "shared");

            migrationBuilder.DropColumn(
                name: "contract_terms_template_id",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "contract_terms_template_revision",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "contract_terms_text",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "terms_frozen",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "terms_text",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "terms",
                schema: "commercial",
                table: "contracts");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "commercial",
                table: "contracts");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "commercial",
                table: "contracts");
        }
    }
}
