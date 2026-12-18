using BemAqui.Fiscal.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Fiscal.Infrastructure;

internal static class FiscalSchema
{
    public const string Name = "fiscal";
}

/// <summary>Integração com o EmissorFiscal (FIS-01): uma linha por tenant (<c>slot</c> único); chave cifrada, nunca em claro.</summary>
internal sealed class FiscalIntegrationSettingsConfiguration : IEntityTypeConfiguration<FiscalIntegrationSettings>
{
    public void Configure(EntityTypeBuilder<FiscalIntegrationSettings> b)
    {
        b.ToTable("integration_settings", FiscalSchema.Name, t => t.HasCheckConstraint("ck_integration_settings_slot", "slot = 1"));
        b.HasIndex(e => e.Slot).IsUnique().HasDatabaseName("ux_integration_settings_slot");
        b.Property(e => e.BaseUrl).HasMaxLength(FiscalIntegrationSettings.BaseUrlMaxLength);
        b.Property(e => e.ApiKeyCipher).HasMaxLength(4000);
        b.Property(e => e.IssuerDocument).HasMaxLength(14);
        b.Property(e => e.IssuerName).HasMaxLength(200);
        b.Property(e => e.Environment).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Scopes).HasMaxLength(500);
        b.Property(e => e.LastTestResult).HasMaxLength(40);
        b.Property(e => e.LastTestMessage).HasMaxLength(FiscalIntegrationSettings.MessageMaxLength);
        b.Ignore(e => e.ScopeList);
    }
}

