using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CashSessionEndedPdv18 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // PDV-18 (ADR 0065): quem encerrou o turno de outro operador, quando e por quê. Só colunas novas, anuláveis.
            migrationBuilder.AddColumn<string>(
                name: "end_reason",
                schema: "pos",
                table: "cash_sessions",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ended_at",
                schema: "pos",
                table: "cash_sessions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ended_by",
                schema: "pos",
                table: "cash_sessions",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "end_reason",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "ended_at",
                schema: "pos",
                table: "cash_sessions");

            migrationBuilder.DropColumn(
                name: "ended_by",
                schema: "pos",
                table: "cash_sessions");
        }
    }
}
