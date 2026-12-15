using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class ConectaRegistrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "conecta_registration_proofs",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    proof_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    admin_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_conecta_registration_proofs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "conecta_registrations",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    conecta_environment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    secret_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pending_secret_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    previous_secret_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    previous_valid_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    confirm_token_cipher = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    confirm_before = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    start_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    redirect_uri = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    webhook_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    registered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    registered_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    rotated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_conecta_registrations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_conecta_registration_proofs_expires_at",
                schema: "catalog",
                table: "conecta_registration_proofs",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_conecta_registration_proofs_proof_hash",
                schema: "catalog",
                table: "conecta_registration_proofs",
                column: "proof_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_conecta_registrations_conecta_environment_id",
                schema: "catalog",
                table: "conecta_registrations",
                column: "conecta_environment_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "conecta_registration_proofs",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "conecta_registrations",
                schema: "catalog");
        }
    }
}