/// <summary>
/// NF-e de saída (FIS-01, enxuta; a FIS-03a acrescenta itens, destinatário e vínculos). Chave de acesso única quando existe; o
/// documento do Emissor também. Índice da conferência de pendentes por situação e início.
/// </summary>
internal sealed class OutgoingInvoiceConfiguration : IEntityTypeConfiguration<OutgoingInvoice>
{
    public void Configure(EntityTypeBuilder<OutgoingInvoice> b)
    {
        b.ToTable("outgoing_invoices", FiscalSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_outgoing_invoices_attempt", "attempt >= 1");
            t.HasCheckConstraint("ck_outgoing_invoices_payload_hash", "payload_hash IS NULL OR length(payload_hash) = 64");
        });
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.PayloadHash).HasMaxLength(64);
        b.Property(e => e.TotalAmount).HasPrecision(18, 2);
        b.Property(e => e.AccessKey).HasMaxLength(44);
        b.Property(e => e.Protocol).HasMaxLength(30);
        b.Property(e => e.RejectionReason).HasMaxLength(OutgoingInvoice.ReasonMaxLength);
        b.Property(e => e.SuggestedAction).HasMaxLength(OutgoingInvoice.ReasonMaxLength);
        b.Property(e => e.XmlSha256).HasMaxLength(64);
        b.HasIndex(e => e.AccessKey).IsUnique().HasFilter("access_key IS NOT NULL").HasDatabaseName("ux_outgoing_invoices_access_key");
        b.HasIndex(e => e.EmitterDocumentId).IsUnique().HasFilter("emitter_document_id IS NOT NULL").HasDatabaseName("ux_outgoing_invoices_emitter_document_id");
        b.HasIndex(e => new { e.Status, e.ProcessingSince }).HasDatabaseName("ix_outgoing_invoices_status_processing_since");
        b.Ignore(e => e.IdempotencyKey);
        b.Ignore(e => e.IsPending);
        b.Ignore(e => e.IsFinal);
        b.Ignore(e => e.IsEditableDraft);
        b.Ignore(e => e.IsActive);
        b.Ignore(e => e.IsSale);

        // FIS-03a: vínculos (só ids, ADR 0006), destinatário copiado, transporte, totais em jsonb e o descarte do rascunho.
        b.Property(e => e.Type).HasConversion<string>().HasMaxLength(8).HasDefaultValue(BemAqui.Fiscal.Contracts.InvoiceType.NFe);
        b.Property(e => e.Operation).HasConversion<string>().HasMaxLength(24).HasDefaultValue(TaxOperation.OwnProductionSale);
        b.Property(e => e.Environment).HasConversion<string>().HasMaxLength(16).HasDefaultValue(FiscalEnvironment.Homologation);
        b.Property(e => e.NatureOfOperation).HasMaxLength(TaxRule.NatureMaxLength);
        b.Property(e => e.ShipmentNumber).HasMaxLength(20);
        b.Property(e => e.RecipientName).HasMaxLength(200);
        b.Property(e => e.RecipientDocument).HasMaxLength(14);
        b.Property(e => e.RecipientType).HasConversion<string>().HasMaxLength(16).HasDefaultValue(RecipientType.Contributor);
        b.Property(e => e.RecipientStateRegistration).HasMaxLength(20);
        b.Property(e => e.RecipientEmail).HasMaxLength(OutgoingInvoice.EmailMaxLength);
        b.Property(e => e.RecipientPhone).HasMaxLength(20);
        b.Property(e => e.RecipientStreet).HasMaxLength(200);
        b.Property(e => e.RecipientNumber).HasMaxLength(60);
        b.Property(e => e.RecipientComplement).HasMaxLength(200);
        b.Property(e => e.RecipientDistrict).HasMaxLength(200);
        b.Property(e => e.RecipientPostalCode).HasMaxLength(8);
        b.Property(e => e.RecipientCityName).HasMaxLength(200);
        b.Property(e => e.RecipientCityCode).HasMaxLength(7);
        b.Property(e => e.RecipientState).HasMaxLength(2);
        b.Property(e => e.GrossWeight).HasPrecision(18, 4);
        b.Property(e => e.VolumeSpecies).HasMaxLength(60);
        b.Property(e => e.Freight).HasPrecision(18, 2);
        b.Property(e => e.OtherExpenses).HasPrecision(18, 2);
        b.Property(e => e.AdditionalInformation).HasMaxLength(20000);
        b.Property(e => e.CostTaxAmount).HasPrecision(18, 2);
        b.Property(e => e.TaxAmount).HasPrecision(18, 2);
        b.Property(e => e.CalculationError).HasMaxLength(OutgoingInvoice.ReasonMaxLength);
        b.Property(e => e.SendToCustomer).HasDefaultValue(true);
        b.Property(e => e.EmailCc).HasMaxLength(OutgoingInvoice.EmailMaxLength);
        b.Property(e => e.Totals).HasColumnType("jsonb").HasConversion(
            v => System.Text.Json.JsonSerializer.Serialize(v, Json),
            s => System.Text.Json.JsonSerializer.Deserialize<InvoiceTotals>(s, Json) ?? InvoiceTotals.Empty,
            new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<InvoiceTotals>(
                (x, y) => System.Text.Json.JsonSerializer.Serialize(x, Json) == System.Text.Json.JsonSerializer.Serialize(y, Json),
                v => System.Text.Json.JsonSerializer.Serialize(v, Json).GetHashCode(StringComparison.Ordinal),
                v => System.Text.Json.JsonSerializer.Deserialize<InvoiceTotals>(System.Text.Json.JsonSerializer.Serialize(v, Json), Json)!))
            .HasDefaultValueSql("'{\"products\":0,\"discount\":0,\"freight\":0,\"otherExpenses\":0,\"taxes\":[],\"invoiceTotal\":0,\"costTax\":0}'::jsonb");
        b.HasIndex(e => e.ProjectId).HasDatabaseName("ix_outgoing_invoices_project_id");
        b.HasIndex(e => e.PartyId).HasDatabaseName("ix_outgoing_invoices_party_id");
        b.HasIndex(e => new { e.Status, e.IssuedOn }).HasDatabaseName("ix_outgoing_invoices_status_issued_on");
        b.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_outgoing_invoices_created_at");
        // FIS-03b: cancelamento (motivo, protocolo do evento, data) e o envio em andamento.
        b.Property(e => e.CancellationReason).HasMaxLength(FiscalEventRules.JustificationMax);
        b.Property(e => e.CancellationProtocol).HasMaxLength(30);
        b.HasIndex(e => e.CancellationSentAt).HasFilter("cancellation_sent_at IS NOT NULL").HasDatabaseName("ix_outgoing_invoices_cancellation_sent_at");
        // CA 19: uma nota ativa por romaneio (rascunho, processando, contingência ou autorizada, sem descarte).
        b.HasIndex(e => e.ShipmentId, "ux_outgoing_invoices_active_shipment").IsUnique()
            .HasFilter("shipment_id IS NOT NULL AND discarded_at IS NULL AND status NOT IN ('Cancelled', 'Rejected', 'Denied')")
            .HasDatabaseName("ux_outgoing_invoices_active_shipment");
        // VND-02b-2: nota da venda (pedido de venda): uma nota ativa por venda; a lista do pedido pelo id do pedido.
        b.Property(e => e.SalesOrderNumber).HasMaxLength(40);
        b.Property(e => e.IntermediaryCnpj).HasMaxLength(14);
        b.Property(e => e.IntermediarySellerId).HasMaxLength(OutgoingInvoice.IntermediarySellerIdMax);
        b.HasIndex(e => e.SaleId, "ux_outgoing_invoices_active_sale").IsUnique()
            .HasFilter("sale_id IS NOT NULL AND discarded_at IS NULL AND status NOT IN ('Cancelled', 'Rejected', 'Denied')")
            .HasDatabaseName("ux_outgoing_invoices_active_sale");
        b.HasIndex(e => e.SalesOrderId).HasFilter("sales_order_id IS NOT NULL").HasDatabaseName("ix_outgoing_invoices_sales_order_id");

        // FIS-06: NFS-e da instalação (serviço e cancelamento registrado em jsonb, origem, código de verificação, ISS digitado).
        b.Property(e => e.InstallationOrderNumber).HasMaxLength(20);
        b.Property(e => e.VerificationCode).HasMaxLength(OutgoingInvoice.VerificationCodeMaxLength);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(24).HasDefaultValue(InvoiceOrigin.Emitter);
        b.Property(e => e.IssTyped).HasPrecision(18, 2);
        b.Property(e => e.Service).HasColumnType("jsonb").HasConversion(
            v => v == null ? null : System.Text.Json.JsonSerializer.Serialize(v, Json),
            s => s == null ? null : System.Text.Json.JsonSerializer.Deserialize<NfseServiceInfo>(s, Json),
            new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<NfseServiceInfo?>((x, y) => Equals(x, y), v => v == null ? 0 : v.GetHashCode(), v => v));
        b.Property(e => e.PortalCancellation).HasColumnType("jsonb").HasConversion(
            v => v == null ? null : System.Text.Json.JsonSerializer.Serialize(v, Json),
            s => s == null ? null : System.Text.Json.JsonSerializer.Deserialize<PortalCancellation>(s, Json),
            new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<PortalCancellation?>((x, y) => Equals(x, y), v => v == null ? 0 : v.GetHashCode(), v => v));
        b.HasIndex(e => e.LinkedInvoiceId).HasFilter("linked_invoice_id IS NOT NULL").HasDatabaseName("ix_outgoing_invoices_linked_invoice_id");
        // CA 12: uma NFS-e ativa por OS de instalação (rascunho, processando, contingência ou autorizada, sem descarte).
        b.HasIndex(e => e.InstallationOrderId, "ux_outgoing_invoices_active_installation").IsUnique()
            .HasFilter("installation_order_id IS NOT NULL AND discarded_at IS NULL AND status NOT IN ('Cancelled', 'Rejected', 'Denied')")
            .HasDatabaseName("ux_outgoing_invoices_active_installation");
        // CA 6: o número da NFS-e não se repete no tenant (emitida ou registrada).
        b.HasIndex(e => e.Number, "ux_outgoing_invoices_nfse_number").IsUnique().HasFilter("type = 'NFSe' AND number IS NOT NULL")
            .HasDatabaseName("ux_outgoing_invoices_nfse_number");
    }

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);
}

