using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-13: mapa de contas do aplicativo parceiro, pelo serviço (as rotas que recebem linhas chegam com INT-08a, INT-14a e INT-09a). Banco real; a guarda do
/// <c>clientId</c> é trocada por uma que sempre vê o aplicativo, porque o que se prova aqui é a regra do mapa, não a visibilidade (INT-06b).
/// </summary>
public class PartnerAccountMapTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private static int _code = 10;

    private sealed class AlwaysVisible : IPartnerAppAccess
    {
        public Task<AppDefinition?> FindVisibleAsync(string? clientId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AppDefinition?>(clientId is null || clientId.StartsWith("oculto", StringComparison.Ordinal) ? null : new AppDefinition { ClientId = clientId, Name = "Parceiro", RequiredModule = "partner_apps", Status = AppStatus.Homologated, Notifications = null!, SettingsPath = "/x" });
    }

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private static string NewApp() => "mapa-" + Guid.NewGuid().ToString("N")[..8];

    private static PartnerAccountMapService Service(AsyncServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<IFinanceDb>(), new AlwaysVisible(), new PartnerAccountPendingStore(scope.ServiceProvider.GetRequiredService<IFinanceDb>(), TimeProvider.System),
            scope.ServiceProvider.GetRequiredService<ICurrentUser>(), TimeProvider.System);

    private static async Task<Guid> AccountAsync(IFinanceDb db, DreGroup group, AccountType type = AccountType.Revenue, bool active = true)
    {
        var account = new Account { Code = "9.9." + Interlocked.Increment(ref _code), Name = "Conta " + group, Type = type, DreGroup = group, IsActive = active };
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account.Id;
    }

    private static async Task<Guid> CenterAsync(IFinanceDb db)
    {
        var center = new CostCenter { Code = "9.8." + Interlocked.Increment(ref _code), Name = "Centro" };
        db.CostCenters.Add(center);
        await db.SaveChangesAsync();
        return center.Id;
    }

    private static async Task<Guid> BankAsync(IFinanceDb db, bool active = true)
    {
        var bank = new BankAccount { Name = "Conta " + Guid.NewGuid().ToString("N")[..6], Kind = BankAccountKind.Cash, IsActive = active };
        db.BankAccounts.Add(bank);
        await db.SaveChangesAsync();
        return bank.Id;
    }

    [Fact]
    public async Task Categoria_vale_antes_do_tipo_e_o_tipo_vale_sem_mapa_da_categoria()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        var byType = await AccountAsync(db, DreGroup.GrossRevenue);
        var byCategory = await AccountAsync(db, DreGroup.GrossRevenue);
        var center = await CenterAsync(db);
        (await service.SetDefaultCostCenterAsync(app, new PartnerDefaultCostCenterInput(center))).IsSuccess.Should().BeTrue();
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, byType, null))).IsSuccess.Should().BeTrue();
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", "agencias", byCategory, null))).IsSuccess.Should().BeTrue();

        var result = await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", "agencias"), new(PartnerMapPath.Closing, "receita", "marketplace"), new(PartnerMapPath.Closing, "receita", null)]);

        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        result.Value.Select(l => l.AccountId).Should().Equal(byCategory, byType, byType);
        result.Value.Should().OnlyContain(l => l.CostCenterId == center);
    }

    [Fact]
    public async Task Linha_sem_mapa_falha_com_as_chaves_e_vira_pendente_ate_ser_mapeada()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        (await service.SetDefaultCostCenterAsync(app, new PartnerDefaultCostCenterInput(await CenterAsync(db)))).IsSuccess.Should().BeTrue();

        var result = await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "taxa", "gateway_x")]);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("account_mapping_missing");
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.Data!["keys"].Should().BeEquivalentTo(new[] { new MissingMapKey("closing", "taxa", "gateway_x") });

        var view = (await service.GetAsync(app)).Value;
        view.Rows.Should().Contain(r => r.Path == PartnerMapPath.Closing && r.LineType == "taxa" && r.Category == "gateway_x" && r.Status == PartnerMapStatus.Pending && r.PendingSince != null);

        var account = await AccountAsync(db, DreGroup.OperatingExpenses, AccountType.Expense);
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "taxa", null, account, null))).IsSuccess.Should().BeTrue();
        (await service.GetAsync(app)).Value.Rows.Should().NotContain(r => r.Status == PartnerMapStatus.Pending);
        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "taxa", "gateway_x")])).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Sem_centro_de_custo_padrao_a_resolucao_recusa()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        var account = await AccountAsync(db, DreGroup.OutsideDre, AccountType.Liability);
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Settlement, "repasse_terceiros", null, account, null))).IsSuccess.Should().BeTrue();

        var result = await service.ResolveLinesAsync(app, [new(PartnerMapPath.Settlement, "repasse_terceiros", null)]);
        result.Error!.Code.Should().Be("account_mapping_missing");
        result.Error.Data!["defaultCostCenter"].Should().Be(true);

        var center = await CenterAsync(db);
        (await service.SetDefaultCostCenterAsync(app, new PartnerDefaultCostCenterInput(center))).IsSuccess.Should().BeTrue();
        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Settlement, "repasse_terceiros", null)])).Value.Single().CostCenterId.Should().Be(center);
        (await service.DefaultCostCenterAsync(app)).Should().Be(center);
    }

    [Fact]
    public async Task Cada_caminho_so_aceita_o_seu_grupo_de_conta()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        var result = await AccountAsync(db, DreGroup.GrossRevenue);
        var outside = await AccountAsync(db, DreGroup.OutsideDre, AccountType.Liability);

        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Settlement, "recebimento", null, result, null))).Error!.Code.Should().Be("validation");
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, outside, null))).Error!.Code.Should().Be("validation");
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Settlement, "recebimento", null, outside, null))).IsSuccess.Should().BeTrue();
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, result, null))).IsSuccess.Should().BeTrue();
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Receivable, "receita_propria", null, outside, null))).IsSuccess.Should().BeTrue();
        // Tipo que não é do caminho.
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Settlement, "receita", null, outside, null))).Error!.Code.Should().Be("validation");
        // Categoria fora do formato.
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", "Com Espaço", result, null))).Error!.Code.Should().Be("validation");
    }

    [Fact]
    public async Task Mesma_categoria_em_conta_de_resultado_no_Titulo_e_no_Fechamento_pede_confirmacao()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        var revenueA = await AccountAsync(db, DreGroup.GrossRevenue);
        var revenueB = await AccountAsync(db, DreGroup.GrossRevenue);
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", "saas", revenueA, null))).IsSuccess.Should().BeTrue();

        var refused = await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Receivable, "receita_propria", "saas", revenueB, null));

        refused.Error!.Code.Should().Be(PartnerAccountMapService.DoubleCountCode);
        (await service.GetAsync(app)).Value.Rows.Should().NotContain(r => r.Path == PartnerMapPath.Receivable && r.Id != null);

        var confirmed = await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Receivable, "receita_propria", "saas", revenueB, null, ConfirmDoubleCount: true));
        confirmed.IsSuccess.Should().BeTrue();
        confirmed.Value.DoubleCounts.Should().ContainSingle(d => d.Category == "saas");
    }

    [Fact]
    public async Task Chave_de_conta_sem_conta_falha_e_depois_de_ligada_resolve()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();

        var missing = await service.ResolveAccountKeysAsync(app, ["bank_main", "gateway"]);
        missing.Error!.Code.Should().Be("unknown_account_key");
        missing.Error.Data!["accountKeys"].Should().BeEquivalentTo(new[] { "bank_main", "gateway" });
        (await service.GetAsync(app)).Value.AccountKeys.Should().OnlyContain(k => k.BankAccountId == null && k.PendingSince != null);

        var bank = await BankAsync(db);
        (await service.SaveAccountKeyAsync(app, new PartnerAccountKeyInput("bank_main", bank))).IsSuccess.Should().BeTrue();
        (await service.ResolveAccountKeysAsync(app, ["bank_main"])).Value["bank_main"].Should().Be(bank);
        (await service.ResolveAccountKeysAsync(app, ["bank_main", "gateway"])).Error!.Data!["accountKeys"].Should().BeEquivalentTo(new[] { "gateway" });

        var inactive = await BankAsync(db, active: false);
        (await service.SaveAccountKeyAsync(app, new PartnerAccountKeyInput("gateway", inactive))).Error!.Code.Should().Be("validation");
        (await service.SaveAccountKeyAsync(app, new PartnerAccountKeyInput("Gateway X", bank))).Error!.Code.Should().Be("validation");
    }

    [Fact]
    public async Task Mudar_o_mapa_nao_altera_o_que_ja_foi_resolvido_e_vale_para_o_que_vem_depois()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        (await service.SetDefaultCostCenterAsync(app, new PartnerDefaultCostCenterInput(await CenterAsync(db)))).IsSuccess.Should().BeTrue();
        var first = await AccountAsync(db, DreGroup.GrossRevenue);
        var second = await AccountAsync(db, DreGroup.GrossRevenue);
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, first, null))).IsSuccess.Should().BeTrue();
        var before = (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", null)])).Value;

        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, second, null))).IsSuccess.Should().BeTrue();

        before.Single().AccountId.Should().Be(first);
        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", null)])).Value.Single().AccountId.Should().Be(second);
    }

    [Fact]
    public async Task Conta_do_mapa_inativada_deixa_de_resolver()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        (await service.SetDefaultCostCenterAsync(app, new PartnerDefaultCostCenterInput(await CenterAsync(db)))).IsSuccess.Should().BeTrue();
        var id = await AccountAsync(db, DreGroup.GrossRevenue);
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, id, null))).IsSuccess.Should().BeTrue();

        (await db.Accounts.SingleAsync(a => a.Id == id)).IsActive = false;
        await db.SaveChangesAsync();

        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", null)])).Error!.Code.Should().Be("account_mapping_missing");
        (await service.GetAsync(app)).Value.Rows.Single(r => r.Id != null).AccountInactive.Should().BeTrue();
    }

    [Fact]
    public async Task Sugestao_do_plano_padrao_fica_a_confirmar_ate_marcar_como_conferido()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        // O plano padrão já é semeado no tenant (seed_key único): usa a conta 1.9 que existe e só cria se o tenant não a tiver.
        if (!await db.Accounts.IgnoreQueryFilters().AnyAsync(x => x.SeedKey == "1.9"))
        {
            db.Accounts.Add(new Account { Code = "9.7." + Interlocked.Increment(ref _code), Name = "Receitas a classificar", Type = AccountType.Revenue, DreGroup = DreGroup.GrossRevenue, SeedKey = "1.9" });
            await db.SaveChangesAsync();
        }

        var view = (await service.GetAsync(app)).Value;
        view.Rows.Should().Contain(r => r.Path == PartnerMapPath.Closing && r.LineType == "receita" && r.Status == PartnerMapStatus.Proposal);
        view.Rows.Where(r => r.Path != PartnerMapPath.Closing).Should().OnlyContain(r => r.Status == PartnerMapStatus.Empty);
        // Proposta não salva não vale para o aplicativo.
        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", null)])).Error!.Code.Should().Be("account_mapping_missing");

        var used = (await service.UseSuggestionAsync(app)).Value;
        used.NeedsConfirmation.Should().BeTrue();
        used.Rows.Should().Contain(r => r.LineType == "receita" && r.Status == PartnerMapStatus.Suggested);

        var confirmed = (await service.ConfirmAsync(app)).Value;
        confirmed.NeedsConfirmation.Should().BeFalse();
        confirmed.ConfirmedAt.Should().NotBeNull();
        confirmed.Rows.Should().Contain(r => r.LineType == "receita" && r.Status == PartnerMapStatus.Mapped);
    }

    [Fact]
    public async Task Aplicativo_nao_visivel_responde_404_igual_e_o_mapa_e_por_aplicativo()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var one = NewApp();
        var other = NewApp();
        var account = await AccountAsync(db, DreGroup.GrossRevenue);
        (await service.SaveRuleAsync(one, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, account, null))).IsSuccess.Should().BeTrue();

        (await service.GetAsync("oculto-1")).Error.Should().Be(PartnerAppErrors.NotFound);
        (await service.SaveRuleAsync("oculto-1", new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, account, null))).Error.Should().Be(PartnerAppErrors.NotFound);
        (await service.GetAsync(other)).Value.Rows.Should().NotContain(r => r.Id != null);
        (await service.ResolveLinesAsync(other, [new(PartnerMapPath.Closing, "receita", null)])).Error!.Code.Should().Be("account_mapping_missing");
    }

    [Fact]
    public async Task Categoria_ou_tipo_invalido_da_422_e_nao_grava_pendencia()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();

        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", "Categoria Inválida!")])).Error!.Code.Should().Be("validation");
        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "recebimento", null)])).Error!.Code.Should().Be("validation");
        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", new string('a', 41))])).Error!.Code.Should().Be("validation");
        (await service.ResolveLinesAsync(app, Enumerable.Range(0, 501).Select(_ => new PartnerLineKey(PartnerMapPath.Closing, "receita", null)).ToList())).Error!.Code.Should().Be("validation");
        (await service.ResolveAccountKeysAsync(app, ["<script>alert(1)</script>"])).Error!.Message.Should().NotContain("script");
        (await service.ResolveAccountKeysAsync(app, Enumerable.Range(0, 51).Select(i => "k" + i).ToList())).Error!.Code.Should().Be("validation");

        (await db.PartnerAccountPending.AsNoTracking().CountAsync(p => p.ClientId == app)).Should().Be(0);
    }

    [Fact]
    public async Task Pendencias_tem_teto_de_200_por_aplicativo_e_as_existentes_so_atualizam_a_data()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        for (var batch = 0; batch < 5; batch++)
        {
            var lines = Enumerable.Range(batch * 50, 50).Select(i => new PartnerLineKey(PartnerMapPath.Closing, "taxa", "c" + i)).ToList();
            (await service.ResolveLinesAsync(app, lines)).Error!.Code.Should().Be("account_mapping_missing");
        }

        (await db.PartnerAccountPending.AsNoTracking().CountAsync(p => p.ClientId == app)).Should().Be(PartnerAccountPendingStore.MaxPerApp);
        var before = (await db.PartnerAccountPending.AsNoTracking().FirstAsync(p => p.ClientId == app && p.Category == "c0")).LastSeenAt;

        await Task.Delay(20);
        await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "taxa", "c0"), new(PartnerMapPath.Closing, "taxa", "c999")]);

        (await db.PartnerAccountPending.AsNoTracking().CountAsync(p => p.ClientId == app)).Should().Be(PartnerAccountPendingStore.MaxPerApp);
        (await db.PartnerAccountPending.AsNoTracking().AnyAsync(p => p.ClientId == app && p.Category == "c999")).Should().BeFalse();
        (await db.PartnerAccountPending.AsNoTracking().FirstAsync(p => p.ClientId == app && p.Category == "c0")).LastSeenAt.Should().BeAfter(before);
    }

    [Fact]
    public async Task Falha_do_Resolve_nao_grava_o_que_o_chamador_deixou_rastreado()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var code = "9.6." + Interlocked.Increment(ref _code);
        db.CostCenters.Add(new CostCenter { Code = code, Name = "Do chamador" });

        (await service.ResolveLinesAsync(NewApp(), [new(PartnerMapPath.Closing, "taxa", null)])).IsFailure.Should().BeTrue();

        db.ChangeTracker.Entries<CostCenter>().Should().Contain(e => e.State == EntityState.Added && e.Entity.Code == code);
        await using var other = await ScopeAsync();
        (await other.ServiceProvider.GetRequiredService<IFinanceDb>().CostCenters.AnyAsync(c => c.Code == code)).Should().BeFalse("o chamador ainda não gravou");
    }

    [Fact]
    public async Task Centro_de_custo_da_regra_inativado_vira_faltante_sem_cair_no_padrao()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        var defaultCenter = await CenterAsync(db);
        var ruleCenter = await CenterAsync(db);
        var account = await AccountAsync(db, DreGroup.GrossRevenue);
        (await service.SetDefaultCostCenterAsync(app, new PartnerDefaultCostCenterInput(defaultCenter))).IsSuccess.Should().BeTrue();
        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Closing, "receita", null, account, ruleCenter))).IsSuccess.Should().BeTrue();
        (await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", null)])).Value.Single().CostCenterId.Should().Be(ruleCenter);

        (await db.CostCenters.SingleAsync(c => c.Id == ruleCenter)).IsActive = false;
        await db.SaveChangesAsync();

        var result = await service.ResolveLinesAsync(app, [new(PartnerMapPath.Closing, "receita", null)]);
        result.Error!.Code.Should().Be("account_mapping_missing");
        result.Error.Data!["keys"].Should().BeEquivalentTo(new[] { new MissingMapKey("closing", "receita", null) });
        (await service.GetAsync(app)).Value.Rows.Single(r => r.Id != null).CostCenterInactive.Should().BeTrue();
    }

    [Fact]
    public async Task Titulo_so_aceita_conta_de_receita_ou_Fora_da_DRE()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var app = NewApp();
        var expense = await AccountAsync(db, DreGroup.OperatingExpenses, AccountType.Expense);

        (await service.SaveRuleAsync(app, new PartnerMapRuleInput(PartnerMapPath.Receivable, "receita_propria", null, expense, null))).Error!.Code.Should().Be("validation");
    }

    [Fact]
    public async Task Conta_ligada_a_uma_chave_nao_e_excluida_mas_o_saldo_inicial_continua_editavel()
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var service = Service(scope);
        var banks = scope.ServiceProvider.GetRequiredService<BankAccountService>();
        var bank = await BankAsync(db);
        var linked = await BankAsync(db);
        (await service.SaveAccountKeyAsync(NewApp(), new PartnerAccountKeyInput("bank_main", linked))).IsSuccess.Should().BeTrue();

        var edit = await banks.UpdateAsync(linked, new BankAccountInput("Conta ligada", BankAccountKind.Cash, null, null, null, 150m, new DateOnly(2026, 1, 1)));
        edit.IsSuccess.Should().BeTrue(edit.Error?.Message);

        var blocked = await banks.DeleteAsync(linked);
        blocked.Error!.Code.Should().Be("bank_account_in_use");
        (await banks.DeleteAsync(bank)).IsSuccess.Should().BeTrue();
    }
}
