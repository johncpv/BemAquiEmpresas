using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class DemoTenants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DEMO-02 (ADR 0063 §1): só aditiva. Falha com mensagem clara se um tenant já usa demo-, lab- ou modelo-; kind nasce de is_sandbox (Install).
            migrationBuilder.Sql(DemoCatalogSql.GuardExistingKeys);

            migrationBuilder.AddColumn<string>(
                name: "demo_branch",
                schema: "catalog",
                table: "tenants",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "demo_role",
                schema: "catalog",
                table: "tenants",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "catalog",
                table: "tenants",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Live");

            migrationBuilder.AddColumn<string>(
                name: "two_factor_mode",
                schema: "catalog",
                table: "tenants",
                type: "character varying(8)",
                maxLength: 8,
                nullable: false,
                defaultValue: "Rules");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "two_factor_mode_changed_at",
                schema: "catalog",
                table: "tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "two_factor_mode_changed_by",
                schema: "catalog",
                table: "tenants",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "two_factor_mode_reason",
                schema: "catalog",
                table: "tenants",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.Sql(DemoCatalogSql.Install);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DemoCatalogSql.Uninstall);

            migrationBuilder.DropColumn(
                name: "demo_branch",
                schema: "catalog",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "demo_role",
                schema: "catalog",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "catalog",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "two_factor_mode",
                schema: "catalog",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "two_factor_mode_changed_at",
                schema: "catalog",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "two_factor_mode_changed_by",
                schema: "catalog",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "two_factor_mode_reason",
                schema: "catalog",
                table: "tenants");
        }
    }
}
