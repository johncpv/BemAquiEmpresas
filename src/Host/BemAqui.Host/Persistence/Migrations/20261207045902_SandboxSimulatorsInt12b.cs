using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SandboxSimulatorsInt12b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "simulated_bank_slips",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_integration_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    our_reference = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    our_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    digitable_line = table.Column<string>(type: "character varying(47)", maxLength: 47, nullable: false),
                    pix_text = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    paid_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    paid_on = table.Column<DateOnly>(type: "date", nullable: true),
                    requested_on = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_simulated_bank_slips", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "simulated_statement_lines",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    description = table.Column<string>(type: "character varying(140)", maxLength: 140, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_simulated_statement_lines", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_simulated_bank_slips_bank_integration_id_our_reference",
                schema: "finance",
                table: "simulated_bank_slips",
                columns: new[] { "bank_integration_id", "our_reference" });

            migrationBuilder.CreateIndex(
                name: "ix_simulated_bank_slips_bank_integration_id_updated_at",
                schema: "finance",
                table: "simulated_bank_slips",
                columns: new[] { "bank_integration_id", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ux_simulated_bank_slips_request_id",
                schema: "finance",
                table: "simulated_bank_slips",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_simulated_statement_lines_bank_account_id_date",
                schema: "finance",
                table: "simulated_statement_lines",
                columns: new[] { "bank_account_id", "date" });

            migrationBuilder.CreateIndex(
                name: "ix_simulated_statement_lines_bank_account_id_external_id",
                schema: "finance",
                table: "simulated_statement_lines",
                columns: new[] { "bank_account_id", "external_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "simulated_bank_slips",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "simulated_statement_lines",
                schema: "finance");
        }
    }
}
