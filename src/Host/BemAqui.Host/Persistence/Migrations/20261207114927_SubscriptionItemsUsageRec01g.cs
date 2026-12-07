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

            // Revisão A1: opt-in da cobrança pelo ERP da assinatura do aplicativo; todas as já gravadas nascem falsas (nenhuma passa a cobrar sozinha).
            migrationBuilder.AddColumn<bool>(
                name: "billing_by_erp",
                schema: "commercial",
                table: "contract_subscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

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

            // REC-01g (dados, sem apagar nada): (1) as linhas antigas da INT-07b (uma por item) juntam-se numa principal por código e contrato: a ativa ou
            // agendada mais antiga (sem nenhuma, a mais antiga); as demais ganham merged_into_id e ficam Ended (nunca cobraram: a INT-07b não cobrava
            // assinatura de aplicativo). Revisão M3: só as linhas com a mesma situação da principal entram na soma e nos itens dela; a de situação diferente
            // fica só como histórico, com o próprio item; (2) um item por linha: quantidade 1 e preço = mensalidade na do orçamento e na migrada (a cobrança
            // delas não muda), preço e quantidade guardados na do aplicativo; (3) a principal juntada fica com a soma e os nomes dos itens; (4) sem
            // retroativo: a assinatura de aplicativo já gravada cobra a partir do mês seguinte, e só se alguém ligar a cobrança pelo ERP (billing_by_erp).
            // Precisa vir antes do índice único por (contrato, código). Estes UPDATE/INSERT não passam pelo interceptor de auditoria (ver o PR).
            migrationBuilder.Sql(DataSql("commercial"));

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

        /// <summary>
        /// Dados da REC-01g no esquema informado (o Up usa <c>commercial</c>; o teste da revisão M3 roda o mesmo SQL num esquema de cópia): junção das linhas
        /// antigas da INT-07b, um item por assinatura, soma da principal e piso de cobrança da assinatura do aplicativo.
        /// </summary>
        public static string DataSql(string schema) => $"""
                CREATE TEMP TABLE rec01g_merge AS
                SELECT s.id, g.primary_id, (s.status = p.status) AS same_status
                FROM {schema}.contract_subscriptions s
                JOIN (SELECT id, first_value(id) OVER (
                          PARTITION BY contract_id, external_id
                          ORDER BY (status IN ('Active', 'Scheduled')) DESC, created_at, id) AS primary_id
                      FROM {schema}.contract_subscriptions
                      WHERE external_id IS NOT NULL) g ON g.id = s.id
                JOIN {schema}.contract_subscriptions p ON p.id = g.primary_id
                WHERE s.id <> g.primary_id;

                UPDATE {schema}.contract_subscriptions s
                SET merged_into_id = m.primary_id,
                    status = CASE WHEN m.same_status OR s.status IN ('Active', 'Scheduled', 'Suspended') THEN 'Ended' ELSE s.status END
                FROM rec01g_merge m
                WHERE s.id = m.id;

                INSERT INTO {schema}.subscription_items (id, subscription_id, item_id, description, unit_price, quantity, position, created_at)
                SELECT gen_random_uuid(), t.target_id, t.item_id, left(t.plan_name, 300), t.unit_price, t.quantity,
                       row_number() OVER (PARTITION BY t.target_id ORDER BY t.created_at, t.id), t.created_at
                FROM (SELECT s.id, s.item_id, s.plan_name, s.created_at,
                             COALESCE(s.external_unit_price, s.monthly_amount) AS unit_price, COALESCE(s.external_quantity, 1) AS quantity,
                             CASE WHEN m.same_status THEN m.primary_id ELSE s.id END AS target_id
                      FROM {schema}.contract_subscriptions s
                      LEFT JOIN rec01g_merge m ON m.id = s.id) t;

                UPDATE {schema}.contract_subscriptions p
                SET monthly_amount = t.total, plan_name = left(t.names, 300)
                FROM (SELECT subscription_id, SUM(round(unit_price * quantity, 2)) AS total, string_agg(description, ' + ' ORDER BY position) AS names, COUNT(*) AS n
                      FROM {schema}.subscription_items
                      GROUP BY subscription_id) t
                WHERE p.id = t.subscription_id AND t.n > 1;

                UPDATE {schema}.contract_subscriptions
                SET billing_start_competence = GREATEST(
                    COALESCE(billing_start_competence, DATE '0001-01-01'),
                    (date_trunc('month', now() AT TIME ZONE 'America/Sao_Paulo') + INTERVAL '1 month')::date)
                WHERE external_id IS NOT NULL AND merged_into_id IS NULL;

                DROP TABLE rec01g_merge;
            """;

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
