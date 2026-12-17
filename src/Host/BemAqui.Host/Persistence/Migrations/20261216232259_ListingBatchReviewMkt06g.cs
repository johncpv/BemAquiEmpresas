using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ListingBatchReviewMkt06g : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "attempt_at",
                schema: "marketplaces",
                table: "listing_draft_variations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "progress_at",
                schema: "marketplaces",
                table: "listing_batches",
                type: "timestamp with time zone",
                nullable: true);

            // Revisão M2: a variação já tentada antes desta coluna conta pela tentativa da ficha (o teto das últimas 24 h não a esquece).
            migrationBuilder.Sql(
                "UPDATE marketplaces.listing_draft_variations v SET attempt_at = d.publish_attempt_at FROM marketplaces.listing_drafts d " +
                "WHERE v.draft_id = d.id AND v.attempt_key IS NOT NULL AND v.attempt_at IS NULL AND d.publish_attempt_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "attempt_at",
                schema: "marketplaces",
                table: "listing_draft_variations");

            migrationBuilder.DropColumn(
                name: "progress_at",
                schema: "marketplaces",
                table: "listing_batches");
        }
    }
}
