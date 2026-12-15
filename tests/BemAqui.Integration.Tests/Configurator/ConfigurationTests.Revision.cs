using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Contracts;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-04b pelo fluxo completo: revisar o memorial vendido depois da visita técnica (a partir do projeto), comparar com o vendido, o evento
/// <c>ConfigurationRevised</c>, o aviso e o bloco "Especificação" do projeto, sem nunca mexer no contrato, no snapshot nem criar aditivo. Configurador fictício "Portão sob medida".
/// </summary>
public partial class ConfigurationTests
{
    private async Task GrantProjectsViewAsync(Tenant t, Guid groupId)
    {
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync((await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!);
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        db.GroupModules.Add(new GroupModule { GroupId = groupId, ModuleCode = "projects", Enabled = true });
        db.GroupPermissions.Add(new GroupGrant { GroupId = groupId, ModuleCode = "projects", Action = "view" });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Revisar_depois_da_visita_compara_com_o_vendido_emite_o_evento_e_nao_mexe_no_contrato()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main, commercialWidth: true);
        var (project, projectItem, root, sold, _) = await ApprovedConfiguredAsync(owner, main, b);
        var contract = await WithDbAsync(main, db => db.Projects.Where(p => p.Id == project).Select(p => p.ContractId).SingleAsync());
        var snapshotBefore = await SnapshotOfAsync(main, contract);
        var milestonesBefore = await WithDbAsync(main, db => db.ContractMilestones.CountAsync(m => m.ContractId == contract));

        // CA 1 e 12: o memorial vendido (de orçamento, já com projeto) deixa de ser travado por "orçamento não está em rascunho" e a revisão nasce na mesma raiz.
        var validated = await WithDbAsync(main, db => db.Configurations.Where(c => c.RootId == root && c.Status == BemAqui.Configurator.Domain.Memorials.ConfigurationStatus.Validated).Select(c => c.Id).SingleAsync());
        var current = await OkAsync(await owner.GetAsync($"{Memorials}/{validated}"));
        var revised = await owner.SendAsync(Post($"{Memorials}/{validated}/revise", new { version = Version(current) }));
        revised.StatusCode.Should().Be(HttpStatusCode.Created, await revised.Content.ReadAsStringAsync());
        var next = await JsonAsync(revised);
        next.GetProperty("rootId").GetGuid().Should().Be(root);
        next.GetProperty("revision").GetInt32().Should().Be(sold.GetProperty("revision").GetInt32() + 1);
        next.GetProperty("projectItemId").GetGuid().Should().Be(projectItem);

        // A medida marcada "muda o que foi vendido" muda na visita; a altura (de Engenharia) também.
        object Body(JsonElement m, decimal width, decimal height) => new { version = Version(m), answers = new Dictionary<string, object> { ["largura_mm"] = width, ["altura_mm"] = height }, discardAdjustments = false };
        next = await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(next)}/recalculate", Body(next, 1500m, 2200m)));
        next.GetProperty("commercialChanged").GetBoolean().Should().BeTrue();

        // CA 2, 4 e 5: lado a lado com o vendido (a revisão do snapshot) e com a anterior; só as mudanças, e a que muda o vendido vem separada.
        var vsSold = await OkAsync(await owner.GetAsync($"{Memorials}/{Id(next)}/compare?revision={sold.GetProperty("revision").GetInt32()}"));
        vsSold.GetProperty("commercialChanged").GetBoolean().Should().BeTrue();
        vsSold.GetProperty("commercialChanges").EnumerateArray().Select(c => c.GetProperty("key").GetString()).Should().Contain("largura_mm");
        vsSold.GetProperty("cause").GetString().Should().Be("answers", "as regras são as mesmas e só as respostas mudaram");
        vsSold.GetProperty("rulesChanged").GetBoolean().Should().BeFalse();
        vsSold.GetProperty("answers").EnumerateArray().Select(c => c.GetProperty("key").GetString()).Should().Contain(["largura_mm", "altura_mm"]);
        vsSold.GetProperty("lines").GetArrayLength().Should().BeGreaterThan(0, "as medidas novas mudam a quantidade de material");
        var vsPrevious = await OkAsync(await owner.GetAsync($"{Memorials}/{Id(next)}/compare"));
        vsPrevious.GetProperty("againstRevision").GetInt32().Should().Be(sold.GetProperty("revision").GetInt32());
        (await owner.GetAsync($"{Memorials}/{Id(next)}/compare?revision=99")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // CA 3: validar substitui a anterior e o evento sai com a marca comercial, a revisão e o projeto.
        await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(next)}/validate", new { version = Version(next), notes = "Medidas da visita técnica." }));
        var name = IntegrationEventRegistry.NameOf(typeof(ConfigurationRevised));
        var payloads = await WithDbAsync(main, db => db.OutboxMessages.Where(m => m.Type == name).Select(m => m.Payload).ToListAsync());
        var raised = payloads.Select(p => JsonSerializer.Deserialize<ConfigurationRevised>(p)!).Single(e => e.ConfigurationId == Id(next));
        raised.RootId.Should().Be(root);
        raised.PreviousId.Should().Be(validated);
        raised.CommercialChanged.Should().BeTrue();
        raised.ProjectId.Should().Be(project);
        raised.ProjectItemId.Should().Be(projectItem);
        var superseded = await WithDbAsync(main, db => db.Configurations.Where(c => c.Id == validated).Select(c => c.Status).SingleAsync());
        superseded.Should().Be(BemAqui.Configurator.Domain.Memorials.ConfigurationStatus.Superseded);

