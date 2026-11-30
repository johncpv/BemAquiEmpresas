using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "terms_frozen",
                schema: "purchasing",
                table: "rfqs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "purchasing",
                table: "rfqs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "purchasing",
                table: "rfqs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_text",
                schema: "purchasing",
                table: "rfqs",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_frozen",
                schema: "purchasing",
                table: "purchase_orders",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "purchasing",
                table: "purchase_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "purchasing",
                table: "purchase_orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_text",
                schema: "purchasing",
                table: "purchase_orders",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_frozen",
                schema: "production",
                table: "production_orders",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "production",
                table: "production_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "production",
                table: "production_orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_text",
                schema: "production",
                table: "production_orders",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_frozen",
                schema: "sales",
                table: "orders",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "sales",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "sales",
                table: "orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_text",
                schema: "sales",
                table: "orders",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_frozen",
                schema: "assets",
                table: "maintenance_orders",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "assets",
                table: "maintenance_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "assets",
                table: "maintenance_orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_text",
                schema: "assets",
                table: "maintenance_orders",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_frozen",
                schema: "commercial",
                table: "contract_amendments",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "terms_template_id",
                schema: "commercial",
                table: "contract_amendments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "terms_template_revision",
                schema: "commercial",
                table: "contract_amendments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "terms_text",
                schema: "commercial",
                table: "contract_amendments",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "terms_frozen",
                schema: "purchasing",
                table: "rfqs");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "purchasing",
                table: "rfqs");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "purchasing",
                table: "rfqs");

            migrationBuilder.DropColumn(
                name: "terms_text",
                schema: "purchasing",
                table: "rfqs");

            migrationBuilder.DropColumn(
                name: "terms_frozen",
                schema: "purchasing",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "purchasing",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "purchasing",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "terms_text",
                schema: "purchasing",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "terms_frozen",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "terms_text",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "terms_frozen",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "terms_text",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "terms_frozen",
                schema: "assets",
                table: "maintenance_orders");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "assets",
                table: "maintenance_orders");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "assets",
                table: "maintenance_orders");

            migrationBuilder.DropColumn(
                name: "terms_text",
                schema: "assets",
                table: "maintenance_orders");

            migrationBuilder.DropColumn(
                name: "terms_frozen",
                schema: "commercial",
                table: "contract_amendments");

            migrationBuilder.DropColumn(
                name: "terms_template_id",
                schema: "commercial",
                table: "contract_amendments");

            migrationBuilder.DropColumn(
                name: "terms_template_revision",
                schema: "commercial",
                table: "contract_amendments");

            migrationBuilder.DropColumn(
                name: "terms_text",
                schema: "commercial",
                table: "contract_amendments");
        }
    }
}
