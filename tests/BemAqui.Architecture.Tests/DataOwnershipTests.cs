using System.Text.RegularExpressions;
using BemAqui.Host.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Architecture.Tests;

/// <summary>FND-09e CA 14 e 17 (ADR 0016 e 0019): posse de tabela, SQL cru sem schema alheio e escrita em massa sob controle.</summary>
public partial class DataOwnershipTests
{
    /// <summary>
    /// Escrita em massa (ExecuteUpdate/ExecuteDelete/ExecuteSql*) passa por fora do interceptor de auditoria. Só nestes
    /// arquivos, que não mudam estado de documento auditável; um documento novo usa a entidade rastreada (status + xmin)
    /// ou grava a auditoria explícita por <c>IAuditWriter</c> e entra aqui com o motivo (CA 14).
    /// </summary>
    private static readonly Dictionary<string, string> BulkWriteAllowlist = new(StringComparer.Ordinal)
    {
        ["Configurator/BemAqui.Configurator.Application/ConfigurationService.Edit.cs"] = "recalcular o memorial em sugestão (CFG-03a CA 9 e 10, A-5): apaga as linhas e verificações calculadas, que não são auditadas por entidade, e grava as novas na mesma transação; o descarte de ajustes manuais vai para a auditoria como AdjustmentsDiscarded e a validação grava as linhas finais no evento Validated",
        ["Platform/BemAqui.Platform.Application/Auth/PlatformAuthService.TwoFactor.cs"] = "anti-replay do TOTP e códigos de recuperação da plataforma",
        ["Platform/BemAqui.Platform.Application/PartnerApps/PartnerAppSupport.cs"] = "só travas, nenhuma escrita: SELECT … FOR UPDATE da linha do aplicativo parceiro e pg_advisory_xact_lock da unicidade de nome e client_id (INT-11 CA 11 e M5); a gravação vai pela entidade rastreada com a auditoria do catálogo",
        ["Platform/BemAqui.Platform.Application/PartnerApps/PartnerAppReleaseService.cs"] = "confirmação da retirada da liberação (INT-11 CA 18, T12): UPDATE condicional (confirmed_at IS NULL) para o pedido e o job, que podem confirmar juntos, fecharem uma vez só; quem fecha grava a auditoria PartnerAppWithdrawalConfirmed na mesma transação",
        ["Platform/BemAqui.Platform.Application/Tenants/TenantAdminService.Sandbox.cs"] = "só trava, nenhuma escrita: SELECT … FOR UPDATE da linha do tenant ao aprovar endereço de convite da empresa de teste (INT-12a CA 14, teto de 3); a gravação vai pela entidade rastreada com a auditoria do catálogo",
        ["Platform/BemAqui.Platform.Infrastructure/Demo/EfDemoCatalog.cs"] = "fechar a execução órfã da demo (job reentregue pelo Hangfire): UPDATE condicionado (status = Running) das linhas de demo_runs do ramo para Failed com a mensagem de interrupção; tabela técnica do catálogo, sem dado pessoal nem de negócio",
        ["Platform/BemAqui.Platform.Infrastructure/Provisioning/EfProvisioningCatalog.cs"] = "só trava, nenhuma escrita: pg_advisory_xact_lock do teto de empresas de teste (INT-12a CA 4); o tenant é gravado pela entidade rastreada",
        ["Platform/BemAqui.Platform.Application/Releases/ProductionReleaseTransitions.cs"] = "transições do pedido de liberação (LIB-01, ADR 0064): UPDATE condicional (status = 'Pending') para aprovar, recusar e invalidar sem sobrescrever outra decisão simultânea; quem muda grava a auditoria do catálogo (ProductionReleaseApproved/Refused/Invalidated) na mesma transação",
        ["Platform/BemAqui.Platform.Application/Releases/ProductionReleaseAdmin.cs"] = "só trava, nenhuma escrita: SELECT … FOR UPDATE da linha do tenant na aprovação, recusa e suspensão da liberação (LIB-01); a marca do tenant vai pela entidade rastreada com a auditoria do catálogo",
        ["Platform/BemAqui.Platform.Application/Conecta/ConectaRegistrationService.cs"] = "prova de domínio do registro no Conecta (INT-05): uso único por UPDATE condicional e expurgo das vencidas; tabela efêmera, sem dado de negócio, e a ação fica na auditoria do catálogo",
        ["Identity/BemAqui.Identity.Application/TwoFactorService.cs"] = "troca dos códigos de recuperação",
        ["Identity/BemAqui.Identity.Application/TwoFactorService.Challenge.cs"] = "anti-replay do TOTP e uso do código de recuperação",
        ["Identity/BemAqui.Identity.Application/PermissionService.cs"] = "versão do cache de permissões (ADR 0008)",
        ["Identity/BemAqui.Identity.Application/Shopfloor/RegisterDeviceService.cs"] = "segredo do caixa do PDV: rotação por UPDATE condicional ao segredo lido (duas sincronizações simultâneas, uma ganha) e a aposentadoria do segredo anterior; não é dado de negócio e a sincronização é a trilha (PDV-01, ADR 0048 §2)",
        ["Identity/BemAqui.Identity.Application/Kiosk/KioskSessionService.cs"] = "último acesso da TV (last_seen_at e o prazo de 30 dias), no máximo 1 vez por minuto; não é dado de negócio (PNL-01a CA 19)",
        // INT-01 (ADR 0053): credenciais de uso único do OAuth e tokens opacos não são dado de negócio nem auditáveis; a trilha é a conexão (rastreada e
        // auditada) e as entradas explícitas da auditoria (consentimento, conexão, revogação).
        ["Identity/BemAqui.Identity.Application/ConnectedApps/OAuthAuthorizeService.cs"] = "intenção de conexão consumida por UPDATE condicional (used_at IS NULL) na transação do código: dois consentimentos simultâneos, um ganha (INT-01 CA 7); o consentimento é auditado pela entrada AppConsentGranted",
        ["Identity/BemAqui.Identity.Application/ConnectedApps/OAuthTokenService.cs"] = "código de autorização resgatado por UPDATE condicional (used_at IS NULL e expires_at no futuro), uso único sob concorrência (INT-01 CA 11, INT-11 B1); a conexão nasce rastreada e auditada",
        ["Identity/BemAqui.Identity.Application/ConnectedApps/PartnerAppTenantOps.cs"] = "retirada da liberação (INT-11 CA 18, B1): códigos de autorização e intenções não usados vencidos por UPDATE condicional (used_at IS NULL), que espera a troca de código em andamento e faz a seguinte falhar; não são dado de negócio nem auditáveis, e a revogação das conexões vai pela entidade rastreada e auditada",
        ["Identity/BemAqui.Identity.Application/ConnectedApps/AppConnectionLifecycle.cs"] = "tokens opacos da conexão revogados juntos (revoked_at) na transação que revoga a conexão rastreada e auditada (INT-01 CA 13, 21 e 22)",
        ["Identity/BemAqui.Identity.Application/ConnectedApps/AppTokenAuthenticator.cs"] = "último uso e IP da conexão, no máximo 1 vez por minuto, fora da auditoria como o last_seen_at da TV (INT-01 CA 18)",
        ["Identity/BemAqui.Identity.Application/ConnectedApps/ConnectedAppJobs.cs"] = "expurgo diário de tokens, códigos e intenções vencidos ou revogados há 30 dias (INT-01, LGPD); o IP da conexão sai pela entidade rastreada",
        ["Finance/BemAqui.Finance.Application/PartnerAccountPendingStore.cs"] = "pendência não auditável (INT-13 CA 3 e 6b): chaves que o aplicativo enviou sem mapa, sem valor e sem dado pessoal; upsert ON CONFLICT fora do rastreador, para a resolução recusada (422) nunca gravar o que o chamador deixou pendente no contexto; teto de 200 por aplicativo",
        ["Finance/BemAqui.Finance.Application/PartnerLimits/PartnerLimitGate.cs"] = "teto de baixas automáticas (INT-18 CA 6, 13 e 15): consumo do dia por aplicativo (contador sem dado de negócio nem pessoal) reservado por UPDATE condicional, que nunca passa do teto sob concorrência; e os valores iniciais do teto nascem por INSERT/UPDATE condicional (só quem acha vazio grava) com aviso ao Proprietário; a mudança feita por pessoa vai pela entidade rastreada e auditada e pelo histórico de limites",
        ["Parties/BemAqui.Parties.Application/CnpjLookupService.cs"] = "expurgo do cache de consultas de CNPJ",
        ["Migrations/BemAqui.Migrations.Application/StagingService.cs"] = "expurgo da staging da importação (ADR 0017)",
        ["Migrations/BemAqui.Migrations.Application/ImportSession.cs"] = "xmin gravado na staging da importação",
        ["Production/BemAqui.Production.Application/ScheduleService.cs"] = "substituição do plano (schedule_allocations e schedule_step_forecasts) numa transação; as tabelas do plano ficam fora da auditoria e o histórico é a schedule_runs (PLN-01a, ADR 0029)",
        ["Inventory/BemAqui.Inventory.Application/StockLedger.cs"] = "trava do motor de estoque: INSERT … ON CONFLICT DO NOTHING da posição, do lote e do saldo por lote antes do SELECT … FOR UPDATE (ADR 0023 §2); o movimento é a trilha",
        ["Finance/BemAqui.Finance.Application/Statements/BankStatementImportService.Commands.cs"] = "\"Desfazer importação\" (BNK-03a CA 9): as linhas do lote viram Undone e o saldo trazido pelo lote sai numa transação; o lote desfeito (quem, quando, motivo) é a trilha auditada",
        ["Catalog/BemAqui.Catalog.Application/ProductImportService.cs"] = "situação e progresso da importação por planilha (CAT-02): a troca Previewed → Running é atômica (confirma uma vez só) e o progresso do job é gravado por bloco; import_runs não é auditável e a confirmação grava o Imported pelo IAuditWriter",
        ["Parties/BemAqui.Parties.Application/IdentityChallengeService.cs"] = "tentativas e situação do código de identidade (INT-04 CA 13): o UPDATE atômico gasta a tentativa antes de comparar (chamadas paralelas não ganham tentativas extras); cada desafio e conferência vai para a auditoria do cliente pelo IAuditWriter.RecordEventAsync",
        ["Finance/BemAqui.Finance.Application/PartnerClosingDecisionService.cs"] = "só trava, nenhuma escrita: pg_advisory_xact_lock por aplicativo (exclusiva na entrada, no aceite e na recusa do fechamento; compartilhada no lote de liquidação), para a ordem das competências, o externalId e a trava da competência valerem em envios e aceites simultâneos (INT-09a e INT-09b); fechamento, lançamentos, recusa e saldo de abertura são gravados pelas entidades rastreadas",
        ["Commercial/BemAqui.Commercial.Application/PartnerContractService.cs"] = "só trava, nenhuma escrita: pg_advisory_xact_lock por aplicativo + externalId, para dois PUT simultâneos não duplicarem contrato e projeto (INT-07b); o contrato, o projeto, a ligação e as assinaturas são gravados pelas entidades rastreadas",
        ["Parties/BemAqui.Parties.Application/PartnerPartyService.cs"] = "só trava, nenhuma escrita: pg_advisory_xact_lock por aplicativo + externalId, para dois PUT simultâneos não deixarem cadastro órfão (INT-07a); o cadastro e a ligação são gravados pelas entidades rastreadas",
        ["Sales/BemAqui.Sales.Application/SalesOrderService.cs"] = "só SELECT 1 … FOR UPDATE: trava a linha do pedido antes de mexer em reserva e venda, para a baixa do boleto, o cancelamento e o prazo não se cruzarem em deadlock; não grava dado",
        ["Sales/BemAqui.Sales.Application/SalesOrderConsumers.cs"] = "só SELECT 1 … FOR UPDATE: o Fiscal trava a linha do pedido (ISalesOrderLookup.LockAsync) antes de registrar a nota informada por fora, para não cruzar com o cancelamento do pedido (VND-02b-2 B1); não grava dado",
        ["Sales/BemAqui.Sales.Application/SaleCustomerDocumentService.cs"] = "chave do índice cego criada uma vez por tenant (INSERT … WHERE NOT EXISTS) e expurgo do documento do consumidor em 5 anos (PP-26, OFF-02); não é dado de negócio auditável, o documento é cifrado e fica fora da auditoria",
        ["Pricing/BemAqui.Pricing.Application/PriceRecalc.cs"] = "fila e agenda do recálculo de preço (PRC-05): INSERT … ON CONFLICT em pricing.price_recalc_queue/price_recalc_schedule e lock_timeout; tabelas técnicas de fila, não auditáveis",
        ["Commercial/BemAqui.Commercial.Application/MrrSnapshotJobs.cs"] ="fotografia diária do MRR (REC-01f CA 5): INSERT … ON CONFLICT (snapshot_date) em commercial.mrr_snapshots; projeção derivada, idempotente por data",
        ["Pos/BemAqui.Pos.Application/PosEventIngestion.cs"] = "registro imutável dos eventos do caixa (OFF-02, ADR 0050): INSERT … ON CONFLICT (event_id) DO NOTHING em pos.device_events, que não é auditado porque é a própria trilha; as pendências que nascem dele são auditadas",
        ["Pos/BemAqui.Pos.Application/PosCatalogProjector.cs"] = "modelo de leitura do caixa (OFF-01): pos.catalog_items é projeção do Catálogo e das formas de pagamento, regravada em lote (upsert e marca de removido com change_seq); não é dado de negócio nem auditável, a trilha fica nos donos",
        // MKT-00d1: a fila de chamadas ao canal (ADR 0060 §6) não é dado de negócio nem auditável por linha (volume de pedidos, contagens e eventos de saúde); "Reenviar" grava a auditoria Resent.
        ["Marketplaces/BemAqui.Marketplaces.Application/Authorization/ChannelAuthorizationService.cs"] = "início de autorização (MKT-00b1): expurgo dos states vencidos em 24 horas e consumo único do state por UPDATE condicionado a used_at nulo (duas voltas do mesmo state, uma vence); só hashes e datas, sem dado de negócio; a conexão em si é gravada pela entidade rastreada com auditoria",
        ["Marketplaces/BemAqui.Marketplaces.Application/Payouts/ChannelPayoutImporter.cs"] = "só trava, nenhuma escrita: pg_advisory_xact_lock por conta do canal, para duas importações do mesmo repasse (fila e arquivo) não se cruzarem (MKT-00m1 CA 8); repasse e liberações são gravados pelas entidades rastreadas, o repasse com auditoria",
        ["Marketplaces/BemAqui.Marketplaces.Application/Payouts/ChannelPayoutConfirmation.cs"] = "só trava, nenhuma escrita: a mesma pg_advisory_xact_lock da importação, para confirmar ou desfazer o repasse não cruzar com a importação do mesmo canal (MKT-00m2); repasse e Financeiro são gravados pelas entidades rastreadas e pelos contratos, com auditoria",
        ["Marketplaces/BemAqui.Marketplaces.Application/Listings/ListingAdoptionService.cs"] = "só trava, nenhuma escrita: pg_advisory_xact_lock por conta do canal antes de recontar o teto diário da adoção, para dois pedidos simultâneos (leitura, lote, aprovação) não passarem do teto juntos (MKT-06i, revisão M1 e M2); adoções e lotes são gravados pelas entidades rastreadas, com auditoria",
        ["Marketplaces/BemAqui.Marketplaces.Application/Listings/ListingImporter.cs"] = "importação de anúncios (MKT-00e1 CA 4, 5 e 9): renova a marca de \"visto\" do lote que não mudou, marca como removido o que sumiu do canal (removed_at, nunca apaga) e limpa o cursor de retomada em sync_cursors; anúncio não é IAuditable por decisão da história (cópia do que o canal informa, regravada a cada importação) e as escritas são por (conta, id no canal), sem tocar tabela de outro módulo",
        ["Marketplaces/BemAqui.Marketplaces.Application/Queue/ChannelBudget.cs"] = "orçamento da conta na janela (MKT-00d1 CA 10 e 14): UPDATE atômico condicionado ao limite, para dois trabalhadores nunca passarem dele; contagem efêmera, sem dado de negócio",
        ["Marketplaces/BemAqui.Marketplaces.Application/Queue/ChannelHealthService.cs"] = "evento de saúde (MKT-00d1 CA 19): INSERT … ON CONFLICT soma occurrences na linha aberta e fecha quando a causa some; só ids, tipo e mensagem neutra",
        ["Marketplaces/BemAqui.Marketplaces.Application/Queue/ChannelQueueJobs.cs"] = "expurgo da fila (MKT-00d1 CA 21): pedidos feitos e mortos e eventos resolvidos fora do prazo e, desde a MKT-00g2 (CA 21), o histórico de envios de estoque fora do prazo; não são dado de negócio e a ação de reenvio tem auditoria própria",
        ["Marketplaces/BemAqui.Marketplaces.Application/Stock/PublishedStateStore.cs"] = "linha de estado publicado por vínculo (MKT-00h, revisão M6): INSERT … ON CONFLICT (link_id) DO NOTHING com id v7 da aplicação, para o envio de estoque, o de preço, o aviso de produto e a tela nunca disputarem a chave única; a linha nasce vazia (só ids e situação Pending) e todo valor de negócio é gravado depois pela entidade rastreada",
        ["Marketplaces/BemAqui.Marketplaces.Application/Stock/PublishedStockService.cs"] = "estoque publicado (MKT-00g1, revisão achado 5): desvincular ou anúncio removido marca o estado do vínculo como Skipped/\"Sem vínculo\" com alvo nulo por UPDATE direto, depois de salvar o vínculo (o vínculo removido no mesmo contexto não pode levar o estado rastreado junto); published_states é dado calculado, não auditado por decisão da história, e o vínculo tem auditoria própria",
        ["Marketplaces/BemAqui.Marketplaces.Application/Stock/StockSignals.cs"] = "envio de estoque (MKT-00g2 CA 1 e 14): recompõe o índice item → vínculo (link_stock_items, tabela de apoio só com ids, recomposta pelo módulo) e grava a marca de conferência completa em sync_cursors por INSERT … ON CONFLICT; nenhum dado de negócio, nada de outro módulo",
        ["Marketplaces/BemAqui.Marketplaces.Application/Stock/StockSweepExecutor.cs"] = "conferência do estoque (MKT-00g2 CA 14): tira a marca de conferência completa da conta em sync_cursors ao terminar; marca técnica fora da linha auditada da conta (A-10)",
        ["Marketplaces/BemAqui.Marketplaces.Application/Queue/SyncQueueService.cs"] = "junção dos pedidos (MKT-00d1 CA 4): INSERT … ON CONFLICT DO NOTHING no índice único parcial; \"Tentar agora\" só adianta not_before dos pendentes; \"Reenviar\" grava a auditoria Resent",
        ["Marketplaces/BemAqui.Marketplaces.Application/Queue/SyncRunner.cs"] = "estado da fila (MKT-00d1): recuperação de pedido em execução sem trabalhador e adiamento do que está pendente para a próxima janela do orçamento; a transição de cada pedido é gravada pela entidade rastreada",
        ["Platform/BemAqui.Platform.Application/Marketplaces/MarketplaceDirectory.Quota.cs"] = "cotas e pausa do aplicativo no catálogo (MKT-00d1 CA 11 e 12): INSERT … ON CONFLICT da linha da janela, pausa que nunca encurta e expurgo das janelas encerradas; só canal, janela e contagem, sem dado de empresa",
        ["Marketplaces/BemAqui.Marketplaces.Application/Health/UrgentEventNotifier.cs"] = "e-mail dos eventos urgentes (MKT-00d2 CA 10): reivindica os eventos por UPDATE de emailed_at condicionado a emailed_at nulo e ao evento aberto, na mesma transação dos e-mails, para duas execuções do job nunca mandarem o mesmo e-mail; emailed_at é marca técnica de envio do evento de saúde (não é IAuditable), sem dado de negócio nem do comprador; o envio fica no log de e-mails",
        ["Marketplaces/BemAqui.Marketplaces.Application/ChannelTokenStore.cs"] = "renovação do acesso às contas de canal (MKT-00b2 CA 4 a 8): trava com dono e gravação do par novo por UPDATE condicionado à geração e ao dono (comparar e trocar, à prova de corrida); só cifras, validades e controle da trava, nunca o token em claro; a mudança de estado da conta vai pela entidade rastreada",
        ["Platform/BemAqui.Platform.Application/Marketplaces/MarketplaceAppAdminService.cs"] = "retomar o aplicativo do canal (MKT-00b2 CA 10 e 11): solta a pausa temporária da linha de controle e limpa as recusas e as falhas de conta da janela, linhas técnicas sem dado pessoal; o ato é auditado no catálogo com 2FA",
        ["Platform/BemAqui.Platform.Application/Marketplaces/MarketplaceExit.cs"] = "saída da empresa (MKT-00b2 CA 19): inativa a entrada do vendedor no índice por UPDATE condicionado (só canal, vendedor, empresa e conta) e grava a auditoria do catálogo com origem Sistema",
        ["Platform/BemAqui.Platform.Application/Marketplaces/MarketplaceDirectory.Notices.cs"] = "caixa de entrada dos avisos dos canais (MKT-00c2 CA 6 e 11): INSERT … ON CONFLICT DO NOTHING no índice único parcial das linhas pendentes (o mesmo aviso reentregue vira uma linha só); só canal, vendedor, tópico e id do recurso, sem corpo, sem dado pessoal nem de negócio",
        ["Platform/BemAqui.Platform.Application/Marketplaces/MarketplaceNoticeDelivery.cs"] = "entrega da caixa de entrada dos avisos (MKT-00c2 CA 12, 13 e 19): reserva do lote (next_attempt_at), situação entregue ou descartada e tentativas por UPDATE condicionado à linha pendente, e expurgo diário das linhas entregues ou descartadas; tabela técnica do catálogo, sem dado pessoal nem de negócio; o aviso em si vai ao banco da empresa pela entidade rastreada",
        ["Platform/BemAqui.Platform.Application/Marketplaces/ChannelCategoryCatalog.cs"] = "pedido de leitura de categoria ao job de plataforma (MKT-06b CA 2): INSERT … ON CONFLICT (canal, categoria) DO NOTHING, um pedido só para várias empresas; tabela técnica do catálogo, só canal, id de categoria e datas, sem dado de empresa; teto de 5000 pendentes",
        ["Platform/BemAqui.Platform.Application/Marketplaces/MarketplaceDirectory.cs"] = "índice de vendedores do catálogo (MKT-00b1 CA 13 e 15): troca comparada da entrada ativa, reapontamento e liberação por UPDATE condicionado ao índice único parcial; só canal, vendedor, empresa e conta, sem dado pessoal; o motivo da liberação vai na auditoria do catálogo",
    };

