using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerReceivablesInt08a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "titles_revenue",
                schema: "finance",
                table: "partner_period_closings",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "partner_receivable_parts",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_receivable_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    nature = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_receivable_parts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_receivables",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    app_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    receivable_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    contract_external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: true),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    collection = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    body_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    collection_pending = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    reissue_pending = table.Column<bool>(type: "boolean", nullable: false),
                    reduced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_receivables", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_partner_receivable_parts_account_id",
                schema: "finance",
                table: "partner_receivable_parts",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_partner_receivable_parts_partner_receivable_id_revision_nat",
                schema: "finance",
                table: "partner_receivable_parts",
                columns: new[] { "partner_receivable_id", "revision", "nature" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_receivables_app_external",
                schema: "finance",
                table: "partner_receivables",
                columns: new[] { "app_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_receivables_app_id_competence",
                schema: "finance",
                table: "partner_receivables",
                columns: new[] { "app_id", "competence" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_receivables_receivable_id",
                schema: "finance",
                table: "partner_receivables",
                column: "receivable_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_receivable_parts",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "partner_receivables",
                schema: "finance");

            migrationBuilder.DropColumn(
                name: "titles_revenue",
                schema: "finance",
                table: "partner_period_closings");
        }
    }
}