/// <summary>Instalações aceitas à espera da NFS-e (FIS-06 CA 1): uma por OS.</summary>
internal sealed class InstallationBillingConfiguration : IEntityTypeConfiguration<InstallationBilling>
{
    public void Configure(EntityTypeBuilder<InstallationBilling> b)
    {
        b.ToTable("installation_billings", FiscalSchema.Name);
        b.HasIndex(e => e.InstallationOrderId).IsUnique().HasDatabaseName("ux_installation_billings_order");
        b.HasIndex(e => e.ProjectId).HasDatabaseName("ix_installation_billings_project_id");
    }
}

/// <summary>Itens da NF-e de saída (FIS-03a): tributos do cálculo em jsonb, séries em <c>uuid[]</c>/<c>text[]</c>; sequência única na nota.</summary>
internal sealed class OutgoingInvoiceItemConfiguration : IEntityTypeConfiguration<OutgoingInvoiceItem>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<OutgoingInvoiceItem> b)
    {
        b.ToTable("outgoing_invoice_items", FiscalSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_outgoing_invoice_items_quantity", "quantity >= 0");
            t.HasCheckConstraint("ck_outgoing_invoice_items_values", "unit_price >= 0 AND discount >= 0 AND freight >= 0 AND other_expenses >= 0");
        });
        b.HasOne<OutgoingInvoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.InvoiceId, e.Sequence }).IsUnique().HasDatabaseName("ux_outgoing_invoice_items_sequence");
        b.Property(e => e.Code).HasMaxLength(60);
        b.Property(e => e.Description).HasMaxLength(1000);
        b.Property(e => e.Ncm).HasMaxLength(8);
        b.Property(e => e.Cest).HasMaxLength(7);
        b.Property(e => e.Unit).HasMaxLength(6);
        b.Property(e => e.QuoteItemKind).HasMaxLength(16);
        b.Property(e => e.Operation).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.ShippedQuantity).HasPrecision(18, 4);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitPrice).HasPrecision(18, 6);
        b.Property(e => e.Discount).HasPrecision(18, 2);
        b.Property(e => e.Freight).HasPrecision(18, 2);
        b.Property(e => e.OtherExpenses).HasPrecision(18, 2);
        b.Property(e => e.IpiRate).HasPrecision(7, 4);
        b.Property(e => e.AdditionalInfo).HasMaxLength(4000);
        b.Property(e => e.TaxRuleName).HasMaxLength(TaxRule.NameMaxLength);
        b.Property(e => e.Cfop).HasMaxLength(4);
        b.Property(e => e.IbsCbsClassification).HasMaxLength(6);
        b.Property(e => e.IpiFramework).HasMaxLength(3);
        b.Property(e => e.GrossAmount).HasPrecision(18, 2);
        b.Property(e => e.Total).HasPrecision(18, 2);
        b.Property(e => e.CostTaxAmount).HasPrecision(18, 2);
        b.Property(e => e.Taxes).HasColumnType("jsonb").HasConversion(
            v => System.Text.Json.JsonSerializer.Serialize(v, Json),
            s => System.Text.Json.JsonSerializer.Deserialize<List<TaxLine>>(s, Json) ?? new List<TaxLine>(),
            new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<IReadOnlyList<TaxLine>>(
                (x, y) => System.Text.Json.JsonSerializer.Serialize(x, Json) == System.Text.Json.JsonSerializer.Serialize(y, Json),
                v => System.Text.Json.JsonSerializer.Serialize(v, Json).GetHashCode(StringComparison.Ordinal),
                v => System.Text.Json.JsonSerializer.Deserialize<List<TaxLine>>(System.Text.Json.JsonSerializer.Serialize(v, Json), Json)!));
    }
}