    [GeneratedRegex(@"\.(ExecuteUpdate|ExecuteDelete|ExecuteSql)\w*\(")]
    private static partial Regex BulkWrite();

    [GeneratedRegex(@"\b(?:from|join|into|update)\s+([a-z_]+)\.[a-z_]+", RegexOptions.IgnoreCase)]
    private static partial Regex SchemaReference();

    private static string ModulesDirectory => Path.Combine(Solution.RootDirectory, "src", "Modules");

    private static IEnumerable<(string Module, string RelativePath, string Text)> ModuleSources() =>
        Directory.GetFiles(ModulesDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(ModulesDirectory, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Select(rel => (rel.Split('/')[0], rel, File.ReadAllText(Path.Combine(ModulesDirectory, rel))));

    private static Dictionary<string, HashSet<string>> SchemasByModule()
    {
        var options = new DbContextOptionsBuilder<TenantDbContext>().UseNpgsql("Host=localhost").UseSnakeCaseNamingConvention().Options;
        using var db = new TenantDbContext(options);
        return db.Model.GetEntityTypes()
            .Select(t => (Assembly: t.ClrType.Assembly.GetName().Name ?? string.Empty, Schema: t.GetSchema() ?? "public"))
            .Select(x => (Module: Solution.Classify(x.Assembly).Module ?? "BuildingBlocks", x.Schema))
            .GroupBy(x => x.Module)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Schema).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    [Fact]
    public void Nenhum_schema_e_de_dois_modulos()
    {
        var schemas = SchemasByModule();
        schemas.Should().ContainKey("Finance").WhoseValue.Should().Equal("finance");
        schemas.SelectMany(m => m.Value.Select(s => (m.Key, Schema: s))).GroupBy(x => x.Schema).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(x => x.Key))}").Should().BeEmpty("nenhum schema é de dois módulos (ADR 0016)");
    }

