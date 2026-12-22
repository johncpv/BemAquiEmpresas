using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PosDeviceEventClaimOk : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // O evento diz ser deste aparelho, caixa e época. Falso: fica gravado, mas fora da sequência da época (a fila antiga de um aparelho
            // registrado de novo não ocupa os números do registro novo). Os eventos que já existem ficam como antes (true).
            migrationBuilder.AddColumn<bool>(
                name: "claim_ok",
                schema: "pos",
                table: "device_events",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "claim_ok",
                schema: "pos",
                table: "device_events");
        }
    }
}
