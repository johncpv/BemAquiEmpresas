using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Parties.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Inventory.Infrastructure;

public static class InventoryInfrastructure
{
    /// <summary>Locais (CAD-03) e itens (CAD-02a): serviços, contratos <see cref="ILocations"/> e <see cref="IItems"/>, seeds e histórico.</summary>
    public static IServiceCollection AddInventoryInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<LocationService>();
        services.TryAddScoped<ILocations, LocationsContract>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, LocationSeeder>());
        // Itens, unidades, categorias e garantia padrão (CAD-02a).
        services.TryAddScoped<ItemService>();
        services.TryAddScoped<UnitService>();
        services.TryAddScoped<CategoryService>();
        services.TryAddScoped<WarrantyDefaultService>();
        services.TryAddScoped<IItems, ItemsContract>();
        services.TryAddScoped<IItemCategories, ItemCategoriesContract>(); // PRC-01: exceção de preço por categoria
        // Mercadoria criada no formulário do produto do Catálogo (CAT-01 CA 3), pelas regras da tela de itens.
        services.TryAddScoped<IItemRegistration, ItemRegistrationContract>();
        // Escrita da importação do Dolibarr (MIG-01c): só o módulo Migrations usa.
        services.TryAddScoped<IItemImport, ItemImport>();
        services.TryAddScoped<ILocationImport, LocationImport>();
        // Conversões e códigos do fornecedor (CAD-02b).
        services.TryAddScoped<ItemConversionService>();
        services.TryAddScoped<IUnitConversion>(sp => sp.GetRequiredService<ItemConversionService>());
        // Unidades usáveis por item para a BOM (ENG-02 CA 2).
        services.TryAddScoped<IItemUnits, ItemUnitsContract>();
        // Custo médio por item para o custo previsto da BOM (ENG-02, só com projects.view_cost no chamador).
        services.TryAddScoped<IItemCosts, ItemCostsContract>();
        services.TryAddScoped<ItemSupplierCodeService>();
        services.TryAddScoped<IItemSupplierCodes>(sp => sp.GetRequiredService<ItemSupplierCodeService>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPartyUsageProvider, ItemSupplierCodeService>());
        // Sugestão de item para a linha da nota de entrada sem de-para (FIS-04a CA 7).
        services.TryAddScoped<IItemSuggestions, ItemSuggestionsContract>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, UnitSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<BemAqui.BuildingBlocks.Sandbox.ISandboxSeedPackage, InventorySandboxSeedPackage>()); // INT-12a CA 8
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, WarrantyDefaultSeeder>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IProfileSeedPackage, InventoryRetailSeedPackage>()); // PERF-04
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IProfileSeedPackage, InventoryFoodSeedPackage>());
        services.AddAuditableEntity<Location>("inventory");
        services.AddAuditableEntity<MeasureUnit>("inventory");
        services.AddAuditableEntity<ItemCategory>("inventory");
        services.AddAuditableEntity<WarrantyDefault>("inventory");
        services.AddAuditableEntity<Item>("inventory");
        services.AddAuditableEntity<ItemUnitConversion>("inventory");
        services.AddAuditableEntity<ItemSupplierCode>("inventory");
        // Motor de estoque (EST-01a, ADR 0023): um só StockLedger atrás de IStockMovements e IStockBalances.
        services.TryAddScoped<StockLedger>();
        services.TryAddScoped<IStockMovements>(sp => sp.GetRequiredService<StockLedger>());
        services.TryAddScoped<IStockBalances>(sp => sp.GetRequiredService<StockLedger>());
        services.TryAddScoped<ReversePolicy>();
        services.TryAddScoped<StockQueryService>();
        services.TryAddScoped<ManualPostingService>();
        services.TryAddScoped<ManualDigestNotifier>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IItemUsageProvider, StockUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ILocationUsageProvider, StockUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, InventoryParametersSeeder>());
        services.AddAuditableEntity<Lot>("inventory");
        services.AddAuditableEntity<ManualPosting>("inventory");
        services.AddAuditableEntity<ManualPostingLine>("inventory");
        services.AddAuditableEntity<InventoryParameters>("inventory");
        // Reservas e faltas (EST-02, ADR 0023 §6): reconciliação a partir da fonte; a BOM liberada vem do IBoms da ENG-02 pela porta
        // IReleasedBomSource (o NoReleasedBomSource fica para os testes que não têm BOM).
        services.TryAddScoped<ReservationAllocator>();
        // MKT-00f: aviso "disponível mudou" no outbox, um por item e local por transação, só para o item com interessado (IStockAvailabilityInterest).
        services.AddOptions<StockAvailabilityOptions>().BindConfiguration(StockAvailabilityOptions.Section);
        services.TryAddSingleton<StockAvailabilityInterestStore>();
        services.TryAddScoped<StockAvailabilityInterestCache>();
        services.TryAddScoped<IStockAvailabilityInterestCache>(sp => sp.GetRequiredService<StockAvailabilityInterestCache>());
        services.TryAddScoped<StockAvailabilityNotifier>();
        services.TryAddScoped<ISalesReservations, SalesReservationsContract>(); // VND-02a: reserva do pedido de venda
        services.TryAddScoped<StockReservationService>();
        services.TryAddScoped<IStockReservations>(sp => sp.GetRequiredService<StockReservationService>());
        services.TryAddScoped<IOrderMaterial>(sp => sp.GetRequiredService<StockReservationService>());
        services.TryAddScoped<IReleasedBomSource, BomsReleasedBomSource>();
        services.TryAddScoped<ReservationConsumers>();
        services.TryAddScoped<ReservationBackfill>();
        services.AddAuditableEntity<Reservation>("inventory");
        // Requisição de material da OS, devolução e perda (EST-03): a baixa é síncrona pelo motor; o pedido do operador entra pelo
        // IMaterialRequisitions (nunca baixa).
        services.TryAddScoped<MaterialRequisitionService>();
        services.TryAddScoped<IMaterialRequisitions, MaterialRequisitionsContract>();
        services.AddAuditableEntity<MaterialRequisition>("inventory");
        services.AddAuditableEntity<MaterialRequisitionLine>("inventory");
        // Produto acabado (PRD-06a2): séries e lotes consumidos, gravados na transação da conclusão da OS (a Produção é dona dela).
        services.TryAddScoped<StockSerialService>();
        services.TryAddScoped<IStockSerials>(sp => sp.GetRequiredService<StockSerialService>());
        services.TryAddScoped<IStockTraceability>(sp => sp.GetRequiredService<StockSerialService>());
        services.TryAddScoped<SerialQueryService>();
        // Expedição (PRD-06b): o romaneio da Produção lê o produto acabado pronto para expedir; a saída é pelo motor e pelo IStockSerials.
        services.TryAddScoped<IFinishedGoodsStock, FinishedGoodsStockService>();
        services.AddAuditableEntity<Serial>("inventory");
        // Rastreabilidade (EST-04): série → origem, lote → destino e exportação auditada; aba Lotes e correção do lote (auditada pelo Lot).
        services.TryAddScoped<TraceabilityService>();
        services.TryAddScoped<LotService>();
        // Capacidade de produzir (EST-06): só leitura sobre o IBoms, a posição agregada e o saldo a receber das compras; nada gravado.
        services.TryAddScoped<ProductionCapacityService>();
        // PDFs e exportação das listas do estoque (EXP-04): pelos mesmos detalhes e listas da tela.
        services.TryAddScoped<BemAqui.Inventory.Application.Documents.InventoryDocumentService>();
        services.TryAddScoped<BemAqui.Inventory.Application.Documents.InventoryExportService>();
        // Ajuste de estoque (EST-01b): todo ajuste com aprovação por outra pessoa; o efeito é síncrono pelo motor na aprovação.
        services.TryAddScoped<StockAdjustmentService>();
        services.AddAuditableEntity<StockAdjustment>("inventory");
        services.AddAuditableEntity<StockAdjustmentLine>("inventory");
        // Inventário por local (EST-05): o bloqueio real do local (ajuste e estorno manual) e o fechamento que gera o ajuste em modo Delta.
        services.TryAddScoped<ILocationCountLock, InventoryCountLock>();
        services.TryAddScoped<InventoryCountService>();
        services.AddAuditableEntity<InventoryCount>("inventory");
        services.AddAuditableEntity<InventoryCountLine>("inventory");
        // Divergências do PDV (PDV-05, opção B da PP-02): a falta da venda do caixa fica aberta até aplicar a baixa; o saldo do local desce ao caixa.
        services.TryAddScoped<StockShortfallService>();
        services.TryAddScoped<IStockShortfalls>(sp => sp.GetRequiredService<StockShortfallService>());
        services.TryAddScoped<IStockLocationFeed, StockLocationFeed>();
        services.AddAuditableEntity<StockShortfall>("inventory");
        return services;
    }
}