/// <summary>Parcelas do contrato referenciadas pela nota (só referência, D4).</summary>
internal sealed class OutgoingInvoiceReceivableConfiguration : IEntityTypeConfiguration<OutgoingInvoiceReceivable>
{
    public void Configure(EntityTypeBuilder<OutgoingInvoiceReceivable> b)
    {
        b.ToTable("outgoing_invoice_receivables", FiscalSchema.Name);
        b.HasOne<OutgoingInvoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.InvoiceId, e.ReceivableId }).IsUnique().HasDatabaseName("ux_outgoing_invoice_receivables");
        b.HasIndex(e => e.ReceivableId).HasDatabaseName("ix_outgoing_invoice_receivables_receivable_id");
    }
}

/// <summary>Números gastos sem nota válida (FIS-03a CA 8 e 9; a inutilização é da FIS-03b): um por série e número.</summary>
internal sealed class NumberGapConfiguration : IEntityTypeConfiguration<NumberGap>
{
    public void Configure(EntityTypeBuilder<NumberGap> b)
    {
        b.ToTable("number_gaps", FiscalSchema.Name, t => t.HasCheckConstraint("ck_number_gaps_reason", "reason IN ('Rejected', 'Denied')"));
        b.Property(e => e.Reason).HasMaxLength(16);
        b.HasIndex(e => new { e.Series, e.Number }).IsUnique().HasDatabaseName("ux_number_gaps_series_number");
        b.HasIndex(e => e.InvoiceId).HasDatabaseName("ix_number_gaps_invoice_id");
        // FIS-03b CA 10: a inutilizar ou inutilizado com o evento.
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16).HasDefaultValue(NumberGapStatus.Pending);
        b.HasIndex(e => new { e.Status, e.CreatedAt }).HasDatabaseName("ix_number_gaps_status_created_at");
        b.Ignore(e => e.ToInvalidate);
    }
}

/// <summary>
/// Eventos fiscais (FIS-03b): cancelamento, carta de correção e inutilização. Sequência única por nota e tipo (a 21ª carta e duas cartas
/// juntas param no índice); só inserido e completado, nunca apagado.
/// </summary>
internal sealed class FiscalEventConfiguration : IEntityTypeConfiguration<FiscalEvent>
{
    public void Configure(EntityTypeBuilder<FiscalEvent> b)
    {
        b.ToTable("fiscal_events", FiscalSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_fiscal_events_sequence", "sequence >= 1");
            t.HasCheckConstraint("ck_fiscal_events_target", "invoice_id IS NOT NULL OR (series IS NOT NULL AND first_number IS NOT NULL AND last_number IS NOT NULL AND first_number <= last_number)");
        });
        b.HasOne<OutgoingInvoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Text).HasMaxLength(FiscalEvent.TextMaxLength);
        b.Property(e => e.Protocol).HasMaxLength(30);
        b.Property(e => e.RejectionReason).HasMaxLength(OutgoingInvoice.ReasonMaxLength);
        b.HasIndex(e => new { e.InvoiceId, e.Type, e.Sequence }).IsUnique().HasFilter("invoice_id IS NOT NULL").HasDatabaseName("ux_fiscal_events_invoice_type_sequence");
        b.HasIndex(e => new { e.Status, e.RequestedAt }).HasDatabaseName("ix_fiscal_events_status_requested_at");
        b.Ignore(e => e.IsRegistered);
    }
}

