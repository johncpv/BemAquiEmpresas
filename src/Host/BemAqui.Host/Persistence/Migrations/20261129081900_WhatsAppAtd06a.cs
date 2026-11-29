using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WhatsAppAtd06a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "whatsapp_logs",
                schema: "shared",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    to = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    template = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    variables = table.Column<string>(type: "jsonb", nullable: false),
                    related_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    related_id = table.Column<Guid>(type: "uuid", nullable: true),
                    dedup_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    provider_message_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    scheduled_for = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    not_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    opt_in_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    opt_in_text_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: true),
                    app_id = table.Column<Guid>(type: "uuid", nullable: true),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_notice_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notices = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_whatsapp_logs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "whatsapp_opt_outs",
                schema: "shared",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    opted_out_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_whatsapp_opt_outs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "whatsapp_settings",
                schema: "shared",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_whatsapp_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_logs_connection_id_released_at",
                schema: "shared",
                table: "whatsapp_logs",
                columns: new[] { "connection_id", "released_at" });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_logs_dedup_key",
                schema: "shared",
                table: "whatsapp_logs",
                column: "dedup_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_logs_related_type_related_id",
                schema: "shared",
                table: "whatsapp_logs",
                columns: new[] { "related_type", "related_id" });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_logs_status_scheduled_for",
                schema: "shared",
                table: "whatsapp_logs",
                columns: new[] { "status", "scheduled_for" });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_logs_to_released_at",
                schema: "shared",
                table: "whatsapp_logs",
                columns: new[] { "to", "released_at" });

            migrationBuilder.CreateIndex(
                name: "ix_whatsapp_opt_outs_phone",
                schema: "shared",
                table: "whatsapp_opt_outs",
                column: "phone",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "whatsapp_logs",
                schema: "shared");

            migrationBuilder.DropTable(
                name: "whatsapp_opt_outs",
                schema: "shared");

            migrationBuilder.DropTable(
                name: "whatsapp_settings",
                schema: "shared");
        }
    }
}