    [Fact]
    public void SQL_cru_dos_modulos_so_cita_o_proprio_schema()
    {
        var schemas = SchemasByModule();
        var owned = schemas.SelectMany(m => m.Value).ToHashSet(StringComparer.Ordinal);
        var violations = ModuleSources()
            .SelectMany(s => SchemaReference().Matches(s.Text).Select(m => (s.Module, s.RelativePath, Schema: m.Groups[1].Value)))
            .Where(x => owned.Contains(x.Schema) && !(schemas.TryGetValue(x.Module, out var own) && own.Contains(x.Schema)))
            .Select(x => $"{x.RelativePath} cita o schema {x.Schema}, de outro módulo")
            .ToList();
        violations.Should().BeEmpty("SQL cru não lê nem grava tabela de outro módulo (ADR 0006)");
    }

    [Fact]
    public void Escrita_em_massa_so_nos_arquivos_da_allowlist()
    {
        var found = ModuleSources().Where(s => BulkWrite().IsMatch(s.Text)).Select(s => s.RelativePath).ToList();
        found.Should().NotBeEmpty("a regra precisa enxergar os usos atuais");
        found.Where(f => !BulkWriteAllowlist.ContainsKey(f)).Should().BeEmpty("escrita em massa fura a auditoria: use a entidade rastreada ou IAuditWriter e registre aqui (CA 14)");
    }

    [Fact]
    public void Contracts_nao_referencia_outro_Contracts()
    {
        Rules.ContractsCrossReferences(Solution.Projects).Should().BeEmpty();
        Rules.ContractsCrossReferences([new ProjectInfo("BemAqui.A.Contracts", "A", "Contracts", ["BemAqui.B.Contracts"], [], [])]).Should().ContainSingle("a regra acusa o caso proibido");
    }
}