/// <summary>Pedidos de cancelamento (FIS-03b CA 2 e 3): um pendente por nota; a expiração corre pelo índice de pendentes por prazo.</summary>
internal sealed class CancellationRequestConfiguration : IEntityTypeConfiguration<CancellationRequest>
{
    public void Configure(EntityTypeBuilder<CancellationRequest> b)
    {
        b.ToTable("cancellation_requests", FiscalSchema.Name);
        b.HasOne<OutgoingInvoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.Reason).HasMaxLength(FiscalEventRules.JustificationMax);
        b.Property(e => e.DecisionReason).HasMaxLength(FiscalEventRules.JustificationMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(e => e.InvoiceId).IsUnique().HasFilter("status = 'Pending'").HasDatabaseName("ux_cancellation_requests_pending_invoice");
        b.HasIndex(e => new { e.Status, e.ExpiresAt }).HasDatabaseName("ix_cancellation_requests_status_expires_at");
        b.Ignore(e => e.IsPending);
    }
}

/// <summary>
/// Configuração fiscal (FIS-02a): uma linha por tenant (<c>slot</c> único); alíquotas em <c>numeric(7,4)</c>, CNAEs e tributos do custo em
/// <c>text[]</c>; do certificado A1 só os metadados (D12).
/// </summary>
internal sealed class FiscalSettingsConfiguration : IEntityTypeConfiguration<FiscalSettings>
{
    public void Configure(EntityTypeBuilder<FiscalSettings> b)
    {
        b.ToTable("fiscal_settings", FiscalSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_fiscal_settings_slot", "slot = 1");
            t.HasCheckConstraint("ck_fiscal_settings_nfe_series", "nfe_series IS NULL OR nfe_series BETWEEN 1 AND 999");
            t.HasCheckConstraint("ck_fiscal_settings_cancellation_window", "cancellation_window_hours BETWEEN 1 AND 168");
        });
        b.HasIndex(e => e.Slot).IsUnique().HasDatabaseName("ux_fiscal_settings_slot");
        b.Property(e => e.Regime).HasConversion<string>().HasMaxLength(32);
        b.Property(e => e.Environment).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.MixedSale).HasConversion<string>().HasMaxLength(40);
        b.Property(e => e.NfseIssLocation).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.CnaeMain).HasMaxLength(7);
        foreach (var cfop in new[] { nameof(FiscalSettings.CfopSaleInStateContributor), nameof(FiscalSettings.CfopSaleInStateFinal), nameof(FiscalSettings.CfopSaleInterstateContributor),
                     nameof(FiscalSettings.CfopSaleInterstateFinal), nameof(FiscalSettings.CfopResaleInState), nameof(FiscalSettings.CfopResaleInterstate) })
        {
            b.Property<string>(cfop).HasMaxLength(4);
        }

        b.Property(e => e.CstIcms).HasMaxLength(3);
        b.Property(e => e.CstPisCofins).HasMaxLength(2);
        b.Property(e => e.CstIpi).HasMaxLength(2);
        foreach (var rate in new[] { nameof(FiscalSettings.IcmsInternalRate), nameof(FiscalSettings.IcmsInterstateSouthSoutheastRate), nameof(FiscalSettings.IcmsInterstateOtherRate),
                     nameof(FiscalSettings.IcmsImportedRate), nameof(FiscalSettings.PisRate), nameof(FiscalSettings.CofinsRate), nameof(FiscalSettings.NfseIssRate),
                     nameof(FiscalSettings.CbsRate), nameof(FiscalSettings.IbsRate), nameof(FiscalSettings.IbsCityRate) })
        {
            b.Property<decimal>(rate).HasPrecision(7, 4);
        }

        b.Property(e => e.NfseServiceItem).HasMaxLength(5);
        b.Property(e => e.NfseMunicipalCode).HasMaxLength(8);
        b.Property(e => e.NfseCtn).HasMaxLength(20);
        b.Property(e => e.NfseNbs).HasMaxLength(20);
        b.Property(e => e.IbsCbsCst).HasMaxLength(3);
        b.Property(e => e.IbsCbsClassification).HasMaxLength(6);
        b.Property(e => e.VolumeSpecies).HasMaxLength(60);
        b.Property(e => e.CertificateSubject).HasMaxLength(300);
        b.Property(e => e.CertificateDocument).HasMaxLength(14);
        b.Property(e => e.CertificateThumbprint).HasMaxLength(64);
    }
}

