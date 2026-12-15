using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Configurator;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Production.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// CFG-06: o roteiro da OS pelo memorial validado. Configurador fictício liberado pela API com regras de roteiro (M sai abaixo de 2.000 mm, C leva largura/1.000
/// horas, a qualidade Q tem "Quando entra" falso e não sai, e uma regra da letra Z que o roteiro não tem); o memorial validado entra direto no banco, ligado à
/// revisão liberada. Cobre a OS existente ("Aplicar o roteiro do memorial", CA 9), a OS gerada depois do memorial (CA 6), o aviso de letra ausente (CA 10),
/// a regressão (CA 11) e o contrato (CA 12). Classe própria: liga e desliga o módulo <c>configurator</c> do tenant.
/// </summary>
public sealed class FabricationMemorialRoutingTests(TenancyFixture tenancy) : FabricationTestBase(tenancy), IClassFixture<TenancyFixture>
{
    private const string Configurators = "/api/v1/configurator/configurators";

    private async Task SetConfiguratorAsync(bool released)
    {
        await using (var scope = Tenancy.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(Tenancy.TenantA.Id, [new ModuleReleaseChange("configurator", released)], null, null))
                .IsSuccess.Should().BeTrue();
        }

        Tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private static object Part(string kind, object parameters) => new { ruleKind = kind, ruleKindVersion = 1, ruleParams = parameters };

    private static object Free(string formula) => Part("Free", new { formula });

