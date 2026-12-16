using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReconciliationLaunchBnk05a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "review_required",
                schema: "finance",
                table: "bank_reconciliations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reviewed_at",
                schema: "finance",
                table: "bank_reconciliations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reviewed_by",
                schema: "finance",
                table: "bank_reconciliations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_reconciliations_review_required",
                schema: "finance",
                table: "bank_reconciliations",
                column: "review_required",
                filter: "review_required AND reviewed_at IS NULL AND undone_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bank_reconciliations_review_required",
                schema: "finance",
                table: "bank_reconciliations");

            migrationBuilder.DropColumn(
                name: "review_required",
                schema: "finance",
                table: "bank_reconciliations");

            migrationBuilder.DropColumn(
                name: "reviewed_at",
                schema: "finance",
                table: "bank_reconciliations");

            migrationBuilder.DropColumn(
                name: "reviewed_by",
                schema: "finance",
                table: "bank_reconciliations");
        }
    }
}
