using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfiguratorCfg03a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "professional_register",
                schema: "identity",
                table: "users",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "configurations",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    root_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    is_current = table.Column<bool>(type: "boolean", nullable: false),
                    configurator_id = table.Column<Guid>(type: "uuid", nullable: false),
                    configurator_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    configurator_revision = table.Column<int>(type: "integer", nullable: false),
                    definition_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    engine_version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    quote_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    project_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    inputs = table.Column<string>(type: "jsonb", nullable: false),
                    estimated_keys = table.Column<string>(type: "jsonb", nullable: false),
                    values = table.Column<string>(type: "jsonb", nullable: false),
                    specification = table.Column<string>(type: "jsonb", nullable: false),
                    explanation = table.Column<string>(type: "jsonb", nullable: false),
                    notes = table.Column<string>(type: "jsonb", nullable: false),
                    note_pending_count = table.Column<int>(type: "integer", nullable: false),
                    product_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    product_pending = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    product_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    product_defined_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    uses_unvalidated = table.Column<bool>(type: "boolean", nullable: false),
                    unvalidated_constants = table.Column<string>(type: "jsonb", nullable: false),
                    has_pending = table.Column<bool>(type: "boolean", nullable: false),
                    blocked = table.Column<bool>(type: "boolean", nullable: false),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    adjustment_count = table.Column<int>(type: "integer", nullable: false),
                    result_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    validated_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    validation_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    validation_requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    calculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    calculated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    validated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    validated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    validation_notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    responsible_register = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<Guid>(type: "uuid", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    parent_configuration_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_configurations", x => x.id);
                    table.CheckConstraint("ck_configurations_cancelled", "status <> 'Cancelled' OR (cancelled_at IS NOT NULL AND cancel_reason IS NOT NULL)");
                    table.CheckConstraint("ck_configurations_origin", "origin IN ('Quote', 'Project', 'Standalone')");
                    table.CheckConstraint("ck_configurations_revision", "revision >= 0");
                    table.CheckConstraint("ck_configurations_status", "status IN ('Suggested', 'Validated', 'Superseded', 'Cancelled')");
                    table.CheckConstraint("ck_configurations_validated", "status NOT IN ('Validated', 'Superseded') OR (validated_at IS NOT NULL AND validated_hash IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "configuration_checks",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    configuration_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    severity = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    state = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    label = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_configuration_checks", x => x.id);
                    table.ForeignKey(
                        name: "fk_configuration_checks_configurations_configuration_id",
                        column: x => x.configuration_id,
                        principalSchema: "configurator",
                        principalTable: "configurations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "configuration_lines",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    configuration_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    group_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    unit_id = table.Column<Guid>(type: "uuid", nullable: true),
                    scrap_pct = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    source = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    rule_ids = table.Column<string>(type: "jsonb", nullable: false),
                    pending = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    pending_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    pending_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    override_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    original_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    original_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    original_pending = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_removed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_configuration_lines", x => x.id);
                    table.CheckConstraint("ck_configuration_lines_quantity", "quantity IS NULL OR quantity > 0");
                    table.CheckConstraint("ck_configuration_lines_source", "source IN ('Rule', 'Manual')");
                    table.ForeignKey(
                        name: "fk_configuration_lines_configurations_configuration_id",
                        column: x => x.configuration_id,
                        principalSchema: "configurator",
                        principalTable: "configurations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_configuration_checks_configuration",
                schema: "configurator",
                table: "configuration_checks",
                column: "configuration_id");

            migrationBuilder.CreateIndex(
                name: "ix_configuration_lines_configuration",
                schema: "configurator",
                table: "configuration_lines",
                columns: new[] { "configuration_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ux_configuration_lines_item",
                schema: "configurator",
                table: "configuration_lines",
                columns: new[] { "configuration_id", "item_id" },
                unique: true,
                filter: "item_id IS NOT NULL AND pending = 'None' AND NOT is_removed");

            migrationBuilder.CreateIndex(
                name: "ix_configurations_calculated_by",
                schema: "configurator",
                table: "configurations",
                column: "calculated_by");

            migrationBuilder.CreateIndex(
                name: "ix_configurations_quote_item",
                schema: "configurator",
                table: "configurations",
                column: "quote_item_id",
                filter: "quote_item_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_configurations_status_current",
                schema: "configurator",
                table: "configurations",
                columns: new[] { "status", "is_current" });

            migrationBuilder.CreateIndex(
                name: "ux_configurations_number_revision",
                schema: "configurator",
                table: "configurations",
                columns: new[] { "number", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_configurations_root_current",
                schema: "configurator",
                table: "configurations",
                column: "root_id",
                unique: true,
                filter: "is_current");

            migrationBuilder.CreateIndex(
                name: "ux_configurations_root_revision",
                schema: "configurator",
                table: "configurations",
                columns: new[] { "root_id", "revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "configuration_checks",
                schema: "configurator");

            migrationBuilder.DropTable(
                name: "configuration_lines",
                schema: "configurator");

            migrationBuilder.DropTable(
                name: "configurations",
                schema: "configurator");

            migrationBuilder.DropColumn(
                name: "professional_register",
                schema: "identity",
                table: "users");
        }
    }
}
