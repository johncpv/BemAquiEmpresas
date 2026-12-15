using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BemAqui.Host.Persistence.Migrations
{
    /// <summary>
    /// CFG-05b Parte B (ADR 0061 §1): OS do conjunto. Colunas e índices são aditivos; a única mudança não aditiva é a troca do CHECK da OS de
    /// fabricação (item de projeto OU OS de origem, exatamente um). Antes da troca, a conferência: nenhuma OS de fabricação pode estar sem item de
    /// projeto; se houver, a migration para com a mensagem e nada muda. O Down só volta se não existir OS de conjunto.
    /// </summary>
    public partial class ComponentOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Conferência antes da troca do CHECK (ADR 0061 §1): toda OS de fabricação existente tem item de projeto.
            migrationBuilder.Sql("""
                DO $$
                DECLARE orphans bigint;
                BEGIN
                    SELECT count(*) INTO orphans FROM production.production_orders WHERE type = 'Fabrication' AND project_item_id IS NULL;
                    IF orphans > 0 THEN
                        RAISE EXCEPTION 'ComponentOrders: % OS de fabricação sem item de projeto. Corrija antes de aplicar (ADR 0061).', orphans;
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_production_orders_fabrication",
                schema: "production",
                table: "production_orders");

            migrationBuilder.AddColumn<short>(
                name: "component_seq",
                schema: "production",
                table: "production_orders",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "parent_bom_line_id",
                schema: "production",
                table: "production_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "parent_order_id",
                schema: "production",
                table: "production_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_parent",
                schema: "production",
                table: "production_orders",
                column: "parent_order_id",
                filter: "parent_order_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_production_orders_component",
                schema: "production",
                table: "production_orders",
                columns: new[] { "parent_order_id", "product_id", "component_seq" },
                unique: true,
                filter: "parent_order_id IS NOT NULL AND status <> 'Cancelled'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_production_orders_component",
                schema: "production",
                table: "production_orders",
                sql: "parent_order_id IS NULL OR (type = 'Fabrication' AND parent_order_id <> id AND parent_bom_line_id IS NOT NULL AND component_seq >= 1)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_production_orders_fabrication",
                schema: "production",
                table: "production_orders",
                sql: "type <> 'Fabrication' OR (installer_id IS NULL AND contract_value IS NULL AND (project_item_id IS NULL) <> (parent_order_id IS NULL) AND quantity IS NOT NULL AND quantity > 0)");

            migrationBuilder.AddForeignKey(
                name: "fk_production_orders_parent",
                schema: "production",
                table: "production_orders",
                column: "parent_order_id",
                principalSchema: "production",
                principalTable: "production_orders",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Voltar apagaria a ligação das OS dos conjuntos e o CHECK antigo as recusaria: só volta sem nenhuma.
            migrationBuilder.Sql("""
                DO $$
                DECLARE components bigint;
                BEGIN
                    SELECT count(*) INTO components FROM production.production_orders WHERE parent_order_id IS NOT NULL;
                    IF components > 0 THEN
                        RAISE EXCEPTION 'ComponentOrders (Down): existem % OS de conjunto. Cancele e remova antes de voltar (ADR 0061).', components;
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_production_orders_parent",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropIndex(
                name: "ix_production_orders_parent",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropIndex(
                name: "ux_production_orders_component",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_production_orders_component",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_production_orders_fabrication",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "component_seq",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "parent_bom_line_id",
                schema: "production",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "parent_order_id",
                schema: "production",
                table: "production_orders");

            migrationBuilder.AddCheckConstraint(
                name: "ck_production_orders_fabrication",
                schema: "production",
                table: "production_orders",
                sql: "type <> 'Fabrication' OR (installer_id IS NULL AND contract_value IS NULL AND project_item_id IS NOT NULL AND quantity IS NOT NULL AND quantity > 0)");
        }
    }
}
