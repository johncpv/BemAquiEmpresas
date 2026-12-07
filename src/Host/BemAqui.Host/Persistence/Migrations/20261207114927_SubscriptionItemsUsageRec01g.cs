using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionItemsUsageRec01g : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "merged_into_id",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "subscription_invoice_lines",
                schema: "finance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_invoice_lines", x => x.id);
                    table.CheckConstraint("ck_subscription_invoice_lines_amount", "amount >= 0");
                    table.CheckConstraint("ck_subscription_invoice_lines_quantity", "quantity >= 0");
                    table.ForeignKey(
                        name: "fk_subscription_invoice_lines_subscription_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalSchema: "finance",
                        principalTable: "subscription_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subscription_items",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_items", x => x.id);
                    table.CheckConstraint("ck_subscription_items_quantity", "quantity >= 0");
                    table.CheckConstraint("ck_subscription_items_unit_price", "unit_price >= 0");
                    table.ForeignKey(
                        name: "fk_subscription_items_contract_subscriptions_subscription_id",
                        column: x => x.subscription_id,
                        principalSchema: "commercial",
                        principalTable: "contract_subscriptions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subscription_usages",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    competence = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    app_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reported_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    previous_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    variation_pct = table.Column<decimal>(type: "numeric(9,2)", precision: 9, scale: 2, nullable: true),
                    confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_usages", x => x.id);
                    table.CheckConstraint("ck_subscription_usages_competence", "EXTRACT(DAY FROM competence) = 1");
                    table.ForeignKey(
                        name: "fk_subscription_usages_contract_subscriptions_subscription_id",
                        column: x => x.subscription_id,
                        principalSchema: "commercial",
                        principalTable: "contract_subscriptions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subscription_usages_contracts_contract_id",
                        column: x => x.contract_id,
                        principalSchema: "commercial",
                        principalTable: "contracts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "subscription_usage_lines",
                schema: "commercial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    usage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subscription_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_subscription_usage_lines", x => x.id);
                    table.CheckConstraint("ck_subscription_usage_lines_quantity", "quantity >= 0");
                    table.ForeignKey(
                        name: "fk_subscription_usage_lines_subscription_items_subscription_it",
                        column: x => x.subscription_item_id,
                        principalSchema: "commercial",
                        principalTable: "subscription_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_subscription_usage_lines_subscription_usages_usage_id",
                        column: x => x.usage_id,
                        principalSchema: "commercial",
                        principalTable: "subscription_usages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // REC-01g (dados, sem apagar nada): (1) as linhas antigas da INT-07b (uma por item) juntam-se na mais antiga do mesmo código e contrato: as
            // demais ficam Ended com merged_into_id (nunca cobraram: a INT-07b não cobrava assinatura de aplicativo); (2) um item por linha: quantidade 1 e
            // preço = mensalidade na do orçamento e na migrada (a cobrança delas não muda), preço e quantidade guardados na do aplicativo; (3) a principal
            // juntada fica com a soma e os nomes dos itens; (4) sem retroativo: a assinatura de aplicativo já gravada cobra a partir do mês seguinte.
            // Precisa vir antes do índice único por (contrato, código).
            migrationBuilder.Sql("""
                WITH g AS (
                    SELECT id, first_value(id) OVER (PARTITION BY contract_id, external_id ORDER BY created_at, id) AS primary_id
                    FROM commercial.contract_subscriptions
                    WHERE external_id IS NOT NULL)
                UPDATE commercial.contract_subscriptions s
                SET merged_into_id = g.primary_id, status = 'Ended'
                FROM g
                WHERE s.id = g.id AND g.id <> g.primary_id;

                INSERT INTO commercial.subscription_items (id, subscription_id, item_id, description, unit_price, quantity, position, created_at)
                SELECT gen_random_uuid(), COALESCE(s.merged_into_id, s.id), s.item_id, left(s.plan_name, 300),
                       COALESCE(s.external_unit_price, s.monthly_amount), COALESCE(s.external_quantity, 1),
                       row_number() OVER (PARTITION BY COALESCE(s.merged_into_id, s.id) ORDER BY s.created_at, s.id), s.created_at
                FROM commercial.contract_subscriptions s;

                UPDATE commercial.contract_subscriptions p
                SET monthly_amount = t.total, plan_name = left(t.names, 300)
                FROM (SELECT subscription_id, SUM(round(unit_price * quantity, 2)) AS total, string_agg(description, ' + ' ORDER BY position) AS names, COUNT(*) AS n
                      FROM commercial.subscription_items
                      GROUP BY subscription_id) t
                WHERE p.id = t.subscription_id AND t.n > 1;

                UPDATE commercial.contract_subscriptions
                SET billing_start_competence = GREATEST(
                    COALESCE(billing_start_competence, DATE '0001-01-01'),
                    (date_trunc('month', now() AT TIME ZONE 'America/Sao_Paulo') + INTERVAL '1 month')::date)
                WHERE external_id IS NOT NULL AND merged_into_id IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_contract_subscriptions_merged_into_id",
                schema: "commercial",
                table: "contract_subscriptions",
                column: "merged_into_id");

            migrationBuilder.CreateIndex(
                name: "ux_contract_subscriptions_contract_external",
                schema: "commercial",
                table: "contract_subscriptions",
                columns: new[] { "contract_id", "external_id" },
                unique: true,
                filter: "external_id IS NOT NULL AND merged_into_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_invoice_lines_invoice_id_position",
                schema: "finance",
                table: "subscription_invoice_lines",
                columns: new[] { "invoice_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscription_items_subscription_id_position",
                schema: "commercial",
                table: "subscription_items",
                columns: new[] { "subscription_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscription_usage_lines_subscription_item_id",
                schema: "commercial",
                table: "subscription_usage_lines",
                column: "subscription_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_usage_lines_usage_id_subscription_item_id",
                schema: "commercial",
                table: "subscription_usage_lines",
                columns: new[] { "usage_id", "subscription_item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_subscription_usages_contract_id",
                schema: "commercial",
                table: "subscription_usages",
                column: "contract_id");

            migrationBuilder.CreateIndex(
                name: "ix_subscription_usages_pending",
                schema: "commercial",
                table: "subscription_usages",
                column: "status",
                filter: "status = 'PendingConfirmation'");

            migrationBuilder.CreateIndex(
                name: "ux_subscription_usages_competence",
                schema: "commercial",
                table: "subscription_usages",
                columns: new[] { "subscription_id", "competence" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_contract_subscriptions_contract_subscriptions_merged_into_id",
                schema: "commercial",
                table: "contract_subscriptions",
                column: "merged_into_id",
                principalSchema: "commercial",
                principalTable: "contract_subscriptions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A junção das linhas antigas e o piso de cobrança ficam (dados); as tabelas novas saem e as linhas juntadas continuam Ended.
            migrationBuilder.DropForeignKey(
                name: "fk_contract_subscriptions_contract_subscriptions_merged_into_id",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropTable(
                name: "subscription_invoice_lines",
                schema: "finance");

            migrationBuilder.DropTable(
                name: "subscription_usage_lines",
                schema: "commercial");

            migrationBuilder.DropTable(
                name: "subscription_items",
                schema: "commercial");

            migrationBuilder.DropTable(
                name: "subscription_usages",
                schema: "commercial");

            migrationBuilder.DropIndex(
                name: "ix_contract_subscriptions_merged_into_id",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropIndex(
                name: "ux_contract_subscriptions_contract_external",
                schema: "commercial",
                table: "contract_subscriptions");

            migrationBuilder.DropColumn(
                name: "merged_into_id",
                schema: "commercial",
                table: "contract_subscriptions");
        }
    }
}