/// <summary>Conferência por chave (FIS-02a CA 5): única por <c>setting_key</c>, com o hash do valor conferido.</summary>
internal sealed class SettingConfirmationConfiguration : IEntityTypeConfiguration<SettingConfirmation>
{
    public void Configure(EntityTypeBuilder<SettingConfirmation> b)
    {
        b.ToTable("setting_confirmations", FiscalSchema.Name, t => t.HasCheckConstraint("ck_setting_confirmations_hash", "length(value_hash) = 64"));
        b.Property(e => e.SettingKey).HasMaxLength(60);
        b.Property(e => e.ValueHash).HasMaxLength(64);
        b.HasIndex(e => e.SettingKey).IsUnique().HasDatabaseName("ux_setting_confirmations_key");
    }
}

/// <summary>
/// Regras fiscais (FIS-02b): uma linha por versão (<c>rule_id</c> + <c>rule_version</c> únicos); no máximo um rascunho e uma ativa por regra
/// (índice parcial do rascunho; a ativa única pelo serviço); parâmetros de cada tributo e as condições em jsonb tipado (percentuais com até 4 casas, validados no domínio).
/// </summary>
internal sealed class TaxRuleConfiguration : IEntityTypeConfiguration<TaxRule>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<TaxRule> b)
    {
        b.ToTable("tax_rules", FiscalSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_tax_rules_version", "rule_version >= 1");
            t.HasCheckConstraint("ck_tax_rules_validity", "valid_to IS NULL OR valid_to >= valid_from");
        });
        b.Property(e => e.Operation).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Name).HasMaxLength(TaxRule.NameMaxLength);
        b.Property(e => e.NatureOfOperation).HasMaxLength(TaxRule.NatureMaxLength);
        b.Property(e => e.CfopInternal).HasMaxLength(4);
        b.Property(e => e.CfopInterstate).HasMaxLength(4);
        b.Property(e => e.ComplementaryInfo).HasMaxLength(TaxRule.InfoMaxLength);
        b.Property(e => e.SeedKey).HasMaxLength(40);
        b.Property(e => e.DeactivationReason).HasMaxLength(TaxRule.ReasonMaxLength);
        Jsonb(b.Property(e => e.Icms));
        Jsonb(b.Property(e => e.IcmsSt));
        Jsonb(b.Property(e => e.Fcp));
        Jsonb(b.Property(e => e.Ipi));
        Jsonb(b.Property(e => e.Pis));
        Jsonb(b.Property(e => e.Cofins));
        Jsonb(b.Property(e => e.Iss));
        Jsonb(b.Property(e => e.IbsCbs));
        Jsonb(b.Property(e => e.Difal));
        b.Property(e => e.Conditions).HasColumnType("jsonb").HasConversion(
            v => System.Text.Json.JsonSerializer.Serialize(v, Json),
            s => System.Text.Json.JsonSerializer.Deserialize<TaxRuleConditions>(s, Json) ?? TaxRuleConditions.Any,
            new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<TaxRuleConditions>(
                (x, y) => System.Text.Json.JsonSerializer.Serialize(x, Json) == System.Text.Json.JsonSerializer.Serialize(y, Json),
                v => System.Text.Json.JsonSerializer.Serialize(v, Json).GetHashCode(StringComparison.Ordinal),
                v => System.Text.Json.JsonSerializer.Deserialize<TaxRuleConditions>(System.Text.Json.JsonSerializer.Serialize(v, Json), Json)!));
        b.Ignore(e => e.IsConfirmed);
        b.HasIndex(e => new { e.RuleId, e.RuleVersion }).IsUnique().HasDatabaseName("ux_tax_rules_rule_version");
        // Um rascunho por regra; a ativa única é garantida no serviço (a troca de versão atualiza as duas linhas no mesmo SaveChanges).
        b.HasIndex(e => e.RuleId, "ux_tax_rules_one_draft").IsUnique().HasFilter("status = 'Draft'").HasDatabaseName("ux_tax_rules_one_draft");
        b.HasIndex(e => new { e.Status, e.Operation }).HasDatabaseName("ix_tax_rules_status_operation");
    }

    /// <summary>Parâmetro de um tributo em jsonb (null = o tributo não se aplica); records só com escalares, igualdade por valor.</summary>
    private static void Jsonb<T>(PropertyBuilder<T?> property)
        where T : class =>
        property.HasColumnType("jsonb").HasConversion(
            v => v == null ? null : System.Text.Json.JsonSerializer.Serialize(v, Json),
            s => s == null ? null : System.Text.Json.JsonSerializer.Deserialize<T>(s, Json));
}

