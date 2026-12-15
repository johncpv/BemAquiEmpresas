using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConnectedAppsInt04 : Migration
    {
        // Pedido legado: source_app_id ainda é o id da conexão (depois do primeiro passo, igual a source_connection_id). Aplicativo de destino é o
        // da conexão (nulo se a conexão foi apagada). Perdedor: tem externalId e outro pedido fica com a mesma chave do índice único
        // (origin, source_app_id, external_id; nulos iguais): um pedido que já estava no lugar ganha; entre os legados, o mais novo.
        private const string LegacyOrders = """
            WITH legacy AS (
                SELECT o.id, o.origin, o.external_id, o.source_connection_id, c.app_id AS target_app,
                       row_number() OVER (PARTITION BY o.origin, c.app_id, o.external_id ORDER BY o.created_at DESC, o.id DESC) AS rn
                FROM sales.orders o LEFT JOIN identity.app_connections c ON c.id = o.source_connection_id
                WHERE o.source_connection_id IS NOT NULL AND o.source_app_id = o.source_connection_id),
            losers AS (
                SELECT l.id, l.external_id, l.source_connection_id, l.target_app FROM legacy l
                WHERE l.external_id IS NOT NULL AND (l.rn > 1 OR EXISTS (
                    SELECT 1 FROM sales.orders x
                    WHERE x.origin = l.origin AND x.external_id = l.external_id AND x.source_app_id IS NOT DISTINCT FROM l.target_app
                      AND NOT (x.source_connection_id IS NOT NULL AND x.source_app_id IS NOT DISTINCT FROM x.source_connection_id))))
            """;

        /// <summary>
        /// INT-04 CA 6 e revisão de segurança: <c>source_app_id</c> passa a ser o aplicativo e a conexão que criou fica em <c>source_connection_id</c>,
        /// sem perder dado. Todo pedido de conexão existente vai para o aplicativo dela; pedido de conexão apagada fica com <c>source_app_id</c> nulo
        /// (o id antigo continua em <c>source_connection_id</c>); o perdedor da colisão do índice único guarda o <c>external_id</c> original na
        /// auditoria (Updated, origem "Sistema · migration INT-04") e fica com ele nulo. Idempotente: só toca pedido ainda no formato antigo.
        /// Pública para o teste com dados semeados.
        /// </summary>
        public static readonly string OrdersToAppSql =
            "UPDATE sales.orders SET source_connection_id = source_app_id WHERE source_app_id IS NOT NULL AND source_connection_id IS NULL;\n"
            + BemAqui.BuildingBlocks.Persistence.Auditing.AuditLogSql.InsertFrom(LegacyOrders + "\n" + """
                SELECT gen_random_uuid(), 'SalesOrder', l.id::text, 'Updated', NULL, now(), 'Sistema · migration INT-04 (ADR 0053)',
                       jsonb_build_object('externalId', jsonb_build_object('old', l.external_id, 'new', NULL::text),
                                          'sourceAppId', jsonb_build_object('old', l.source_connection_id, 'new', l.target_app))
                FROM losers l;
                """)
            + "\n" + LegacyOrders + "\n" + """
                UPDATE sales.orders o SET external_id = NULL FROM losers l WHERE o.id = l.id;
                """
            + "\n" + """
                UPDATE sales.orders o SET source_app_id = c.app_id
                FROM sales.orders s LEFT JOIN identity.app_connections c ON c.id = s.source_connection_id
                WHERE s.id = o.id AND o.source_connection_id IS NOT NULL AND o.source_app_id = o.source_connection_id;
                """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "email_set_by_app",
                schema: "parties",
                table: "parties",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "phone_set_by_app",
                schema: "parties",
                table: "parties",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "secret_version",
                schema: "shared",
                table: "outbound_webhook_subscriptions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "source_connection_id",
                schema: "sales",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "webhook_secret_version",
                schema: "identity",
                table: "app_tokens",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "identity_challenges",
                schema: "parties",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    party_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    salt = table.Column<byte[]>(type: "bytea", maxLength: 16, nullable: false),
                    code_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    verified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity_challenges", x => x.id);
                    table.ForeignKey(
                        name: "fk_identity_challenges_parties_party_id",
                        column: x => x.party_id,
                        principalSchema: "parties",
                        principalTable: "parties",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_orders_source_connection_id",
                schema: "sales",
                table: "orders",
                column: "source_connection_id",
                filter: "source_connection_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_identity_challenges_app_id_created_at",
                schema: "parties",
                table: "identity_challenges",
                columns: new[] { "app_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_identity_challenges_party_id_created_at",
                schema: "parties",
                table: "identity_challenges",
                columns: new[] { "party_id", "created_at" });

            // INT-04 CA 6: o pedido passa a ser do aplicativo (ver OrdersToAppSql). O Down não reverte esse mapeamento (ADR 0053, adendo).
            migrationBuilder.Sql(OrdersToAppSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "identity_challenges",
                schema: "parties");

            migrationBuilder.DropIndex(
                name: "ix_orders_source_connection_id",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "email_set_by_app",
                schema: "parties",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "phone_set_by_app",
                schema: "parties",
                table: "parties");

            migrationBuilder.DropColumn(
                name: "secret_version",
                schema: "shared",
                table: "outbound_webhook_subscriptions");

            migrationBuilder.DropColumn(
                name: "source_connection_id",
                schema: "sales",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "webhook_secret_version",
                schema: "identity",
                table: "app_tokens");
        }
    }
}
