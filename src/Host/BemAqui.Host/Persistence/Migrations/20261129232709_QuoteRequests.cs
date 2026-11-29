using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuoteRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "notes",
                schema: "commercial",
                table: "quotes",
                type: "character varying(2200)",
                maxLength: 2200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000,
                oldNullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_hash",
                schema: "commercial",
                table: "quotes",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_id",
                schema: "commercial",
                table: "quotes",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                schema: "commercial",
                table: "quotes",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Backoffice");

            migrationBuilder.AddColumn<Guid>(
                name: "source_app_id",
                schema: "commercial",
                table: "quotes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_app_name",
                schema: "commercial",
                table: "quotes",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_quotes_app_created",
                schema: "commercial",
                table: "quotes",
                columns: new[] { "source_app_id", "created_at" },
                filter: "source_app_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_quotes_origin_app_external",
                schema: "commercial",
                table: "quotes",
                columns: new[] { "origin", "source_app_id", "external_id" },
                unique: true,
                filter: "external_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_quotes_app_created",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropIndex(
                name: "ux_quotes_origin_app_external",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "external_hash",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "external_id",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "origin",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "source_app_id",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "source_app_name",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.AlterColumn<string>(
                name: "notes",
                schema: "commercial",
                table: "quotes",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(2200)",
                oldMaxLength: 2200,
                oldNullable: true);
        }
    }
}