/// <summary>Histórico das trocas de certificado (FIS-02a CA 13): só metadados.</summary>
internal sealed class CertificateUploadConfiguration : IEntityTypeConfiguration<CertificateUpload>
{
    public void Configure(EntityTypeBuilder<CertificateUpload> b)
    {
        b.ToTable("certificate_uploads", FiscalSchema.Name);
        b.Property(e => e.Thumbprint).HasMaxLength(64);
        b.Property(e => e.Subject).HasMaxLength(300);
        b.Property(e => e.Document).HasMaxLength(14);
        b.Property(e => e.Source).HasMaxLength(16);
        b.HasIndex(e => e.At).HasDatabaseName("ix_certificate_uploads_at");
    }
}

/// <summary>Valor em jsonb com igualdade pelo JSON (records e listas de records, FIS-04a).</summary>
internal static class FiscalJsonb
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static PropertyBuilder<T> Jsonb<T>(this PropertyBuilder<T> property, T empty) =>
        property.HasColumnType("jsonb").HasConversion(
            v => System.Text.Json.JsonSerializer.Serialize(v, Json),
            s => System.Text.Json.JsonSerializer.Deserialize<T>(s, Json) ?? empty,
            new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<T>(
                (x, y) => System.Text.Json.JsonSerializer.Serialize(x, Json) == System.Text.Json.JsonSerializer.Serialize(y, Json),
                v => System.Text.Json.JsonSerializer.Serialize(v, Json).GetHashCode(StringComparison.Ordinal),
                v => System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(v, Json), Json)!));
}

/// <summary>
/// NF-e de entrada (FIS-04a): chave única entre as não recusadas (índice parcial <c>ux_incoming_invoices_access_key</c>, CA 4); totais,
/// duplicatas, endereço do emitente e divergências em jsonb; lista por situação e importação.
/// </summary>
internal sealed class IncomingInvoiceConfiguration : IEntityTypeConfiguration<IncomingInvoice>
{
    public void Configure(EntityTypeBuilder<IncomingInvoice> b)
    {
        b.ToTable("incoming_invoices", FiscalSchema.Name, t => t.HasCheckConstraint("ck_incoming_invoices_access_key", "length(access_key) = 44"));
        b.Property(e => e.AccessKey).HasMaxLength(44);
        b.Property(e => e.IssuerDocument).HasMaxLength(14);
        b.Property(e => e.IssuerName).HasMaxLength(200);
        b.Property(e => e.IssuerTradeName).HasMaxLength(200);
        b.Property(e => e.IssuerStateRegistration).HasMaxLength(20);
        b.Property(e => e.IssuerAddress).HasColumnType("jsonb").HasConversion(
            v => v == null ? null : System.Text.Json.JsonSerializer.Serialize(v, (System.Text.Json.JsonSerializerOptions?)null),
            s => s == null ? null : System.Text.Json.JsonSerializer.Deserialize<IncomingIssuerAddress>(s, (System.Text.Json.JsonSerializerOptions?)null));
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Totals).Jsonb(new IncomingInvoiceTotals(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        b.Property(e => e.Total).HasPrecision(18, 2);
        b.Property(e => e.Duplicates).Jsonb<IReadOnlyList<IncomingDuplicate>>([]);
        b.Property(e => e.Divergences).Jsonb<IReadOnlyList<IncomingDivergence>>([]);
        b.Property(e => e.SignerDocument).HasMaxLength(14);
        b.Property(e => e.Protocol).HasMaxLength(20);
        b.Property(e => e.WithoutOrderReason).HasMaxLength(IncomingInvoice.ReasonMaxLength);
        b.Property(e => e.RejectedReason).HasMaxLength(IncomingInvoice.ReasonMaxLength);
        b.Property(e => e.InputTaxCreditApplied).HasMaxLength(IncomingInvoice.InputTaxCreditRuleMaxLength);
        b.Property(e => e.InputTaxCreditAmount).HasPrecision(18, 2);
        b.HasIndex(e => e.GoodsReceiptId).HasFilter("goods_receipt_id IS NOT NULL").HasDatabaseName("ix_incoming_invoices_goods_receipt_id");
        b.Property(e => e.XmlDifferences).Jsonb<IReadOnlyList<IncomingXmlDifference>>([]);
        b.Ignore(e => e.IsEditable);
        b.Ignore(e => e.WithoutXml);
        b.HasIndex(e => e.AccessKey).IsUnique().HasFilter("status <> 'Rejected'").HasDatabaseName(IncomingInvoiceConfiguration.AccessKeyIndex);
        b.HasIndex(e => new { e.Status, e.ImportedAt }).HasDatabaseName("ix_incoming_invoices_status_imported_at");
        b.HasIndex(e => e.PartyId).HasDatabaseName("ix_incoming_invoices_party_id");
    }

    public const string AccessKeyIndex = "ux_incoming_invoices_access_key";
}

/// <summary>
/// Rascunho da leitura do PDF da DANFE e da nota digitada (FIS-05): campos lidos e avisos em jsonb, o que foi corrigido, quem conferiu, a
/// duração e o resultado. O id é o da nota que nasce dele; nunca guarda o texto do PDF.
/// </summary>
internal sealed class IncomingInvoiceReadingConfiguration : IEntityTypeConfiguration<IncomingInvoiceReading>
{
    public void Configure(EntityTypeBuilder<IncomingInvoiceReading> b)
    {
        b.ToTable("incoming_invoice_readings", FiscalSchema.Name, t => t.HasCheckConstraint("ck_incoming_invoice_readings_access_key", "access_key IS NULL OR length(access_key) = 44"));
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Result).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.FileName).HasMaxLength(IncomingInvoiceReading.FileNameMaxLength);
        b.Property(e => e.AccessKey).HasMaxLength(44);
        b.Property(e => e.Fields).Jsonb<IReadOnlyList<ReadingField>>([]);
        b.Property(e => e.Warnings).Jsonb<IReadOnlyList<string>>([]);
        b.Property(e => e.CorrectedFields).Jsonb<IReadOnlyList<string>>([]);
        b.Ignore(e => e.IsOpen);
        b.HasIndex(e => new { e.Status, e.CreatedAt }).HasDatabaseName("ix_incoming_invoice_readings_status_created_at");
        b.HasIndex(e => e.AccessKey).HasFilter("access_key IS NOT NULL").HasDatabaseName("ix_incoming_invoice_readings_access_key");
        b.HasIndex(e => e.InvoiceId).IsUnique().HasFilter("invoice_id IS NOT NULL").HasDatabaseName("ux_incoming_invoice_readings_invoice_id");
    }
}

