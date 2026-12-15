using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartnerContractExternalRefs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "revenue_account_id",
                schema: "commercial",
                table: "contracts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "quote_id",
                schema: "commercial",
                table: "contracts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "external_origin",
                schema: "commercial",
                table: "contracts",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "external_id",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "external_quantity",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "external_unit_price",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "contract_external_refs",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_id = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: true),
                    category = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contract_external_refs", x => x.id);
                    table.ForeignKey(
                        name: "fk_contract_external_refs_contracts_contract_id",
                        column: x => x.contract_id,
                        principalSchema: "commercial",
                        principalTable: "contracts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contract_external_agreements",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    ref_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    reference = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: true),
                    ends_on = table.Column<DateOnly>(type: "date", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    superseded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contract_external_agreements", x => x.id);
                    table.ForeignKey(
                        name: "fk_contract_external_agreements_contract_external_refs_ref_id",
                        column: x => x.ref_id,
                        principalSchema: "commercial",
                        principalTable: "contract_external_refs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_contract_subscriptions_contract_external_item",
                schema: "commercial",
                table: "contract_subscriptions",
                columns: new[] { "contract_id", "external_id", "item_id" },
                unique: true,
                filter: "external_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_contract_external_agreements_ref_id_current",
                schema: "commercial",
                table: "contract_external_agreements",
                column: "ref_id",
                unique: true,
                filter: "superseded_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_contract_external_agreements_ref_id_sequence",
                schema: "commercial",
                table: "contract_external_agreements",
                columns: new[] { "ref_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_contract_external_refs_app_external",
                schema: "commercial",
                table: "contract_external_refs",
                columns: new[] { "app_id", "external_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_contract_external_refs_app_party",
                schema: "commercial",
                table: "contract_external_refs",
                columns: new[] { "app_id", "party_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_contract_external_refs_contract_id",
                schema: "commercial",
                table: "contract_external_refs",
                column: "contract_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "contract_external_agreements",
                schema: "commercial");

            migrationBuilder.DropTable(
                name: "contract_external_refs",
                schema: "commercial");

            migrationBuilder.DropIndex(
                name: "ix_contract_subscriptions_contract_external_item",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "external_origin",
                schema: "commercial",
                table: "contracts");

            migrationBuilder.DropColumn(
                name: "external_id",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "external_quantity",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "external_unit_price",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.AlterColumn<Guid>(
                name: "revenue_account_id",
                schema: "commercial",
                table: "contracts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "quote_id",
                schema: "commercial",
                table: "contracts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
