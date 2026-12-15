using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FinanceSettlementGroupsInt14b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "checked_without_statement_at",
                schema: "finance",
                table: "settlement_batches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "checked_without_statement_by",
                schema: "finance",
                table: "settlement_batches",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "checked_without_statement_reason",
                schema: "finance",
                table: "settlement_batches",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "difference",
                schema: "finance",
                table: "bank_reconciliations",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "partial",
                schema: "finance",
                table: "bank_reconciliations",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "checked_without_statement_at",
                schema: "finance",
                table: "settlement_batches");

            migrationBuilder.DropColumn(
                name: "checked_without_statement_by",
                schema: "finance",
                table: "settlement_batches");

            migrationBuilder.DropColumn(
                name: "checked_without_statement_reason",
                schema: "finance",
                table: "settlement_batches");

            migrationBuilder.DropColumn(
                name: "difference",
                schema: "finance",
                table: "bank_reconciliations");

            migrationBuilder.DropColumn(
                name: "partial",
                schema: "finance",
                table: "bank_reconciliations");
        }
    }
}
