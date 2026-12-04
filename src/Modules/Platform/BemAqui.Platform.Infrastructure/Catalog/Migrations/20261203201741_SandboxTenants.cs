using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Platform.Infrastructure.Catalog.Migrations
{
    /// <inheritdoc />
    public partial class SandboxTenants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // INT-12a CA 1: só aditiva. Falha com mensagem clara se já houver chave sbx- (o CHECK amarra o prefixo à marca); nenhum tenant existente muda.
            migrationBuilder.Sql(SandboxCatalogSql.GuardExistingKeys);

            migrationBuilder.AddColumn<bool>(
                name: "is_sandbox",
                schema: "catalog",
                table: "tenants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "sandbox_owner_email",
                schema: "catalog",
                table: "tenants",
                type: "character varying(320)",
                maxLength: 320,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sandbox_invite_addresses",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approved_by_admin_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sandbox_invite_addresses", x => x.id);
                    table.ForeignKey(
                        name: "fk_sandbox_invite_addresses_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "catalog",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sandbox_invite_addresses_tenant_id_email",
                schema: "catalog",
                table: "sandbox_invite_addresses",
                columns: new[] { "tenant_id", "email" },
                unique: true);

            migrationBuilder.Sql(SandboxCatalogSql.Install);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SandboxCatalogSql.Uninstall);

            migrationBuilder.DropTable(
                name: "sandbox_invite_addresses",
                schema: "catalog");

            migrationBuilder.DropColumn(
                name: "is_sandbox",
                schema: "catalog",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "sandbox_owner_email",
                schema: "catalog",
                table: "tenants");
        }
    }
}
