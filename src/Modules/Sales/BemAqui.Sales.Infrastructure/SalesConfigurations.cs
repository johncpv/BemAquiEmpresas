using System.Text.Json;
using BemAqui.Sales.Application;
using BemAqui.Sales.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Sales.Infrastructure;

/// <summary>
/// <c>sales.sales</c> (VND-01): dinheiro em <c>numeric(18,2)</c>, data de negócio em <c>date</c>; número único por canal; o <c>CHECK</c> da
/// validação por canal (CA 6) também no banco: venda do PDV tem caixa e sessão; online e OS, nenhum dos dois.
/// </summary>
internal sealed class SaleConfiguration : IEntityTypeConfiguration<Sale>
{
    public void Configure(EntityTypeBuilder<Sale> b)
    {
        b.ToTable("sales", SalesSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_sales_pos_register", "channel <> 'Pos' OR (register_id IS NOT NULL AND cash_session_id IS NOT NULL)");
            t.HasCheckConstraint("ck_sales_no_register_channels", "channel NOT IN ('Online', 'ServiceOrder') OR (register_id IS NULL AND cash_session_id IS NULL)");
            t.HasCheckConstraint("ck_sales_totals", "subtotal >= 0 AND discount_total >= 0 AND service_fee >= 0 AND total >= 0 AND shipping_amount >= 0");
        });
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Number).HasMaxLength(40);
        b.Property(e => e.Channel).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(20); // PDV-06: PartiallyReturned (17)
        b.Property(e => e.StockStatus).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.FiscalStatus).HasMaxLength(32);
        b.Property(e => e.SourceType).HasMaxLength(40);
        b.Property(e => e.CancelReason).HasMaxLength(200);
        foreach (var money in new[] { nameof(Sale.Subtotal), nameof(Sale.DiscountTotal), nameof(Sale.ServiceFee), nameof(Sale.Total), nameof(Sale.PaymentDifference), nameof(Sale.ShippingAmount) })
        {
            b.Property(money).HasPrecision(18, 2);
        }

        b.HasIndex(e => new { e.Channel, e.Number }).IsUnique().HasDatabaseName(SaleService.NumberIndex);
        // Recebível por dia e canal (CA 11) e receita por dia (CA 12).
        b.HasIndex(e => new { e.BusinessDate, e.Channel }).HasFilter("status = 'Completed'").HasDatabaseName("ix_sales_completed_day_channel");
        b.HasIndex(e => e.CashSessionId).HasFilter("cash_session_id IS NOT NULL");
        // PDV-07: Loja → Vendas filtra por período e loja (todas as situações).
        b.HasIndex(e => new { e.BusinessDate, e.StoreId }).HasDatabaseName("ix_sales_day_store");
        b.HasIndex(e => new { e.SourceType, e.SourceId });
    }
}

/// <summary><c>sales.sale_lines</c>: quantidade <c>numeric(18,4)</c>, preço e desconto <c>numeric(18,2)</c>, custo da baixa <c>numeric(18,6)</c>.</summary>
internal sealed class SaleLineConfiguration : IEntityTypeConfiguration<SaleLine>
{
    private static readonly JsonSerializerOptions KitJson = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<SaleLine> b)
    {
        b.ToTable("sale_lines", SalesSchema.Name, t => t.HasCheckConstraint("ck_sale_lines_quantity", "quantity > 0"));
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Description).HasMaxLength(200);
        b.Property(e => e.UnitCode).HasMaxLength(10);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitPrice).HasPrecision(18, 2);
        b.Property(e => e.Discount).HasPrecision(18, 2);
        // CAT-09: composição do kit usada na baixa (jsonb), para a devolução e a nota; nula fora de kit.
        b.Property(e => e.KitComponents).HasColumnType("jsonb").HasConversion(
            v => v == null ? null : JsonSerializer.Serialize(v, KitJson),
            s => s == null ? null : JsonSerializer.Deserialize<List<SaleLineKitComponent>>(s, KitJson),
            new ValueComparer<List<SaleLineKitComponent>?>(
                (x, y) => x == null ? y == null : y != null && x.SequenceEqual(y),
                v => v == null ? 0 : v.Aggregate(0, (h, c) => HashCode.Combine(h, c.GetHashCode())),
                v => v == null ? null : v.ToList()));
        b.Property(e => e.Total).HasPrecision(18, 2);
        b.Property(e => e.UnitCost).HasPrecision(18, 6);
        b.Property(e => e.Note).HasMaxLength(200);
        b.Property(e => e.Seat).HasMaxLength(20);
        // PDV-04: preço da tabela quando o praticado mudou, e os motivos do desconto e da troca de preço.
        b.Property(e => e.ListUnitPrice).HasPrecision(18, 2);
        b.Property(e => e.DiscountReason).HasMaxLength(SaleLine.MaxReasonLength);
        b.Property(e => e.PriceReason).HasMaxLength(SaleLine.MaxReasonLength);
        b.Ignore(e => e.Gross);
        b.HasOne<Sale>().WithMany().HasForeignKey(e => e.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.SaleId, e.LineNumber }).IsUnique();
        b.HasIndex(e => e.ProductId);
        b.HasIndex(e => e.ParentProductId); // uso do produto pai da grade (IProductUsageProvider)
    }
}

