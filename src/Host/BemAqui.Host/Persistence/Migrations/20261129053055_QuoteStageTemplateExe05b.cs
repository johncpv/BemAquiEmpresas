using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QuoteStageTemplateExe05b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "stage_template_id",
                schema: "commercial",
                table: "quotes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "stage_template_revision",
                schema: "commercial",
                table: "quotes",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "stage_template_id",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "stage_template_revision",
                schema: "commercial",
                table: "quotes");
        }
    }
}
