using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <summary>
    /// INT-06a-2 (ADR 0058 §3): aplicativos parceiros no catálogo, com hash de segredo por credencial e liberação por empresa. Só acréscimo; os
    /// gatilhos avisam pelo canal <c>tenant_changed</c> para a foto em memória recarregar na hora.
    /// </summary>
    public partial class PartnerApps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "partner_apps",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    logo = table.Column<byte[]>(type: "bytea", nullable: true),
                    logo_content_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    technical_contact_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    technical_contact_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    technical_contact_phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    redirect_uris = table.Column<string[]>(type: "text[]", nullable: false),
                    start_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    requires_pairing = table.Column<bool>(type: "boolean", nullable: false),
                    webhook_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    webhook_allowed_hosts = table.Column<string[]>(type: "text[]", nullable: false),
                    allowed_scopes = table.Column<string[]>(type: "text[]", nullable: false),
                    event_types = table.Column<string[]>(type: "text[]", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    status_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status_changed_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_apps", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "partner_app_secrets",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    environment = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    secret_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_app_secrets", x => x.id);
                    table.ForeignKey(
                        name: "fk_partner_app_secrets_partner_apps_partner_app_id",
                        column: x => x.partner_app_id,
                        principalSchema: "catalog",
                        principalTable: "partner_apps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tenant_partner_apps",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    released_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant_partner_apps", x => x.id);
                    table.ForeignKey(
                        name: "fk_tenant_partner_apps_partner_apps_partner_app_id",
                        column: x => x.partner_app_id,
                        principalSchema: "catalog",
                        principalTable: "partner_apps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tenant_partner_apps_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "catalog",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_partner_app_secrets_partner_app_id_environment",
                schema: "catalog",
                table: "partner_app_secrets",
                columns: new[] { "partner_app_id", "environment" });

            migrationBuilder.CreateIndex(
                name: "ix_partner_app_secrets_secret_hash",
                schema: "catalog",
                table: "partner_app_secrets",
                column: "secret_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_partner_apps_client_id",
                schema: "catalog",
                table: "partner_apps",
                column: "client_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tenant_partner_apps_partner_app_id",
                schema: "catalog",
                table: "tenant_partner_apps",
                column: "partner_app_id");

            migrationBuilder.CreateIndex(
                name: "ix_tenant_partner_apps_tenant_id_partner_app_id",
                schema: "catalog",
                table: "tenant_partner_apps",
                columns: new[] { "tenant_id", "partner_app_id" },
                unique: true);

            migrationBuilder.Sql(BemAqui.Platform.Infrastructure.Catalog.CatalogNotifySql.InstallPartnerApps);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(BemAqui.Platform.Infrastructure.Catalog.CatalogNotifySql.UninstallPartnerApps);

            migrationBuilder.DropTable(
                name: "partner_app_secrets",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "tenant_partner_apps",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "partner_apps",
                schema: "catalog");
        }
    }
}