        // CA 7: o consumidor avisa o gerente do projeto (se houver), e o bloco do projeto mostra o aditivo pendente e a revisão do vendido; o projeto lê só o que é dele.
        await DrainOutboxAsync(main);
        var manager = await WithDbAsync(main, db => db.Projects.Where(p => p.Id == project).Select(p => p.ManagerUserId).SingleAsync());
        if (manager is { } user)
        {
            (await WithDbAsync(main, db => db.Notifications.CountAsync(n => n.UserId == user && n.Type == "memorial-changed-sold"))).Should().Be(1);
        }

        var block = await OkAsync(await owner.GetAsync($"/api/v1/projects/{project}/specification"));
        block.GetProperty("amendmentPending").GetBoolean().Should().BeTrue();
        block.GetProperty("canRevise").GetBoolean().Should().BeTrue();
        var item = block.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("configurationId").GetGuid().Should().Be(Id(next));
        item.GetProperty("soldRevision").GetInt32().Should().Be(sold.GetProperty("revision").GetInt32());
        item.GetProperty("sameRoot").GetBoolean().Should().BeTrue();

        // CA 6: o contrato, o snapshot e os marcos ficam como estavam, e nenhum aditivo nasce sozinho.
        (await SnapshotOfAsync(main, contract)).Should().Be(snapshotBefore);
        (await WithDbAsync(main, db => db.ContractMilestones.CountAsync(m => m.ContractId == contract))).Should().Be(milestonesBefore);
        (await WithDbAsync(main, db => db.ContractAmendments.CountAsync(a => a.ContractId == contract))).Should().Be(0);
    }

    [Fact]
    public async Task Revisao_que_so_muda_engenharia_nao_marca_o_vendido_e_revisar_pede_acesso_ao_projeto()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main, commercialWidth: true);
        var (project, _, root, _, _) = await ApprovedConfiguredAsync(owner, main, b);
        var validated = await WithDbAsync(main, db => db.Configurations.Where(c => c.RootId == root && c.Status == BemAqui.Configurator.Domain.Memorials.ConfigurationStatus.Validated).Select(c => c.Id).SingleAsync());
        var current = await OkAsync(await owner.GetAsync($"{Memorials}/{validated}"));

        // CA 12: quem aprova memorial mas não tem acesso ao projeto recebe 404 (não distingue de memorial inexistente); com o acesso, revisa.
        var group = await GroupWithAsync(main, "view", "approve", "configure");
        var approver = await ActorAsync(main, Host, group);
        var refused = await approver.SendAsync(Post($"{Memorials}/{validated}/revise", new { version = Version(current) }));
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await GrantProjectsViewAsync(main, group);
        var allowed = await ActorAsync(main, Host, group);
        var created = await allowed.SendAsync(Post($"{Memorials}/{validated}/revise", new { version = Version(current) }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var next = await JsonAsync(created);

        // CA 9: só a altura (Engenharia) muda; sem aviso de aditivo e a comparação com o vendido não traz mudança comercial.
        next = await OkAsync(await allowed.PostAsJsonAsync($"{Memorials}/{Id(next)}/recalculate",
            new { version = Version(next), answers = new Dictionary<string, object> { ["largura_mm"] = 1000m, ["altura_mm"] = 2250m }, discardAdjustments = false }));
        next.GetProperty("commercialChanged").GetBoolean().Should().BeFalse();
        var compared = await OkAsync(await allowed.GetAsync($"{Memorials}/{Id(next)}/compare"));
        compared.GetProperty("commercialChanged").GetBoolean().Should().BeFalse();
        compared.GetProperty("commercialChanges").GetArrayLength().Should().Be(0);
        var preview = await OkAsync(await allowed.GetAsync($"{Memorials}/{Id(next)}/validation-preview"));
        preview.GetProperty("amendmentWarning").GetBoolean().Should().BeFalse();

        // CA 12 em todas as rotas que mudam ou comparam o memorial de projeto: sem projects.view, recalcular, cancelar e comparar também são 404 e nada muda.
        var outsider = await ActorAsync(main, Host, await GroupWithAsync(main, "view", "approve", "configure"));
        (await outsider.PostAsJsonAsync($"{Memorials}/{Id(next)}/recalculate",
            new { version = Version(next), answers = new Dictionary<string, object> { ["largura_mm"] = 1000m, ["altura_mm"] = 2300m }, discardAdjustments = false })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await outsider.PostAsJsonAsync($"{Memorials}/{Id(next)}/cancel", new { version = Version(next), reason = "Teste de acesso." })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await outsider.GetAsync($"{Memorials}/{Id(next)}/compare")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await outsider.GetAsync($"{Memorials}/{validated}/compare?revision={next.GetProperty("revision").GetInt32()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var unchanged = await OkAsync(await allowed.GetAsync($"{Memorials}/{Id(next)}"));
        Version(unchanged).Should().Be(Version(next));
        (await owner.GetAsync($"/api/v1/projects/{project}/specification")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