internal sealed class SalePartConfiguration : IEntityTypeConfiguration<SalePart>
{
    public void Configure(EntityTypeBuilder<SalePart> b)
    {
        b.ToTable("sale_parts", SalesSchema.Name);
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Label).HasMaxLength(60);
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasOne<Sale>().WithMany().HasForeignKey(e => e.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.SaleId);
    }
}

/// <summary>
/// <c>sales.sale_payments</c> (tenders): sem coluna de número de cartão, validade, código de segurança ou trilha (CA 8, teste de arquitetura);
/// troco só menor que o valor entregue.
/// </summary>
internal sealed class SalePaymentConfiguration : IEntityTypeConfiguration<SalePayment>
{
    public void Configure(EntityTypeBuilder<SalePayment> b)
    {
        b.ToTable("sale_payments", SalesSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_sale_payments_amount", "amount > 0 AND change_amount >= 0 AND change_amount < amount");
            t.HasCheckConstraint("ck_sale_payments_installments", "installments BETWEEN 1 AND 24");
        });
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.ChangeAmount).HasPrecision(18, 2);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Integration).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Provider).HasMaxLength(60);
        b.Property(e => e.CardBrand).HasMaxLength(30);
        b.Property(e => e.Nsu).HasMaxLength(60);
        b.Property(e => e.AuthorizationCode).HasMaxLength(60);
        b.Property(e => e.Txid).HasMaxLength(60);
        b.Property(e => e.EndToEndId).HasMaxLength(60);
        b.Ignore(e => e.NetAmount);
        b.HasOne<Sale>().WithMany().HasForeignKey(e => e.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SalePart>().WithMany().HasForeignKey(e => e.SalePartId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.SaleId);
        b.HasIndex(e => e.PaymentMethodId);
    }
}

/// <summary><c>sales.stock_postings</c>: uma baixa por venda e item no canal sem caixa, com o movimento do estoque e o custo.</summary>
internal sealed class SaleStockPostingConfiguration : IEntityTypeConfiguration<SaleStockPosting>
{
    public void Configure(EntityTypeBuilder<SaleStockPosting> b)
    {
        b.ToTable("stock_postings", SalesSchema.Name);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.ShortfallQuantity).HasPrecision(18, 4);
        b.Property(e => e.UnitCost).HasPrecision(18, 6);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Note).HasMaxLength(200);
        b.HasOne<Sale>().WithMany().HasForeignKey(e => e.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.SaleId, e.ItemId }).IsUnique().HasDatabaseName("ux_stock_postings_sale_item");
        b.HasIndex(e => e.StockMovementId);
    }
}

/// <summary><c>sales.sale_customer_documents</c> (OFF-02 CA 17): uma linha por venda (o id da venda do aparelho); busca pelo índice cego.</summary>
internal sealed class SaleCustomerDocumentConfiguration : IEntityTypeConfiguration<SaleCustomerDocument>
{
    public void Configure(EntityTypeBuilder<SaleCustomerDocument> b)
    {
        b.ToTable("sale_customer_documents", SalesSchema.Name, t => t.HasCheckConstraint("ck_sale_customer_documents_kind", "kind IN ('cpf', 'cnpj')"));
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Kind).HasMaxLength(4);
        b.Property(e => e.BlindIndex).HasMaxLength(64);
        b.HasIndex(e => e.SaleId).IsUnique();
        // Sem chave estrangeira: o documento chega no mesmo lote da venda e fica guardado mesmo com a venda em quarentena (OFF-02).
        b.HasIndex(e => e.BlindIndex);
    }
}

/// <summary>
/// <c>sales.sale_returns</c> (PDV-06): número único (<c>DEV-2026-0001</c>), total positivo em <c>numeric(18,2)</c>, NSU só no estorno de cartão e a
/// venda original por chave estrangeira (a venda nunca é apagada).
/// </summary>
internal sealed class SaleReturnConfiguration : IEntityTypeConfiguration<SaleReturn>
{
    public void Configure(EntityTypeBuilder<SaleReturn> b)
    {
        b.ToTable("sale_returns", SalesSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_sale_returns_total", "total > 0 OR (origin = 'Order' AND total >= 0)");
            t.HasCheckConstraint("ck_sale_returns_card", "refund_kind <> 'CardReversal' OR (card_payment_id IS NOT NULL AND card_nsu IS NOT NULL)");
        });
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Number).HasMaxLength(30);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.RefundKind).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Total).HasPrecision(18, 2);
        b.Property(e => e.CardNsu).HasMaxLength(SaleReturn.MaxNsuLength);
        b.Property(e => e.Note).HasMaxLength(SaleReturn.MaxNoteLength);
        b.Ignore(e => e.NeedsSupervisor);
        // MKT-00k2: a origem (caixa ou fora do caixa) com o padrão do caixa para as linhas de antes; o pedido, o local e o efeito só fora do caixa.
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.EffectSummary).HasMaxLength(SaleReturn.MaxEffectLength);
        b.HasOne<Sale>().WithMany().HasForeignKey(e => e.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.Number).IsUnique();
        b.HasIndex(e => e.SaleId);
        // MKT-00k2 CA 5: uma devolução fora do caixa em registro por venda de cada vez (a segunda pede para continuar a que existe).
        b.HasIndex(e => e.SaleId, "ux_sale_returns_open_order_return").HasDatabaseName("ux_sale_returns_open_order_return").IsUnique().HasFilter("status = 'Requested' AND origin = 'Order'");
        b.HasIndex(e => e.SalesOrderId).HasFilter("sales_order_id IS NOT NULL");
        b.HasIndex(e => e.CardPaymentId).HasFilter("card_payment_id IS NOT NULL");
        b.HasIndex(e => new { e.BusinessDate, e.StoreId }).HasFilter("status = 'Completed'");
    }
}

