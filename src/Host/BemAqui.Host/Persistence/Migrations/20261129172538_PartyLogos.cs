using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartyLogos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "party_logo_id",
                schema: "commercial",
                table: "quotes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "party_logo_id",
                schema: "purchasing",
                table: "purchase_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "logo_attachment_id",
                schema: "parties",
                table: "parties",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "party_logo_id",
                schema: "commercial",
                table: "contracts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "party_logo_id",
                schema: "commercial",
                table: "contract_amendments",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "party_logo_id",
                schema: "commercial",
                table: "quotes");

            migrationBuilder.DropColumn(
                name: "party_logo_id",
                schema: "purchasing",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "logo_attachment_id",
                schema: "parties",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "party_logo_id",
                schema: "commercial",
                table: "contracts");

            migrationBuilder.DropColumn(
                name: "party_logo_id",
                schema: "commercial",
                table: "contract_amendments");
        }
    }
}
