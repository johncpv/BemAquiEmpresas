using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <summary>
    /// FIN-10b: autoconfirmação da conciliação. Só acréscimo: o selo e o modo da conciliação confirmada por quem importou o OFX. As conciliações
    /// existentes ficam sem selo (false) e sem modo (nulo); os parâmetros novos vêm do seeder, desligados.
    /// </summary>
    public partial class FinanceReconciliationSelfConfirm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "self_confirm_mode",
                schema: "finance",
                table: "bank_reconciliations",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "self_confirmed",
                schema: "finance",
                table: "bank_reconciliations",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "self_confirm_mode",
                schema: "finance",
                table: "bank_reconciliations");

            migrationBuilder.DropColumn(
                name: "self_confirmed",
                schema: "finance",
                table: "bank_reconciliations");
        }
    }
}
