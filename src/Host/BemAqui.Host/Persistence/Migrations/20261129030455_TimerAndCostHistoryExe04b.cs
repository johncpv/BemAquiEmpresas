using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TimerAndCostHistoryExe04b : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ended_at",
                schema: "commercial",
                table: "project_time_entries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "started_at",
                schema: "commercial",
                table: "project_time_entries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "project_timers",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_id = table.Column<Guid>(type: "uuid", nullable: true),
                    started_by = table.Column<Guid>(type: "uuid", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    work_date = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_project_timers", x => x.id);
                    table.ForeignKey(
                        name: "fk_project_timers_project_stages_stage_id",
                        column: x => x.stage_id,
                        principalSchema: "commercial",
                        principalTable: "project_stages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_project_timers_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "commercial",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "time_entry_cost_history",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    time_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seq = table.Column<int>(type: "integer", nullable: false),
                    previous_hourly_cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    hourly_cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    previous_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_time_entry_cost_history", x => x.id);
                    table.ForeignKey(
                        name: "fk_time_entry_cost_history_project_time_entries_time_entry_id",
                        column: x => x.time_entry_id,
                        principalSchema: "commercial",
                        principalTable: "project_time_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_project_timers_employee_id",
                schema: "commercial",
                table: "project_timers",
                column: "employee_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_project_timers_project_id",
                schema: "commercial",
                table: "project_timers",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ix_project_timers_stage_id",
                schema: "commercial",
                table: "project_timers",
                column: "stage_id");

            migrationBuilder.CreateIndex(
                name: "ix_time_entry_cost_history_time_entry_id_seq",
                schema: "commercial",
                table: "time_entry_cost_history",
                columns: new[] { "time_entry_id", "seq" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "project_timers",
                schema: "commercial");

            migrationBuilder.DropTable(
                name: "time_entry_cost_history",
                schema: "commercial");

            migrationBuilder.DropColumn(
                name: "ended_at",
                schema: "commercial",
                table: "project_time_entries");

            migrationBuilder.DropColumn(
                name: "started_at",
                schema: "commercial",
                table: "project_time_entries");
        }
    }
}
