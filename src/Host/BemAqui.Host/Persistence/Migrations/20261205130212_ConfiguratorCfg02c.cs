using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConfiguratorCfg02c : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "test_cases_passed",
                schema: "configurator",
                table: "configurator_revisions",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "engine_check_state",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_checked_version = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_engine_check_state", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "engine_checks",
                schema: "configurator",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    configurator_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_version = table.Column<int>(type: "integer", nullable: false),
                    to_version = table.Column<int>(type: "integer", nullable: false),
                    passed = table.Column<int>(type: "integer", nullable: false),
                    failed = table.Column<int>(type: "integer", nullable: false),
                    summary = table.Column<string>(type: "jsonb", nullable: false),
                    ran_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_engine_checks", x => x.id);
                    table.ForeignKey(
                        name: "fk_engine_checks_configurator_revisions_revision_id",
                        column: x => x.revision_id,
                        principalSchema: "configurator",
                        principalTable: "configurator_revisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_engine_checks_configurators_configurator_id",
                        column: x => x.configurator_id,
                        principalSchema: "configurator",
                        principalTable: "configurators",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_engine_checks_configurator_id_ran_at",
                schema: "configurator",
                table: "engine_checks",
                columns: new[] { "configurator_id", "ran_at" });

            migrationBuilder.CreateIndex(
                name: "ux_engine_checks_revision_version",
                schema: "configurator",
                table: "engine_checks",
                columns: new[] { "revision_id", "to_version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "engine_check_state",
                schema: "configurator");

            migrationBuilder.DropTable(
                name: "engine_checks",
                schema: "configurator");

            migrationBuilder.DropColumn(
                name: "test_cases_passed",
                schema: "configurator",
                table: "configurator_revisions");
        }
    }
}