    /// <summary>Configurador liberado com regras de roteiro; devolve o id e a revisão liberada.</summary>
    private static async Task<(Guid Id, Guid Revision)> ConfiguratorAsync(HttpClient owner, Guid product, Guid material, bool withRules = true)
    {
        var created = await owner.SendAsync(Post(Configurators, new { code = "RT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Grade sob medida", description = (string?)null, responsibilityNotice = (string?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        var (id, draft) = (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
        var url = $"{Configurators}/{id}/revisions/{draft}";
        var view = await JsonAsync(await owner.GetAsync(url));
        var body = new
        {
            version = view.GetProperty("version").GetUInt32(),
            definition = new
            {
                schemaVersion = 1,
                questions = new[]
                {
                    new
                    {
                        id = (Guid?)null, key = "largura_mm", label = "Largura", kind = "Decimal", unitLabel = "mm", isRequired = true, min = 500m, max = 6000m, options = (object?)null,
                        defaultValue = "1000", groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
                    },
                },
                constants = Array.Empty<object>(),
                productRule = Part("FixedItem", new { item = new { item = product } }),
                lines = new[] { new { id = (Guid?)null, item = Part("FixedItem", new { item = new { item = material } }), quantity = Part("Fixed", new { quantity = 1 }), when = (object?)null, scrapPct = (decimal?)null } },
                scenarios = new[] { CaseSupport.Scenario(("largura_mm", "3000")) },
                routingRules = !withRules ? Array.Empty<object>() : new object[]
                {
                    new { id = (Guid?)null, code = "M", stepLabel = "Montagem", when = Free("largura_mm >= 2000"), hours = (object?)null },
                    new { id = (Guid?)null, code = "C", stepLabel = "Corte", when = (object?)null, hours = Free("largura_mm / 1000") },
                    new { id = (Guid?)null, code = "Q", stepLabel = "Qualidade", when = Free("FALSO"), hours = (object?)null },
                    new { id = (Guid?)null, code = "Z", stepLabel = "Pintura", when = (object?)null, hours = Part("Fixed", new { quantity = 2 }) },
                },
                routingReference = withRules ? new { routingTemplateId = (Guid?)null, label = "Roteiro de referência" } : null,
            },
            tables = Array.Empty<object>(),
            removedTableIds = Array.Empty<Guid>(),
        };
        var saved = await owner.PutAsJsonAsync(url, body);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var savedView = await JsonAsync(saved);

        // CA 2: as regras ficam na definição (versão 2 do documento), com id estável, a fórmula gerada no servidor e o hash novo.
        var rules = savedView.GetProperty("definition").GetProperty("routingRules").EnumerateArray().ToList();
        if (withRules)
        {
            savedView.GetProperty("definition").GetProperty("schemaVersion").GetInt32().Should().Be(2);
            rules.Should().HaveCount(4);
            rules.Should().OnlyContain(r => r.GetProperty("id").GetGuid() != Guid.Empty);
            rules[3].GetProperty("hours").GetProperty("formula").GetString().Should().NotBeNullOrWhiteSpace();
        }
        else
        {
            savedView.GetProperty("definition").GetProperty("schemaVersion").GetInt32().Should().Be(1, "sem regras de roteiro o documento fica na versão 1");
            rules.Should().BeEmpty();
        }

        var promoted = await CaseSupport.PromoteFirstAsync(owner, url, savedView);
        var released = await owner.PostAsJsonAsync($"{url}/release", new { version = promoted });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        return (id, draft);
    }

    /// <summary>Memorial validado ligado ao item do projeto, calculado com a revisão liberada e a largura dada (gravado direto, como a aprovação deixaria).</summary>
    private async Task<Configuration> MemorialAsync(Guid project, Guid projectItem, Guid configurator, Guid revision, Guid product, decimal width, Guid validatedBy, bool validate = true)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        var now = DateTimeOffset.UtcNow;
        var memorial = new Configuration
        {
            RootId = Guid.CreateVersion7(), Number = "CFG-2026-" + Random.Shared.Next(100000, 999999), Revision = 0, ConfiguratorId = configurator, Origin = ConfigurationOrigin.Quote,
            QuoteItemId = Guid.NewGuid(), ProjectId = project, ProjectItemId = projectItem, CreatedAt = now,
        };
        memorial.ApplyCalculation(new MemorialCalculation(revision, 1, "def", 1, [new AnswerDoc("largura_mm", InputKind.Number, width.ToString(System.Globalization.CultureInfo.InvariantCulture))], [],
            "[]", "[]", "{}", "[]", 0, product, PendingKind.None, null, [], false, "result"), now, null);
        memorial.Recount([]);
        db.Configurations.Add(memorial);
        await db.SaveChangesAsync();
        if (validate)
        {
            memorial.Validate("hash-" + memorial.Id.ToString("N")[..8], null, null, now, validatedBy);
            await db.SaveChangesAsync();
        }

        return memorial;
    }

    private async Task<List<ProductionOrderStep>> StepsAsync(Guid order) =>
        await WithDbAsync(db => db.ProductionOrderSteps.AsNoTracking().Where(s => s.OrderId == order).OrderBy(s => s.Sequence).ToListAsync());

    [Fact]
    public async Task OS_existente_recebe_o_roteiro_do_memorial_com_previa_e_a_OS_gerada_depois_ja_nasce_ajustada()
    {
        await SetConfiguratorAsync(true);
        var (ownerId, owner) = await ActorAsync(Group.OwnerSeedKey, recentTwoFactor: true);
        var product = await ProductAsync("Grade sob medida");
        var material = await MaterialAsync("Barra chata roteiro");
        var (configurator, revision) = await ConfiguratorAsync(owner, product, material);
        var (_, order, _, _) = await BomOrderAsync(quantity: 1m, product: product);
        var os = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == order));
        (await StepsAsync(order)).Select(s => s.Code).Should().Equal("C", "M", "Q");

        // CA 11: sem memorial, a faixa não aparece e não há ação.
        var none = await JsonAsync(await owner.GetAsync($"{Base}/{order}/memorial-routing"));
        none.GetProperty("applied").GetBoolean().Should().BeFalse();
        none.GetProperty("canApply").GetBoolean().Should().BeFalse();

        var memorial = await MemorialAsync(os.ProjectId, os.ProjectItemId!.Value, configurator, revision, product, 1500m, ownerId);

        // CA 9: a OS que já existia e não começou oferece "Aplicar o roteiro do memorial" com a prévia.
        var offer = await JsonAsync(await owner.GetAsync($"{Base}/{order}/memorial-routing"));
        offer.GetProperty("canApply").GetBoolean().Should().BeTrue();
        var preview = offer.GetProperty("preview");
        preview.GetProperty("removed").EnumerateArray().Select(r => r.GetProperty("code").GetString()).Should().Equal("M");
        preview.GetProperty("changed").EnumerateArray().Single().GetProperty("to").GetDecimal().Should().Be(1.5m);
        preview.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().Contain(w => w!.Contains("Etapa Q", StringComparison.Ordinal))
            .And.Contain(w => w!.Contains("não tem a etapa Z", StringComparison.Ordinal));

        var version = (await JsonAsync(await owner.GetAsync($"{Base}/{order}"))).GetProperty("version").GetUInt32();
        var applied = await owner.PostAsJsonAsync($"{Base}/{order}/memorial-routing", new { version });
        applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        var steps = await StepsAsync(order);
        steps.Select(s => s.Code).Should().Equal("C", "Q");
        steps.Select(s => s.Sequence).Should().Equal(1, 2);
        steps[0].StandardHours.Should().Be(1.5m);
        steps[1].StandardHours.Should().Be(0.5m, "a qualidade fica com as horas do roteiro");
        var stored = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == order));
        stored.RoutingFromConfigurationRootId.Should().Be(memorial.RootId);
        stored.RoutingConfigurationRevision.Should().Be(0);

        // CA 8: a faixa mostra o memorial e o que mudou; a ação some depois de aplicada.
        var band = await JsonAsync(await owner.GetAsync($"{Base}/{order}/memorial-routing"));
        band.GetProperty("applied").GetBoolean().Should().BeTrue();
        band.GetProperty("label").GetString().Should().Be($"{memorial.Number}, rev. 0");
        band.GetProperty("canApply").GetBoolean().Should().BeFalse();

        // CA 10: quem edita o configurador recebe o aviso da letra que o roteiro não tem.
        var notices = await WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.Type == "configurator.routing_step_missing" && n.UserId == ownerId).Select(n => n.Title).ToListAsync());
        notices.Should().Contain(t => t.Contains("não tem a etapa Z", StringComparison.Ordinal) && t.Contains("Grade sob medida", StringComparison.Ordinal));

        // CA 6: cancelada a OS, a nova OS do item (pelo "Gerar OS") já nasce com o roteiro do memorial.
        version = (await JsonAsync(await owner.GetAsync($"{Base}/{order}"))).GetProperty("version").GetUInt32();
        (await owner.PostAsJsonAsync($"{Base}/{order}/cancel", new { reason = "Refazer pelo memorial", version })).StatusCode.Should().Be(HttpStatusCode.OK);
        var generated = await owner.SendAsync(Post(Base, new { projectItemId = os.ProjectItemId }));
        generated.StatusCode.Should().Be(HttpStatusCode.Created, await generated.Content.ReadAsStringAsync());
        var newOrder = (await JsonAsync(generated)).GetProperty("id").GetGuid();
        (await StepsAsync(newOrder)).Select(s => (s.Code, s.StandardHours)).Should().Equal(("C", 1.5m), ("Q", 0.5m));
        (await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == newOrder))).RoutingFromConfigurationRootId.Should().Be(memorial.RootId);

        // CA 12: o contrato não confia no item passado (item sem memorial: nulo) e ignora letra que não está nas etapas enviadas.
        await using (var scope = await ScopeAsync())
        {
            var contract = scope.ServiceProvider.GetRequiredService<IConfigurationRouting>();
            (await contract.RoutingAsync(Guid.NewGuid(), [new RoutingStepInput("C", 1m, false, false)])).Should().BeNull();
            var forged = await contract.RoutingAsync(os.ProjectItemId!.Value, [new RoutingStepInput("X", 1m, false, false), new RoutingStepInput("C", 1m, false, false)]);
            forged!.Steps.Select(s => s.Code).Should().Equal("X", "C");
            forged.Steps[0].Hours.Should().Be(1m);
            forged.MissingCodes.Should().BeEquivalentTo(["M", "Q", "Z"]);
        }

        // CA 11: com o módulo desligado, o contrato responde vazio.
        await SetConfiguratorAsync(false);
        await using (var scope = await ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<IConfigurationRouting>().RoutingAsync(os.ProjectItemId!.Value, [new RoutingStepInput("C", 1m, false, false)])).Should().BeNull();
        }
    }

    /// <summary>OS de fabricação (C, M, Q) de um produto novo, com o configurador liberado; o memorial é de quem chama.</summary>
    private async Task<(Guid OwnerId, HttpClient Owner, Guid Order, ProductionOrder Os, Guid Product, Guid Configurator, Guid Revision)> SetupAsync(bool withRules = true)
    {
        await SetConfiguratorAsync(true);
        var (ownerId, owner) = await ActorAsync(Group.OwnerSeedKey, recentTwoFactor: true);
        var product = await ProductAsync(Unique("Grade roteiro"));
        var material = await MaterialAsync(Unique("Barra roteiro"));
        var (configurator, revision) = await ConfiguratorAsync(owner, product, material, withRules);
        var (_, order, _, _) = await BomOrderAsync(quantity: 1m, product: product);
        var os = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == order));
        return (ownerId, owner, order, os, product, configurator, revision);
    }

    private static async Task<uint> VersionOfAsync(HttpClient client, Guid order) => (await JsonAsync(await client.GetAsync($"{Base}/{order}"))).GetProperty("version").GetUInt32();

    [Fact]
    public async Task OS_iniciada_nao_oferece_nem_aplica_e_quem_so_ve_nao_aplica()
    {
        var (ownerId, owner, order, os, product, configurator, revision) = await SetupAsync();
        await MemorialAsync(os.ProjectId, os.ProjectItemId!.Value, configurator, revision, product, 1500m, ownerId);

        // Quem só vê a produção: a faixa abre, a ação não (403 antes de qualquer regra).
        var (_, viewer) = await ActorAsync("production:view");
        (await viewer.GetAsync($"{Base}/{order}/memorial-routing")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.PostAsJsonAsync($"{Base}/{order}/memorial-routing", new { version = await VersionOfAsync(owner, order) })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StepsAsync(order)).Select(s => s.Code).Should().Equal("C", "M", "Q");

        // OS com etapa em andamento: sem ação na faixa e o POST responde 409.
        await MarkStepAsync(order, 1, ProductionStepStatus.InProgress);
        (await JsonAsync(await owner.GetAsync($"{Base}/{order}/memorial-routing"))).GetProperty("canApply").GetBoolean().Should().BeFalse();
        var refused = await owner.PostAsJsonAsync($"{Base}/{order}/memorial-routing", new { version = await VersionOfAsync(owner, order) });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(refused)).Should().Be("production_order_started");
        (await StepsAsync(order)).Select(s => s.Code).Should().Equal("C", "M", "Q");
    }

    [Fact]
    public async Task Aplicar_de_novo_com_o_mesmo_memorial_responde_409_memorial_routing_unchanged()
    {
        var (ownerId, owner, order, os, product, configurator, revision) = await SetupAsync();
        await MemorialAsync(os.ProjectId, os.ProjectItemId!.Value, configurator, revision, product, 1500m, ownerId);
        var first = await owner.PostAsJsonAsync($"{Base}/{order}/memorial-routing", new { version = await VersionOfAsync(owner, order) });
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());

        var again = await owner.PostAsJsonAsync($"{Base}/{order}/memorial-routing", new { version = await VersionOfAsync(owner, order) });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(again)).Should().Be("memorial_routing_unchanged");
        (await StepsAsync(order)).Select(s => s.Code).Should().Equal("C", "Q");
    }

    [Fact]
    public async Task Caminho_automatico_o_evento_do_item_gera_a_OS_ja_com_o_roteiro_do_memorial_e_avisa_a_letra_ausente()
    {
        var (ownerId, owner, order, os, product, configurator, revision) = await SetupAsync();
        var memorial = await MemorialAsync(os.ProjectId, os.ProjectItemId!.Value, configurator, revision, product, 1500m, ownerId);

        // A OS que o evento já tinha criado é cancelada; a reentrega do evento do item gera a nova, agora com o memorial validado.
        (await owner.PostAsJsonAsync($"{Base}/{order}/cancel", new { reason = "Refazer pelo evento", version = await VersionOfAsync(owner, order) })).StatusCode.Should().Be(HttpStatusCode.OK);
        await PublishRawAsync(Payload(os.ProjectId, os.ProjectItemId!.Value, product, 1m, "\"Kind\":\"Equipment\",\"IsOnboarding\":false"));
        await DrainAsync();

        var created = (await OrderOfAsync(os.ProjectItemId!.Value))!;
        created.Id.Should().NotBe(order);
        created.RoutingFromConfigurationRootId.Should().Be(memorial.RootId);
        (await StepsAsync(created.Id)).Select(s => (s.Code, s.StandardHours)).Should().Equal(("C", 1.5m), ("Q", 0.5m));
        var notices = await WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.Type == "configurator.routing_step_missing" && n.UserId == ownerId).Select(n => n.Title).ToListAsync());
        notices.Should().Contain(t => t.Contains("não tem a etapa Z", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Regressao_memorial_nao_validado_ou_configurador_sem_regras_de_roteiro_deixam_o_roteiro_como_hoje()
    {
        // Memorial ainda não validado: nada a aplicar.
        var (ownerId, owner, order, os, product, configurator, revision) = await SetupAsync();
        await MemorialAsync(os.ProjectId, os.ProjectItemId!.Value, configurator, revision, product, 1500m, ownerId, validate: false);
        var band = await JsonAsync(await owner.GetAsync($"{Base}/{order}/memorial-routing"));
        band.GetProperty("applied").GetBoolean().Should().BeFalse();
        band.GetProperty("canApply").GetBoolean().Should().BeFalse();
        var refused = await owner.PostAsJsonAsync($"{Base}/{order}/memorial-routing", new { version = await VersionOfAsync(owner, order) });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(refused)).Should().Be("memorial_routing_unavailable");
        (await StepsAsync(order)).Select(s => (s.Code, s.StandardHours)).Should().Equal(("C", 1m), ("M", 2m), ("Q", 0.5m));

        // Configurador sem regras de roteiro (documento na versão 1), memorial validado: o roteiro segue o de hoje.
        var (ownerId2, owner2, order2, os2, product2, configurator2, revision2) = await SetupAsync(withRules: false);
        await MemorialAsync(os2.ProjectId, os2.ProjectItemId!.Value, configurator2, revision2, product2, 1500m, ownerId2);
        var band2 = await JsonAsync(await owner2.GetAsync($"{Base}/{order2}/memorial-routing"));
        band2.GetProperty("applied").GetBoolean().Should().BeFalse();
        band2.GetProperty("canApply").GetBoolean().Should().BeFalse();
        var refused2 = await owner2.PostAsJsonAsync($"{Base}/{order2}/memorial-routing", new { version = await VersionOfAsync(owner2, order2) });
        refused2.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(refused2)).Should().Be("memorial_routing_unavailable");
        (await StepsAsync(order2)).Select(s => (s.Code, s.StandardHours)).Should().Equal(("C", 1m), ("M", 2m), ("Q", 0.5m));
    }
}
