using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfiguratorCfg01b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "configurator");

            migrationBuilder.CreateTable(
                name: "configurators",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    responsibility_notice = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_configurators", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "configurator_revisions",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    configurator_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    definition = table.Column<string>(type: "jsonb", nullable: false),
                    schema_version = table.Column<int>(type: "integer", nullable: false),
                    definition_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    engine_version = table.Column<int>(type: "integer", nullable: true),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_by = table.Column<Guid>(type: "uuid", nullable: true),
                    responsibility_notice_accepted = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    copied_from_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    question_count = table.Column<int>(type: "integer", nullable: false),
                    constant_count = table.Column<int>(type: "integer", nullable: false),
                    table_count = table.Column<int>(type: "integer", nullable: false),
                    last_change_summary = table.Column<string>(type: "jsonb", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_configurator_revisions", x => x.id);
                    table.ForeignKey(
                        name: "fk_configurator_revisions_configurators_configurator_id",
                        column: x => x.configurator_id,
                        principalSchema: "configurator",
                        principalTable: "configurators",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "configurator_tables",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    table_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    kind = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    notes = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    columns = table.Column<string>(type: "jsonb", nullable: false),
                    rows = table.Column<string>(type: "jsonb", nullable: false),
                    row_count = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_configurator_tables", x => x.id);
                    table.ForeignKey(
                        name: "fk_configurator_tables_configurator_revisions_revision_id",
                        column: x => x.revision_id,
                        principalSchema: "configurator",
                        principalTable: "configurator_revisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_configurator_revisions_draft",
                schema: "configurator",
                table: "configurator_revisions",
                column: "configurator_id",
                unique: true,
                filter: "status = 'Draft'");

            migrationBuilder.CreateIndex(
                name: "ux_configurator_revisions_number",
                schema: "configurator",
                table: "configurator_revisions",
                columns: new[] { "configurator_id", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_configurator_revisions_released",
                schema: "configurator",
                table: "configurator_revisions",
                column: "configurator_id",
                unique: true,
                filter: "status = 'Released'");

            migrationBuilder.CreateIndex(
                name: "ux_configurator_tables_key",
                schema: "configurator",
                table: "configurator_tables",
                columns: new[] { "revision_id", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_configurator_tables_table_id",
                schema: "configurator",
                table: "configurator_tables",
                columns: new[] { "revision_id", "table_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_configurators_code",
                schema: "configurator",
                table: "configurators",
                column: "code",
                unique: true,
                filter: "NOT is_deleted");

            migrationBuilder.Sql("""
                ALTER TABLE configurator.configurator_revisions
                    ADD CONSTRAINT ck_configurator_revisions_status CHECK (status IN ('Draft', 'Released', 'Superseded')),
                    ADD CONSTRAINT ck_configurator_revisions_number CHECK (revision >= 0),
                    ADD CONSTRAINT ck_configurator_revisions_counts CHECK (question_count >= 0 AND constant_count >= 0 AND table_count >= 0),
                    ADD CONSTRAINT ck_configurator_revisions_released CHECK (status = 'Draft' OR released_at IS NOT NULL);
                ALTER TABLE configurator.configurator_tables
                    ADD CONSTRAINT ck_configurator_tables_kind CHECK (kind IN ('Exact', 'Range')),
                    ADD CONSTRAINT ck_configurator_tables_row_count CHECK (row_count >= 0);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "configurator_tables",
                schema: "configurator");

            migrationBuilder.DropTable(
                name: "configurator_revisions",
                schema: "configurator");

            migrationBuilder.DropTable(
                name: "configurators",
                schema: "configurator");
        }
    }
}
