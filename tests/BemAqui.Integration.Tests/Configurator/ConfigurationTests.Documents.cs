using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Configurator.Contracts;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-03d: a especificação do memorial no PDF do orçamento e do contrato, o snapshot com o memorial vendido, o vínculo com o projeto na aprovação (e o job que
/// refaz o pendente), a falha fechada com o módulo desligado, o IDOR do vínculo e o memorial de origem projeto. Mesmo configurador fictício "Portão sob medida".
/// </summary>
public partial class ConfigurationTests
{
    private static readonly Regex AnySpace = new(@"\s+", RegexOptions.Compiled);

    private static async Task<string> PdfTextOfAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        return AnySpace.Replace(string.Join(" ", document.GetPages().Select(p => p.Text)), string.Empty);
    }

    private static async Task SetGateAsync(HttpClient owner, string mode)
    {
        var parameters = await JsonAsync(await owner.GetAsync("/api/v1/commercial/parameters"));
        var saved = await owner.PutAsJsonAsync("/api/v1/commercial/parameters", new { defaultPct = (decimal?)null, validityDays = parameters.GetProperty("validityDays").GetInt32(), configurationGate = mode });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    /// <summary>Orçamento com um item configurado (1.000 mm), preço, marco único e, se pedido, o memorial validado por quem tem 2FA recente; enviado.</summary>
    private async Task<(Guid Quote, Guid Item, JsonElement Current)> ConfiguredQuoteAsync(HttpClient owner, Tenant t, Built b, bool validate, bool send = true, decimal width = 1000m)
    {
        var (quote, detail) = await NewQuoteAsync(owner);
        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), width));
        var itemId = ItemOf(applied).GetProperty("id").GetGuid();
        var priced = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}", new { kind = "Equipment", itemId = b.Finished.Id, description = "Portão", quantity = 1m, unitPrice = 1000m, resetPrice = false, version = Version(applied) });
        priced.StatusCode.Should().Be(HttpStatusCode.OK, await priced.Content.ReadAsStringAsync());
        var conditions = await owner.PutAsJsonAsync($"{Quotes}/{quote}/conditions", new
        {
            milestones = new object[] { new { description = "Sinal", percent = 100m, trigger = "Event", triggerEvent = "Signature", dueDate = (string?)null, daysAfterEvent = 0 } },
            validUntil = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), version = Version(await JsonAsync(priced)),
        });
        conditions.StatusCode.Should().Be(HttpStatusCode.OK, await conditions.Content.ReadAsStringAsync());
        if (validate)
        {
            await ValidateMemorialOfAsync(t, itemId);
        }

        var current = await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}"));
        if (send)
        {
            var sent = await owner.PostAsJsonAsync($"{Quotes}/{quote}/send", new { version = Version(current) });
            sent.StatusCode.Should().Be(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
            current = await JsonAsync(sent);
        }

        return (quote, itemId, current);
    }

    private async Task ValidateMemorialOfAsync(Tenant t, Guid itemId)
    {
        var approver = await GroupWithAsync(t, "view", "approve", "configure");
        var fresh = await ActorAsync(t, t == tenant ? Host : Other, groupId: approver);
        var memorial = await OkAsync(await fresh.GetAsync($"{Memorials}/{await CurrentMemorialAsync(t, itemId)}"));
        await OkAsync(await fresh.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(memorial), notes = "Conferido." }));
    }

    private static async Task<(Guid Contract, Guid? Project)> ApproveOkAsync(HttpClient owner, Guid quote, JsonElement current)
    {
        var account = (await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}/approval"))).GetProperty("suggestedRevenueAccountId").GetGuid();
        var approved = await owner.SendAsync(Post($"{Quotes}/{quote}/approve", new { signedAt = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), revenueAccountId = account, version = Version(current) }));
        approved.StatusCode.Should().Be(HttpStatusCode.Created, await approved.Content.ReadAsStringAsync());
        var body = await JsonAsync(approved);
        return (body.GetProperty("contractId").GetGuid(), body.TryGetProperty("projectId", out var p) && p.ValueKind == JsonValueKind.String ? p.GetGuid() : null);
    }

    private Task<string> SnapshotOfAsync(Tenant t, Guid contract) => WithDbAsync(t, db => db.Contracts.Where(c => c.Id == contract).Select(c => c.Snapshot).SingleAsync());

    [Fact]
    public async Task PDF_do_orcamento_leva_o_bloco_sujeito_a_validacao_e_depois_validado_sem_custo_nem_material()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        await SetGateAsync(owner, "BeforeBom");
        var (quote, itemId, _) = await ConfiguredQuoteAsync(owner, main, b, validate: false, send: false);

        // CA 3 a 6: o memorial aplicado (sugestão) vira o bloco, com "(estimado)", a nota das estimativas, os avisos de validação e o aviso de responsabilidade.
        var text = await PdfTextOfAsync(owner, $"{Quotes}/{quote}/pdf");
        text.Should().Contain("Especificaçãotécnica").And.Contain("Largura:1000mm").And.Contain("Altura:2100mm(estimado)").And.Contain("Área:2000");
        text.Should().Contain("1medidaéestimativaeserá confirmadanavisitatécnica:Altura.".Replace(" ", string.Empty));
        text.Should().Contain("Especificaçãosujeitaàvalidaçãotécnica").And.Contain("Preçosujeitoàvalidaçãotécnica");
        text.Should().Contain(AnySpace.Replace(BemAqui.Configurator.Application.ConfiguratorRules.DefaultNotice, string.Empty));
        // CA 6: nunca a lista de materiais, constante, custo nem explicação.
        text.Should().NotContain(AnySpace.Replace(b.Component.Code, string.Empty)).And.NotContain(AnySpace.Replace(b.Hinge.Code, string.Empty)).And.NotContain(AnySpace.Replace(b.Post.Code, string.Empty))
            .And.NotContainAny("Folga", "Perfildoportão", "Dobradiça", "Montantedoportão", "Custo", "custo", "fórmula", "Margem");

        // Validado: os dois avisos somem e o bloco diz quem validou.
        await ValidateMemorialOfAsync(main, itemId);
        var validated = await PdfTextOfAsync(owner, $"{Quotes}/{quote}/pdf");
        validated.Should().Contain("Especificaçãotécnica").And.Contain("Validadopor").And.NotContain("Preçosujeitoàvalidação").And.NotContain("Especificaçãosujeitaàvalidação");
        validated.Should().Contain("Altura:2100mm(estimado)", "o estimado continua marcado depois de validar");
    }

    [Fact]
    public async Task Aprovacao_congela_o_memorial_vendido_vincula_o_projeto_e_o_PDF_do_contrato_sai_do_snapshot()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        await SetGateAsync(owner, "BeforeSend");
        var (quote, itemId, current) = await ConfiguredQuoteAsync(owner, main, b, validate: true);
        var memorialBefore = await WithDbAsync(main, db => db.Configurations.Where(c => c.QuoteItemId == itemId).Select(c => new { c.RootId, c.Revision, c.ResultHash, c.ValidatedHash, c.Number }).SingleAsync());

        var (contract, project) = await ApproveOkAsync(owner, quote, current);
        project.Should().NotBeNull();

        // CA 9: a chave "configuration" do item do snapshot.
        var snapshot = await SnapshotOfAsync(main, contract);
        using var doc = JsonDocument.Parse(snapshot);
        var configuration = doc.RootElement.GetProperty("items")[0].GetProperty("configuration");
        configuration.GetProperty("rootId").GetGuid().Should().Be(memorialBefore.RootId);
        configuration.GetProperty("number").GetString().Should().Be(memorialBefore.Number);
        configuration.GetProperty("revision").GetInt32().Should().Be(memorialBefore.Revision);
        configuration.GetProperty("resultHash").GetString().Should().Be(memorialBefore.ResultHash);
        configuration.GetProperty("validatedHash").GetString().Should().Be(memorialBefore.ValidatedHash);
        configuration.GetProperty("validated").GetBoolean().Should().BeTrue();
        configuration.GetProperty("specification").EnumerateArray().Select(l => l.GetProperty("label").GetString()).Should().Contain(["Largura", "Altura", "Área"]);
        configuration.GetProperty("specification").EnumerateArray().Single(l => l.GetProperty("label").GetString() == "Altura").GetProperty("estimated").GetBoolean().Should().BeTrue();
        snapshot.Should().NotContain("costs\":[{\"costType\":\"Material\",\"description\":\"Memorial", "o snapshot da especificação não carrega linha de material dela");

        // CA 14: o vínculo foi gravado na mesma transação (memorial e item do projeto).
        var linked = await WithDbAsync(main, async db => new
        {
            Memorial = await db.Configurations.Where(c => c.QuoteItemId == itemId).Select(c => new { c.ProjectId, c.ProjectItemId }).SingleAsync(),
            Items = await db.ProjectItems.Where(i => i.ProjectId == project!.Value).ToListAsync(),
        });
        var projectItem = linked.Items.Single();
        linked.Memorial.ProjectId.Should().Be(project);
        linked.Memorial.ProjectItemId.Should().Be(projectItem.Id);
        projectItem.ConfigurationRootId.Should().Be(memorialBefore.RootId);
        projectItem.ConfigurationLinkedAt.Should().NotBeNull();

        // CA 17: o contrato do projeto traz a raiz para a CFG-04a.
        var infos = await WithScopeAsync(main, sp => sp.GetRequiredService<IProjects>().ItemsAsync(project!.Value));
        infos.Single().ConfigurationRootId.Should().Be(memorialBefore.RootId);

        // LGPD: o validador gravado no snapshot sai na exportação do titular e o plano de anonimização declara que nome e registro ficam.
        var validatorName = configuration.GetProperty("validatedByName").GetString()!;
        validatorName.Should().Contain(" ", "a busca pelo titular exige o nome completo");
        await WithScopeAsync(main, async sp =>
        {
            var provider = sp.GetServices<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider>().OfType<CommercialPersonalDataProvider>().Single();
            var subject = new BemAqui.BuildingBlocks.Privacy.PersonalDataSubject(BemAqui.SharedKernel.PersonalDataSubjectKind.User, Guid.NewGuid(), validatorName, []);
            var export = await provider.ExportAsync(new BemAqui.BuildingBlocks.Privacy.PersonalDataExportContext(subject, "LGPD-CFG", new HashSet<string>()));
            export!.Blocks.Single(b2 => b2.Source == "commercial.contracts.snapshot").Records.Should().Contain(r => r.Fields.Any(f => f.Name == "Número" && f.Value != null));
            var plan = await provider.PlanAnonymizationAsync(new BemAqui.BuildingBlocks.Privacy.PersonalDataAnonymizationContext(subject, "LGPD-CFG",
                DateOnly.FromDateTime(DateTime.UtcNow), BemAqui.BuildingBlocks.Privacy.PersonalDataRetention.Defaults, new Dictionary<string, DateOnly>()));
            plan!.Items.Should().Contain(i => i.Source == "commercial.contracts.snapshot" && i.Action == BemAqui.BuildingBlocks.Privacy.AnonymizationAction.Keep && i.Count >= 1);
            return true;
        });

        // CA 10: o memorial muda depois da aprovação (aqui direto no banco: pela API o orçamento aprovado já não deixa revisar); o snapshot não muda.
        await WithDbAsync(main, db => db.Configurations.Where(c => c.QuoteItemId == itemId).ExecuteUpdateAsync(c => c.SetProperty(x => x.Specification, "[]").SetProperty(x => x.ResultHash, "mudou")));
        (await SnapshotOfAsync(main, contract)).Should().Be(snapshot);

        // CA 11 e 13: o PDF do contrato sai do snapshot; a leitura pela API traz a chave também para quem não vê custo.
        var contractText = await PdfTextOfAsync(owner, $"/api/v1/contracts/{contract}/pdf");
        contractText.Should().Contain("Especificaçãotécnica").And.Contain("Largura:1000mm").And.Contain("Altura:2100mm(estimado)").And.Contain("Validadopor");
        contractText.Should().NotContain(AnySpace.Replace(b.Component.Code, string.Empty)).And.NotContainAny("Folga", "Custo", "custo", "Margem");
        (await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contract}"))).GetProperty("snapshot").GetProperty("items")[0].TryGetProperty("configuration", out _).Should().BeTrue();

        // O PDF do orçamento aprovado também sai do que foi congelado.
        (await PdfTextOfAsync(owner, $"{Quotes}/{quote}/pdf")).Should().Contain("Especificaçãotécnica").And.Contain("Validadopor");
    }

    [Fact]
    public async Task Sem_memorial_o_snapshot_e_o_PDF_do_contrato_ficam_como_antes()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (quote, detail) = await NewQuoteAsync(owner);
        var created = await owner.PostAsJsonAsync($"{Quotes}/{quote}/items", new { kind = "Equipment", itemId = (Guid?)null, description = "Elevador comum", quantity = 1m, unitPrice = 5000m, resetPrice = false, version = Version(detail) });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var withItem = await JsonAsync(created);
        var conditions = await owner.PutAsJsonAsync($"{Quotes}/{quote}/conditions", new
        {
            milestones = new object[] { new { description = "Sinal", percent = 100m, trigger = "Event", triggerEvent = "Signature", dueDate = (string?)null, daysAfterEvent = 0 } },
            validUntil = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), version = Version(withItem),
        });
        conditions.StatusCode.Should().Be(HttpStatusCode.OK, await conditions.Content.ReadAsStringAsync());
        var sent = await owner.PostAsJsonAsync($"{Quotes}/{quote}/send", new { version = Version(await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}"))) });
        sent.StatusCode.Should().Be(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());

        (await PdfTextOfAsync(owner, $"{Quotes}/{quote}/pdf")).Should().NotContain("Especificaçãotécnica").And.NotContain("validaçãotécnica");
        var (contract, project) = await ApproveOkAsync(owner, quote, await JsonAsync(sent));
        var snapshot = await SnapshotOfAsync(main, contract);
        snapshot.Should().NotContain("configuration", "CA 1: sem memorial a chave nem existe (snapshot idêntico ao de hoje)");
        (await PdfTextOfAsync(owner, $"/api/v1/contracts/{contract}/pdf")).Should().NotContain("Especificaçãotécnica");
        (await WithDbAsync(main, db => db.ProjectItems.Where(i => i.ProjectId == project!.Value).Select(i => new { i.ConfigurationRootId, i.ConfigurationLinkedAt }).SingleAsync()))
            .Should().Be(new { ConfigurationRootId = (Guid?)null, ConfigurationLinkedAt = (DateTimeOffset?)null });
    }

    [Fact]
    public async Task Vinculo_recusado_pelo_Configurador_desfaz_a_aprovacao_e_o_contrato_confere_a_origem()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        await SetGateAsync(owner, "BeforeBom");
        var (quoteA, itemA, currentA) = await ConfiguredQuoteAsync(owner, main, b, validate: false);
        var (_, itemB, _) = await ConfiguredQuoteAsync(owner, main, b, validate: false, send: false);
        var rootB = await WithDbAsync(main, db => db.Configurations.Where(c => c.QuoteItemId == itemB).Select(c => c.RootId).SingleAsync());

        // CA 15: o item A aponta para a raiz do item B (origem gravada diferente): o contrato recusa e a aprovação inteira desfaz.
        await WithDbAsync(main, db => db.Database.ExecuteSqlAsync($"UPDATE commercial.quote_items SET configuration_root_id = {rootB} WHERE id = {itemA}"));
        var account = (await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteA}/approval"))).GetProperty("suggestedRevenueAccountId").GetGuid();
        var refused = await owner.SendAsync(Post($"{Quotes}/{quoteA}/approve", new
        {
            signedAt = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), revenueAccountId = account, version = Version(currentA),
        }));
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadAsStringAsync()).Should().Contain("O item 1 tem um memorial que não pode ser ligado ao projeto");
        (await WithDbAsync(main, db => db.Quotes.Where(q => q.Id == quoteA).Select(q => q.Status).SingleAsync())).ToString().Should().Be("Sent");
        (await WithDbAsync(main, async db => (await db.Contracts.CountAsync(c => c.QuoteId == quoteA), await db.Projects.CountAsync(p => db.Contracts.Any(c => c.Id == p.ContractId && c.QuoteId == quoteA)))))
            .Should().Be((0, 0));
        (await WithDbAsync(main, db => db.Configurations.CountAsync(c => c.ProjectId != null && (c.QuoteItemId == itemA || c.QuoteItemId == itemB)))).Should().Be(0);

        // O contrato, direto: o id de memorial de outro item nunca acha o memorial (IDOR) e nada é gravado.
        await WithScopeAsync(main, async sp =>
        {
            var contract = sp.GetRequiredService<IProductConfigurations>();
            var attach = await contract.AttachProjectAsync(rootB, itemA, Guid.NewGuid(), Guid.NewGuid());
            attach.Error!.Code.Should().Be("validation");
            attach.Error.Fields!.Keys.Should().Contain("quoteItemId");
            (await contract.AttachProjectAsync(rootB, itemB, Guid.Empty, Guid.NewGuid())).Error!.Code.Should().Be("validation");
            return true;
        });
    }

    [Fact]
    public async Task Modulo_desligado_usa_a_copia_do_item_nunca_validada_e_o_job_refaz_o_vinculo_quando_o_modulo_volta()
    {
        var (_, other) = await TenantsAsync();
        var owner = await ActorAsync(other, Other);
        var b = await BuildReleasedAsync(owner, other);
        await SetGateAsync(owner, "BeforeBom");
        var (quote, itemId, current) = await ConfiguredQuoteAsync(owner, other, b, validate: true);
        var root = await WithDbAsync(other, db => db.Configurations.Where(c => c.QuoteItemId == itemId).Select(c => c.RootId).SingleAsync());
        (await WithDbAsync(other, db => db.QuoteItems.Where(i => i.Id == itemId).Select(i => i.ConfigurationSpec).SingleAsync())).Should().NotBeNull("a cópia sem custo fica no item ao aplicar");

        async Task Release(bool on)
        {
            await using var scope = tenancy.Factory.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(other.Id, [new ModuleReleaseChange("configurator", on)], null, null)).IsSuccess.Should().BeTrue();
            tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }

        await Release(false);
        try
        {
            // Falha fechada: a cópia nunca conta como validada, mesmo com o memorial validado na fonte.
            var offText = await PdfTextOfAsync(owner, $"{Quotes}/{quote}/pdf");
            offText.Should().Contain("Especificaçãotécnica").And.Contain("Largura:1000mm").And.Contain("Preçosujeitoàvalidaçãotécnica").And.NotContain("Validadopor");

            // CA 16: com a trava "Só antes da BOM" a aprovação segue; o snapshot leva a especificação já gravada no item e o vínculo fica pendente.
            var (contract, project) = await ApproveOkAsync(owner, quote, current);
            var snapshot = await SnapshotOfAsync(other, contract);
            using var doc = JsonDocument.Parse(snapshot);
            var configuration = doc.RootElement.GetProperty("items")[0].GetProperty("configuration");
            configuration.GetProperty("rootId").GetGuid().Should().Be(root);
            configuration.GetProperty("validated").GetBoolean().Should().BeFalse();
            configuration.TryGetProperty("validatedHash", out var vh).Should().BeTrue();
            vh.ValueKind.Should().Be(JsonValueKind.Null, "a trava permitiu aprovar sem validar: o hash validado não é inventado");
            (await PdfTextOfAsync(owner, $"/api/v1/contracts/{contract}/pdf")).Should().Contain("Especificaçãotécnica").And.Contain("Especificaçãosujeitaàvalidaçãotécnica");
            var pending = await WithDbAsync(other, db => db.ProjectItems.Where(i => i.ProjectId == project!.Value).Select(i => new { i.Id, i.ConfigurationRootId, i.ConfigurationLinkedAt }).SingleAsync());
            pending.ConfigurationRootId.Should().Be(root);
            pending.ConfigurationLinkedAt.Should().BeNull();
            (await WithDbAsync(other, db => db.Configurations.CountAsync(c => c.RootId == root && c.ProjectId != null))).Should().Be(0);

            // O módulo volta: o job do tenant grava o projeto e o item no memorial.
            await Release(true);
            var linked = await WithScopeAsync(other, sp => sp.GetRequiredService<ConfigurationProjectLinker>().RetryAsync());
            linked.Should().Be(1);
            (await WithDbAsync(other, db => db.Configurations.Where(c => c.RootId == root).Select(c => new { c.ProjectId, c.ProjectItemId }).SingleAsync())).Should().Be(new { ProjectId = project, ProjectItemId = (Guid?)pending.Id });
            (await WithDbAsync(other, db => db.ProjectItems.Where(i => i.Id == pending.Id).Select(i => i.ConfigurationLinkedAt).SingleAsync())).Should().NotBeNull();
            (await WithScopeAsync(other, sp => sp.GetRequiredService<ConfigurationProjectLinker>().RetryAsync())).Should().Be(0, "idempotente: sem pendente, nada a fazer");
        }
        finally
        {
            await Release(true);
        }
    }

    [Fact]
    public async Task Job_do_vinculo_nao_trava_em_item_que_nunca_vincula_conta_tentativas_e_para_no_teto()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        await SetGateAsync(owner, "BeforeSend");
        var (stuckQuote, _, stuckCurrent) = await ConfiguredQuoteAsync(owner, main, b, validate: true);
        var (_, stuckProject) = await ApproveOkAsync(owner, stuckQuote, stuckCurrent);
        var (goodQuote, _, goodCurrent) = await ConfiguredQuoteAsync(owner, main, b, validate: true);
        var (_, goodProject) = await ApproveOkAsync(owner, goodQuote, goodCurrent);
        var stuck = await WithDbAsync(main, db => db.ProjectItems.Where(i => i.ProjectId == stuckProject!.Value).Select(i => i.Id).SingleAsync());
        var good = await WithDbAsync(main, db => db.ProjectItems.Where(i => i.ProjectId == goodProject!.Value).Select(i => i.Id).SingleAsync());

        // O item "preso" aponta para uma raiz que o Configurador não conhece (recusa sempre); o outro está só sem a data de vínculo (idempotente).
        await WithDbAsync(main, db => db.ProjectItems.Where(i => i.Id == stuck).ExecuteUpdateAsync(i => i.SetProperty(x => x.ConfigurationRootId, Guid.NewGuid()).SetProperty(x => x.ConfigurationLinkedAt, (DateTimeOffset?)null)));
        await WithDbAsync(main, db => db.ProjectItems.Where(i => i.Id == good).ExecuteUpdateAsync(i => i.SetProperty(x => x.ConfigurationLinkedAt, (DateTimeOffset?)null)));

        (await WithScopeAsync(main, sp => sp.GetRequiredService<ConfigurationProjectLinker>().RetryAsync())).Should().BeGreaterThanOrEqualTo(1, "o item bom vincula mesmo com o preso na fila");
        (await WithDbAsync(main, db => db.ProjectItems.Where(i => i.Id == good).Select(i => i.ConfigurationLinkedAt).SingleAsync())).Should().NotBeNull();
        var afterFirst = await WithDbAsync(main, db => db.ProjectItems.Where(i => i.Id == stuck).Select(i => new { i.ConfigurationLinkAttempts, i.ConfigurationLinkRefusal, i.ConfigurationLinkedAt }).SingleAsync());
        afterFirst.ConfigurationLinkAttempts.Should().Be(1);
        afterFirst.ConfigurationLinkRefusal.Should().NotBeNullOrEmpty();
        afterFirst.ConfigurationLinkedAt.Should().BeNull();

        for (var i = 1; i < ConfigurationProjectLinker.MaxAttempts + 3; i++)
        {
            await WithScopeAsync(main, sp => sp.GetRequiredService<ConfigurationProjectLinker>().RetryAsync());
        }

        (await WithDbAsync(main, db => db.ProjectItems.Where(i => i.Id == stuck).Select(i => i.ConfigurationLinkAttempts).SingleAsync())).Should().Be(ConfigurationProjectLinker.MaxAttempts, "no teto o job para de tentar");
    }

    [Fact]
    public async Task Memorial_de_projeto_so_nasce_para_item_de_projeto_que_existe_e_o_contrato_nao_acha_de_outro_item()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        await SetGateAsync(owner, "BeforeSend");
        var (quote, itemId, current) = await ConfiguredQuoteAsync(owner, main, b, validate: true);
        var (_, project) = await ApproveOkAsync(owner, quote, current);
        var projectItem = await WithDbAsync(main, db => db.ProjectItems.Where(i => i.ProjectId == project!.Value).Select(i => i.Id).SingleAsync());
        var answers = new Dictionary<string, JsonElement> { ["largura_mm"] = JsonSerializer.SerializeToElement(1200) };
        var (otherQuote, _, otherCurrent) = await ConfiguredQuoteAsync(owner, main, b, validate: true);
        var (_, otherProject) = await ApproveOkAsync(owner, otherQuote, otherCurrent);

        await WithScopeAsync(main, async sp =>
        {
            var contract = sp.GetRequiredService<IProductConfigurations>();
            // O item do projeto tem de ser daquele projeto: item de outro projeto e ids soltos são 422 no mesmo campo (sem dizer qual não existe).
            foreach (var (p, i) in new (Guid? P, Guid? I)[] { (otherProject, projectItem), (project, Guid.NewGuid()), (Guid.NewGuid(), projectItem), (null, projectItem), (project, null) })
            {
                var refused = await contract.SaveAsync(b.Id, answers, ConfigurationSource.Project, null, p, i);
                refused.Error!.Code.Should().Be("validation");
                refused.Error.Fields!.Keys.Should().Contain("projectItemId");
            }

            (await contract.SaveAsync(b.Id, answers, ConfigurationSource.Project, itemId, project, projectItem)).Error!.Fields!.Keys.Should().Contain("quoteItemId");
            (await contract.SaveAsync(b.Id, answers, ConfigurationSource.Quote, itemId, project, projectItem)).Error!.Fields!.Keys.Should().Contain("projectId");

            var saved = await contract.SaveAsync(b.Id, answers, ConfigurationSource.Project, null, project, projectItem);
            saved.IsSuccess.Should().BeTrue(saved.Error?.Message);
            var root = saved.Value.RootId!.Value;
            (await contract.GetForProjectItemAsync(root, projectItem)).Should().NotBeNull();
            (await contract.GetForProjectItemAsync(root, Guid.NewGuid())).Should().BeNull("a origem gravada manda, não o id passado");
            (await contract.GetAsync(root, itemId)).Should().BeNull("memorial de projeto não sai pela origem do orçamento");
            return true;
        });
        (await WithDbAsync(main, db => db.Configurations.CountAsync(c => c.Origin == BemAqui.Configurator.Domain.Memorials.ConfigurationOrigin.Project && c.ProjectItemId == projectItem))).Should().Be(1, "só o salvamento válido gravou");

        // Projeto encerrado ou cancelado não recebe memorial novo.
        foreach (var status in new[] { BemAqui.Commercial.Domain.ProjectStatus.Closed, BemAqui.Commercial.Domain.ProjectStatus.Cancelled })
        {
            await WithDbAsync(main, db => db.Projects.Where(p => p.Id == project!.Value).ExecuteUpdateAsync(p => p.SetProperty(x => x.Status, status)));
            var refused = await WithScopeAsync(main, sp => sp.GetRequiredService<IProductConfigurations>().SaveAsync(b.Id, answers, ConfigurationSource.Project, null, project, projectItem));
            refused.Error!.Fields!.Keys.Should().Contain("projectItemId", status.ToString());
        }

        await WithDbAsync(main, db => db.Projects.Where(p => p.Id == project!.Value).ExecuteUpdateAsync(p => p.SetProperty(x => x.Status, BemAqui.Commercial.Domain.ProjectStatus.InProgress)));
    }
}
