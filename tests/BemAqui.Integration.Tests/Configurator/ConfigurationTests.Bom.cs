using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Contracts;
using BemAqui.Configurator.Contracts;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-04a pelo fluxo completo: a aprovação leva a raiz do memorial no <c>ProjectItemCreated</c>, a Produção gera a OS e a aba BOM oferece o memorial validado
/// vigente (com raiz, revisão e hash iguais aos do snapshot do contrato, as duas leituras que a tela compara); a BOM nasce dele. E a regra do CA 13: depois do
/// contrato, mudar resposta "muda o que foi vendido" pede <c>configurator.approve</c> e marca a revisão. Mesmo configurador fictício "Portão sob medida".
/// </summary>
public partial class ConfigurationTests
{
    private const string Boms = "/api/v1/engineering/boms";

    /// <summary>Processa o outbox do tenant até não sobrar mensagem pendente (a Produção gera a OS do equipamento).</summary>
    private async Task DrainOutboxAsync(Tenant t)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        for (var round = 0; round < 40; round++)
        {
            await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
            {
                await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(info);
            }

            if (await WithDbAsync(t, db => db.OutboxMessages.CountAsync(m => m.ProcessedAt == null && m.DeadLetteredAt == null && m.NextAttemptAt <= DateTimeOffset.UtcNow.AddSeconds(1))) == 0)
            {
                return;
            }

            await Task.Delay(250);
        }
    }

    /// <summary>Obra aprovada com um item configurado e validado: o projeto, o item do projeto, a raiz do memorial, o snapshot do item e a OS gerada.</summary>
    private async Task<(Guid Project, Guid ProjectItem, Guid Root, JsonElement Sold, Guid Order)> ApprovedConfiguredAsync(HttpClient owner, Tenant main, Built b)
    {
        await SetGateAsync(owner, "BeforeSend");
        var (quote, itemId, current) = await ConfiguredQuoteAsync(owner, main, b, validate: true);
        var root = await WithDbAsync(main, db => db.Configurations.Where(c => c.QuoteItemId == itemId).Select(c => c.RootId).FirstAsync());
        var (contract, project) = await ApproveOkAsync(owner, quote, current);
        var projectItem = await WithDbAsync(main, db => db.ProjectItems.Where(i => i.ProjectId == project!.Value).Select(i => i.Id).SingleAsync());
        await DrainOutboxAsync(main);
        var order = await WithDbAsync(main, db => db.ProductionOrders.Where(o => o.ProjectItemId == projectItem).Select(o => o.Id).SingleAsync());
        var sold = JsonDocument.Parse(await SnapshotOfAsync(main, contract)).RootElement.GetProperty("items")[0].GetProperty("configuration").Clone();
        return (project!.Value, projectItem, root, sold, order);
    }

    [Fact]
    public async Task Aprovacao_leva_a_raiz_no_evento_e_a_BOM_da_OS_nasce_do_memorial_vendido()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (_, projectItem, root, sold, order) = await ApprovedConfiguredAsync(owner, main, b);

        // CA 4: o evento sai com a raiz do memorial do item.
        var name = IntegrationEventRegistry.NameOf(typeof(ProjectItemCreated));
        var payloads = await WithDbAsync(main, db => db.OutboxMessages.Where(m => m.Type == name).Select(m => m.Payload).ToListAsync());
        payloads.Select(p => JsonSerializer.Deserialize<ProjectItemCreated>(p)!).Single(e => e.ProjectItemId == projectItem).ConfigurationRootId.Should().Be(root);

        // CA 5 e 12: a aba oferece o memorial validado vigente; raiz, revisão e hash são os do snapshot (as duas leituras que a tela compara).
        var view = await JsonAsync(await owner.GetAsync($"{Boms}/orders/{order}"));
        var offer = view.GetProperty("configuration");
        offer.GetProperty("rootId").GetGuid().Should().Be(sold.GetProperty("rootId").GetGuid()).And.Be(root);
        offer.GetProperty("revision").GetInt32().Should().Be(sold.GetProperty("revision").GetInt32());
        offer.GetProperty("validatedHash").GetString().Should().Be(sold.GetProperty("validatedHash").GetString());
        offer.GetProperty("productMismatch").GetBoolean().Should().BeFalse();
        offer.GetProperty("lineCount").GetInt32().Should().Be(3, "perfil, dobradiça (as regras somam no mesmo item) e montante");

        // CA 6: a BOM nasce em rascunho com as linhas do memorial e a revisão exata gravada.
        var created = await owner.SendAsync(Post(Boms, new { productionOrderId = order, copyFromBomId = (Guid?)null, copyFromConfigurationId = offer.GetProperty("configurationId").GetGuid() }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var bom = await JsonAsync(created);
        bom.GetProperty("status").GetString().Should().Be("Draft");
        bom.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("itemId").GetGuid()).Should().BeEquivalentTo([b.Component.Id, b.Hinge.Id, b.Post.Id]);
        bom.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("itemId").GetGuid() == b.Hinge.Id).GetProperty("quantity").GetDecimal().Should().Be(4m);
        bom.GetProperty("configuration").GetProperty("number").GetString().Should().Be(sold.GetProperty("number").GetString());
    }

    [Fact]
    public async Task Depois_do_contrato_mudar_resposta_que_muda_o_que_foi_vendido_pede_aprovar_e_marca_a_revisao()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main, commercialWidth: true);
        var (project, projectItem, root, sold, order) = await ApprovedConfiguredAsync(owner, main, b);

        // Memorial de origem projeto (visita técnica) do mesmo item, validado pelo responsável técnico.
        var saved = await WithScopeAsync(main, sp => sp.GetRequiredService<IProductConfigurations>()
            .SaveAsync(b.Id, new Dictionary<string, JsonElement> { ["largura_mm"] = JsonSerializer.SerializeToElement(1000) }, ConfigurationSource.Project, null, project, projectItem));
        saved.IsSuccess.Should().BeTrue(saved.Error?.Message);
        var approverGroup = await GroupWithAsync(main, "view", "approve", "configure");
        await GrantProjectsViewAsync(main, approverGroup); // CFG-04b CA 12: revisar memorial de projeto pede acesso ao projeto.
        var approver = await ActorAsync(main, Host, approverGroup);
        var configurerGroup = await GroupWithAsync(main, "view", "configure");
        await GrantProjectsViewAsync(main, configurerGroup); // Recalcular memorial de projeto também pede acesso ao projeto (revisão em lote do CFG-04b).
        var configurer = await ActorAsync(main, Host, configurerGroup);
        var memorial = await OkAsync(await approver.GetAsync($"{Memorials}/{saved.Value.ConfigurationId}"));
        memorial = await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(memorial), notes = "Visita técnica." }));
        var revised = await approver.SendAsync(Post($"{Memorials}/{Id(memorial)}/revise", new { version = Version(memorial) }));
        revised.StatusCode.Should().Be(HttpStatusCode.Created, await revised.Content.ReadAsStringAsync());
        var next = await JsonAsync(revised);

        // CA 13: só com configure, mudar a largura (marcada "muda o que foi vendido") é 403 e nada muda; a altura (não marcada) passa.
        object Body(JsonElement m, decimal width, decimal height) => new { version = Version(m), answers = new Dictionary<string, object> { ["largura_mm"] = width, ["altura_mm"] = height }, discardAdjustments = false };
        var refused = await configurer.PostAsJsonAsync($"{Memorials}/{Id(next)}/recalculate", Body(next, 1500m, 2100m));
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be("forbidden");
        next = await OkAsync(await configurer.PostAsJsonAsync($"{Memorials}/{Id(next)}/recalculate", Body(next, 1000m, 2200m)));
        next.GetProperty("commercialChanged").GetBoolean().Should().BeFalse();

        // Com approve, muda e a revisão fica marcada; validada, a aba BOM mostra o chip e o vigente já não é o vendido (raiz e revisão).
        next = await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(next)}/recalculate", Body(next, 1500m, 2200m)));
        next.GetProperty("commercialChanged").GetBoolean().Should().BeTrue();
        next = await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(next)}/validate", new { version = Version(next), notes = "Largura medida na obra." }));
        var offer = (await JsonAsync(await owner.GetAsync($"{Boms}/orders/{order}"))).GetProperty("configuration");
        offer.GetProperty("configurationId").GetGuid().Should().Be(Id(next));
        offer.GetProperty("commercialChanged").GetBoolean().Should().BeTrue();
        offer.GetProperty("rootId").GetGuid().Should().NotBe(sold.GetProperty("rootId").GetGuid());
        offer.GetProperty("rootId").GetGuid().Should().NotBe(root);

        // I-1: a marca persiste na revisão seguinte, mesmo sem mudar resposta comercial (a oferta continua dizendo que o vendido mudou).
        var again = await JsonAsync(await approver.SendAsync(Post($"{Memorials}/{Id(next)}/revise", new { version = Version(next) })));
        again.GetProperty("commercialChanged").GetBoolean().Should().BeTrue("a revisão herda a marca da anterior");
        again = await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(again)}/recalculate", Body(again, 1500m, 2200m)));
        again.GetProperty("commercialChanged").GetBoolean().Should().BeTrue("recalcular sem mudança comercial não apaga a marca");
        await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(again)}/validate", new { version = Version(again), notes = "Sem mudança comercial." }));
        offer = (await JsonAsync(await owner.GetAsync($"{Boms}/orders/{order}"))).GetProperty("configuration");
        offer.GetProperty("configurationId").GetGuid().Should().Be(Id(again));
        offer.GetProperty("commercialChanged").GetBoolean().Should().BeTrue();

        // O contrato não muda (o aditivo é da CFG-04b).
        var contract = await WithDbAsync(main, db => db.Projects.Where(p => p.Id == project).Select(p => p.ContractId).SingleAsync());
        JsonDocument.Parse(await SnapshotOfAsync(main, contract)).RootElement.GetProperty("items")[0].GetProperty("configuration").GetProperty("revision").GetInt32()
            .Should().Be(sold.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task Raiz_nova_pelo_projeto_com_resposta_comercial_diferente_do_vendido_nasce_marcada()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main, commercialWidth: true);
        var (project, projectItem, _, _, _) = await ApprovedConfiguredAsync(owner, main, b);
        var approver = await ActorAsync(main, Host, await GroupWithAsync(main, "view", "approve", "configure"));

        async Task<ValidatedMemorial?> ValidatedProjectRootAsync(int width)
        {
            var saved = await WithScopeAsync(main, sp => sp.GetRequiredService<IProductConfigurations>()
                .SaveAsync(b.Id, new Dictionary<string, JsonElement> { ["largura_mm"] = JsonSerializer.SerializeToElement(width) }, ConfigurationSource.Project, null, project, projectItem));
            saved.IsSuccess.Should().BeTrue(saved.Error?.Message);
            var memorial = await OkAsync(await approver.GetAsync($"{Memorials}/{saved.Value.ConfigurationId}"));
            await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(memorial), notes = "Visita técnica." }));
            return await WithScopeAsync(main, sp => sp.GetRequiredService<IProductConfigurations>().ValidatedForProjectItemAsync(projectItem));
        }

        // Mesma largura do vendido (1000): nasce sem marca. Largura diferente (1500): a nova raiz nasce marcada e a oferta da BOM mostra o chip (CA 13).
        (await ValidatedProjectRootAsync(1000))!.CommercialChanged.Should().BeFalse();
        (await ValidatedProjectRootAsync(1500))!.CommercialChanged.Should().BeTrue();
    }
}
