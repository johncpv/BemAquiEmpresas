using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerHealthInt15 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "missing_batch_business_days",
                schema: "finance",
                table: "partner_account_settings",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "partner_api_refusals",
                schema: "shared",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    method = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    route = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    message = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_api_refusals", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_settlement_batches_client_id_date",
                schema: "finance",
                table: "settlement_batches",
                columns: new[] { "client_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_api_refusals_client_at",
                schema: "shared",
                table: "partner_api_refusals",
                columns: new[] { "client_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_api_refusals_occurred_at",
                schema: "shared",
                table: "partner_api_refusals",
                column: "occurred_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "partner_api_refusals",
                schema: "shared");

            migrationBuilder.DropIndex(
                name: "ix_settlement_batches_client_id_date",
                schema: "finance",
                table: "settlement_batches");

            migrationBuilder.DropColumn(
                name: "missing_batch_business_days",
                schema: "finance",
                table: "partner_account_settings");
        }
    }
}