/// <summary>Itens da NF-e de entrada (FIS-04a): quantidades com 4 casas, preço da nota com até 10, preço em unidade de estoque com 6.</summary>
internal sealed class IncomingInvoiceItemConfiguration : IEntityTypeConfiguration<IncomingInvoiceItem>
{
    public void Configure(EntityTypeBuilder<IncomingInvoiceItem> b)
    {
        b.ToTable("incoming_invoice_items", FiscalSchema.Name);
        b.HasOne<IncomingInvoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.SupplierCode).HasMaxLength(60);
        b.Property(e => e.Description).HasMaxLength(120);
        b.Property(e => e.Ncm).HasMaxLength(8);
        b.Property(e => e.Cfop).HasMaxLength(4);
        b.Property(e => e.Unit).HasMaxLength(6);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitPrice).HasPrecision(24, 10);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Discount).HasPrecision(18, 2);
        b.Property(e => e.Taxes).Jsonb(new IncomingItemTaxes(null, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        b.Property(e => e.LotNumber).HasMaxLength(20);
        b.Property(e => e.OrderNumber).HasMaxLength(15);
        b.Property(e => e.OrderItem).HasMaxLength(6);
        b.Property(e => e.ConversionFactor).HasPrecision(18, 6);
        b.Property(e => e.StockQuantity).HasPrecision(18, 4);
        b.Property(e => e.StockUnitPrice).HasPrecision(18, 6);
        b.Property(e => e.MappingSource).HasConversion<string>().HasMaxLength(16);
        b.Ignore(e => e.IsResolved);
        b.HasIndex(e => new { e.InvoiceId, e.Sequence }).IsUnique().HasDatabaseName("ux_incoming_invoice_items_invoice_sequence");
    }
}

/// <summary>Anotações dos passos de fora do checklist do fiscal (ITG-04): uma por integração e passo (o fiscal é um por empresa, sem conta).</summary>
internal sealed class FiscalOutsideStepConfiguration : IEntityTypeConfiguration<FiscalOutsideStep>
{
    public void Configure(EntityTypeBuilder<FiscalOutsideStep> b)
    {
        b.ToTable("fiscal_outside_steps", FiscalSchema.Name);
        b.Property(e => e.IntegrationKey).HasMaxLength(40);
        b.Property(e => e.StepKey).HasMaxLength(40);
        b.HasIndex(e => new { e.IntegrationKey, e.StepKey }).IsUnique().HasDatabaseName("ix_fiscal_outside_steps_key_step");
    }
}
