using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StageMilestonesExe05a : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // EXE-05a: só colunas anuláveis, CHECKs que as linhas de hoje já cumprem (sem letra e sem StageCompleted) e a troca do índice do registro
            // de gatilhos (o novo nasce antes de o antigo sair, na mesma transação). Nenhuma linha é apagada nem alterada.
            migrationBuilder.AddColumn<string>(
                name: "trigger_stage_code",
                schema: "finance",
                table: "receivables",
                type: "character(1)",
                fixedLength: true,
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "trigger_stage_code",
                schema: "commercial",
                table: "quote_milestones",
                type: "character(1)",
                fixedLength: true,
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stage_code",
                schema: "finance",
                table: "project_trigger_events",
                type: "character(1)",
                fixedLength: true,
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "trigger_stage_code",
                schema: "commercial",
                table: "contract_milestones",
                type: "character(1)",
                fixedLength: true,
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "trigger_stage_code",
                schema: "commercial",
                table: "contract_amendment_milestones",
                type: "character(1)",
                fixedLength: true,
                maxLength: 1,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_receivables_trigger_stage_code",
                schema: "finance",
                table: "receivables",
                sql: "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_quote_milestones_trigger_stage_code",
                schema: "commercial",
                table: "quote_milestones",
                sql: "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')");

            migrationBuilder.CreateIndex(
                name: "ux_project_trigger_events_project_event_stage",
                schema: "finance",
                table: "project_trigger_events",
                columns: new[] { "project_id", "event", "stage_code" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.DropIndex(
                name: "ux_project_trigger_events_project_event",
                schema: "finance",
                table: "project_trigger_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_contract_milestones_trigger_stage_code",
                schema: "commercial",
                table: "contract_milestones",
                sql: "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_contract_amendment_milestones_trigger_stage_code",
                schema: "commercial",
                table: "contract_amendment_milestones",
                sql: "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_receivables_trigger_stage_code",
                schema: "finance",
                table: "receivables");

            migrationBuilder.DropCheckConstraint(
                name: "ck_quote_milestones_trigger_stage_code",
                schema: "commercial",
                table: "quote_milestones");

            migrationBuilder.DropIndex(
                name: "ux_project_trigger_events_project_event_stage",
                schema: "finance",
                table: "project_trigger_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_contract_milestones_trigger_stage_code",
                schema: "commercial",
                table: "contract_milestones");

            migrationBuilder.DropCheckConstraint(
                name: "ck_contract_amendment_milestones_trigger_stage_code",
                schema: "commercial",
                table: "contract_amendment_milestones");

            migrationBuilder.DropColumn(
                name: "trigger_stage_code",
                schema: "finance",
                table: "receivables");

            migrationBuilder.DropColumn(
                name: "trigger_stage_code",
                schema: "commercial",
                table: "quote_milestones");

            migrationBuilder.DropColumn(
                name: "stage_code",
                schema: "finance",
                table: "project_trigger_events");

            migrationBuilder.DropColumn(
                name: "trigger_stage_code",
                schema: "commercial",
                table: "contract_milestones");

            migrationBuilder.DropColumn(
                name: "trigger_stage_code",
                schema: "commercial",
                table: "contract_amendment_milestones");

            migrationBuilder.CreateIndex(
                name: "ux_project_trigger_events_project_event",
                schema: "finance",
                table: "project_trigger_events",
                columns: new[] { "project_id", "event" },
                unique: true);
        }
    }
}