/// <summary><c>sales.sale_return_lines</c>: quantidade <c>numeric(18,4)</c> maior que zero, valor <c>numeric(18,2)</c>, destino e motivo.</summary>
internal sealed class SaleReturnLineConfiguration : IEntityTypeConfiguration<SaleReturnLine>
{
    private static readonly JsonSerializerOptions OutcomeJson = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<SaleReturnLine> b)
    {
        b.ToTable("sale_return_lines", SalesSchema.Name, t => t.HasCheckConstraint("ck_sale_return_lines_quantity", "quantity > 0 AND amount >= 0"));
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Description).HasMaxLength(200);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Destination).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Reason).HasMaxLength(SaleReturnLine.MaxReasonLength);
        b.Property(e => e.StockNote).HasMaxLength(200);
        // MKT-00k2: o motivo de "Não volta" (lista fixa) e, no kit, o destino por componente (jsonb, nunca filtrado no banco).
        b.Property(e => e.LossReason).HasMaxLength(16);
        b.Property(e => e.RestockedCost).HasPrecision(18, 2);
        b.Property(e => e.ComponentOutcomes).HasColumnType("jsonb").HasConversion(
            v => v == null ? null : JsonSerializer.Serialize(v, OutcomeJson),
            s => s == null ? null : JsonSerializer.Deserialize<List<ReturnComponentOutcome>>(s, OutcomeJson),
            new ValueComparer<List<ReturnComponentOutcome>?>(
                (x, y) => x == null ? y == null : y != null && x.SequenceEqual(y),
                v => v == null ? 0 : v.Aggregate(0, (h, c) => HashCode.Combine(h, c.GetHashCode())),
                v => v == null ? null : v.ToList()));
        b.HasOne<SaleReturn>().WithMany().HasForeignKey(e => e.ReturnId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SaleLine>().WithMany().HasForeignKey(e => e.SaleLineId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ReturnId);
        b.HasIndex(e => e.SaleLineId);
    }
}

/// <summary><c>sales.store_credits</c> (PDV-06 CA 7): o hash do código é único; saldo entre zero e o valor emitido (CHECK).</summary>
internal sealed class StoreCreditConfiguration : IEntityTypeConfiguration<StoreCredit>
{
    public void Configure(EntityTypeBuilder<StoreCredit> b)
    {
        b.ToTable("store_credits", SalesSchema.Name, t => t.HasCheckConstraint("ck_store_credits_balance", "amount > 0 AND balance >= 0 AND balance <= amount"));
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.CodeHash).HasMaxLength(64);
        b.Property(e => e.CodeLast4).HasMaxLength(4);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Balance).HasPrecision(18, 2);
        b.HasIndex(e => e.CodeHash).IsUnique();
        b.HasIndex(e => e.OriginReturnId).IsUnique();
    }
}

/// <summary><c>sales.store_credit_movements</c>: um uso por pagamento do caixa (índice único no pagamento).</summary>
internal sealed class StoreCreditMovementConfiguration : IEntityTypeConfiguration<StoreCreditMovement>
{
    public void Configure(EntityTypeBuilder<StoreCreditMovement> b)
    {
        b.ToTable("store_credit_movements", SalesSchema.Name, t => t.HasCheckConstraint("ck_store_credit_movements_amount", "amount > 0"));
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.ReversalReason).HasMaxLength(200);
        b.HasOne<StoreCredit>().WithMany().HasForeignKey(e => e.StoreCreditId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.TenderId).IsUnique();
        b.HasIndex(e => e.SaleId);
    }
}

/// <summary><c>sales.blind_index_keys</c>: a chave do índice cego do tenant, cifrada.</summary>
internal sealed class BlindIndexKeyConfiguration : IEntityTypeConfiguration<BlindIndexKey>
{
    public void Configure(EntityTypeBuilder<BlindIndexKey> b)
    {
        b.ToTable("blind_index_keys", SalesSchema.Name);
        b.Property(e => e.Id).ValueGeneratedNever();
    }
}
