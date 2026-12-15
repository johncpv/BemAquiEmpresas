using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PricingPolicyPrc01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "pricing");

            migrationBuilder.CreateTable(
                name: "category_rules",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_basis = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    tax_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    commission_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    expenses_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    min_margin_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    copied_from_catalog = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_category_rules", x => x.id);
                    table.CheckConstraint("ck_category_rules_percents", "(pct IS NULL OR pct BETWEEN 0 AND 1000) AND (tax_pct IS NULL OR tax_pct BETWEEN 0 AND 99.9999) AND (commission_pct IS NULL OR commission_pct BETWEEN 0 AND 99.9999) AND (expenses_pct IS NULL OR expenses_pct BETWEEN 0 AND 99.9999) AND (min_margin_pct IS NULL OR min_margin_pct BETWEEN 0 AND 99.9999)");
                });

            migrationBuilder.CreateTable(
                name: "policies",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    cost_basis = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    default_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    tax_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    commission_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    expenses_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    rounding = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    min_margin_pct = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    cost_alert_pct = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    configured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    configured_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_policies", x => x.id);
                    table.CheckConstraint("ck_policies_cost_alert", "cost_alert_pct > 0 AND cost_alert_pct <= 100");
                    table.CheckConstraint("ck_policies_percents", "tax_pct BETWEEN 0 AND 99.9999 AND commission_pct BETWEEN 0 AND 99.9999 AND expenses_pct BETWEEN 0 AND 99.9999 AND (min_margin_pct IS NULL OR min_margin_pct BETWEEN 0 AND 99.9999) AND (default_pct IS NULL OR default_pct BETWEEN 0 AND 1000)");
                    table.CheckConstraint("ck_policies_scope", "scope = 'tenant'");
                });

            migrationBuilder.CreateIndex(
                name: "ix_category_rules_category_id",
                schema: "pricing",
                table: "category_rules",
                column: "category_id",
                unique: true,
                filter: "NOT is_deleted");

            migrationBuilder.CreateIndex(
                name: "ix_policies_scope",
                schema: "pricing",
                table: "policies",
                column: "scope",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "category_rules",
                schema: "pricing");

            migrationBuilder.DropTable(
                name: "policies",
                schema: "pricing");
        }
    }
}
