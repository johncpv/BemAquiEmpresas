using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Production.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// CFG-04c: a etapa de qualidade da OS ganha os itens "Conforme contrato" tirados da especificação do memorial validado do item do projeto: OS preexistente
/// ("Trazer a conferência do contrato", sem duplicar), OS iniciada, troca de roteiro, nova tentativa de inspeção, marca "difere do contrato", teto de 30 itens
/// e a regressão (módulo desligado ou item sem memorial: o checklist é o do roteiro, todo item existente com origem Routing). Classe própria: liga e desliga o
/// módulo <c>configurator</c> do tenant. O memorial entra direto no banco (o cálculo tem os próprios testes).
/// </summary>
public sealed class FabricationContractChecklistTests(TenancyFixture tenancy) : FabricationTestBase(tenancy), IClassFixture<TenancyFixture>
{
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

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static string Spec(params (string Key, string Value, string? Check)[] lines) => JsonSerializer.Serialize(lines.Select(l => new
    {
        key = l.Key, label = l.Key, value = l.Value, unit = (string?)null, isCalculation = false, pending = "None", estimated = false, whyId = (string?)null, checkText = l.Check,
    }), Web);

    /// <summary>Memorial validado ligado ao item do projeto, com a especificação dada (a revisão 0 é a vendida).</summary>
    private async Task<Configuration> MemorialAsync(Guid project, Guid projectItem, string specification, Configuration? reviseOf = null, bool commercialChanged = false)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        var now = DateTimeOffset.UtcNow;
        var by = Guid.NewGuid();
        Configuration memorial;
        if (reviseOf is null)
        {
            memorial = new Configuration
            {
                RootId = Guid.CreateVersion7(), Number = "CFG-2026-" + Random.Shared.Next(100000, 999999), Revision = 0, ConfiguratorId = Guid.NewGuid(), Origin = ConfigurationOrigin.Quote,
                QuoteItemId = Guid.NewGuid(), ProjectId = project, ProjectItemId = projectItem, CreatedAt = now,
            };
        }
        else
        {
            var source = await db.Configurations.SingleAsync(c => c.Id == reviseOf.Id);
            memorial = source.Revise(source.Revision + 1, now, by);
            memorial.CommercialChanged = commercialChanged;
        }

        memorial.ApplyCalculation(new MemorialCalculation(Guid.NewGuid(), 1, "def", 1, [], [], "[]", specification, "{}", "[]", 0, null, PendingKind.None, null, [], false, "result"), now, null);
        db.Configurations.Add(memorial);
        await db.SaveChangesAsync();
        if (reviseOf is not null)
        {
            (await db.Configurations.SingleAsync(c => c.Id == reviseOf.Id)).Supersede(now, by);
            await db.SaveChangesAsync();
        }

        memorial.Validate("hash-" + memorial.Id.ToString("N")[..8], null, null, now, by);
        await db.SaveChangesAsync();
        return memorial;
    }

    private async Task<(HttpClient Owner, Guid Order, Guid Project, Guid ProjectItem)> OrderAsync()
    {
        var (owner, order, _, _) = await BomOrderAsync();
        var os = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == order));
        return (owner, order, os.ProjectId, os.ProjectItemId!.Value);
    }

    private Task<List<ProductionOrderChecklistItem>> RowsAsync(Guid order) =>
        WithDbAsync(db => db.ProductionOrderChecklist.AsNoTracking().Where(c => c.OrderId == order && c.StepId != null).OrderBy(c => c.Sequence).ToListAsync());

    private static async Task<JsonElement> DetailAsync(HttpClient owner, Guid order) => await OkAsync(await owner.GetAsync($"{Base}/{order}"));

    private static JsonElement QualityStep(JsonElement detail) => detail.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("isQualityStep").GetBoolean());

    [Fact]
    public async Task OS_preexistente_traz_a_conferencia_pela_acao_sem_duplicar_e_o_agrupamento_sai_na_tela()
    {
        await SetConfiguratorAsync(true);
        var (owner, order, project, projectItem) = await OrderAsync();
        var before = await RowsAsync(order);
        before.Should().OnlyContain(c => c.Origin == ChecklistItemOrigin.Routing); // CA 10: todo item existente é do roteiro.
        await MemorialAsync(project, projectItem, Spec(("largura", "2,40", "largura: 2,40 m"), ("cor", "Branco", "cor: Branco"), ("obs", "x", null)));

        // CA 3: a ação aparece na OS que ainda não começou e traz o memorial.
        var detail = await DetailAsync(owner, order);
        detail.GetProperty("contract").GetProperty("canBring").GetBoolean().Should().BeTrue();
        var brought = await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(detail) });
        brought.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await OkAsync(brought);
        var quality = QualityStep(after);
        quality.GetProperty("contractChecks").EnumerateArray().Select(c => c.GetProperty("text").GetString()).Should().Equal("largura: 2,40 m", "cor: Branco");
        quality.GetProperty("checklist").GetArrayLength().Should().Be(before.Count(c => c.StepId == quality.GetProperty("id").GetGuid()));
        after.GetProperty("contract").GetProperty("canBring").GetBoolean().Should().BeFalse();

        // CA 5: trazer de novo não duplica.
        (await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(after) })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RowsAsync(order)).Count(c => c.Origin == ChecklistItemOrigin.Contract).Should().Be(2);

        var rows = await RowsAsync(order);
        rows.Where(c => c.Origin == ChecklistItemOrigin.Contract).Should().OnlyContain(c => c.ConfigurationId != null && !c.DiffersFromContract);
    }

    [Fact]
    public async Task OS_iniciada_nao_recebe_a_conferencia_e_a_tela_explica()
    {
        await SetConfiguratorAsync(true);
        var (owner, order, project, projectItem) = await OrderAsync();
        await MemorialAsync(project, projectItem, Spec(("largura", "2,40", "largura: 2,40 m")));
        await MarkStepAsync(order, 1, ProductionStepStatus.InProgress);
        var detail = await DetailAsync(owner, order);
        detail.GetProperty("contract").GetProperty("canBring").GetBoolean().Should().BeFalse();
        detail.GetProperty("contract").GetProperty("notice").GetString().Should().Contain("já começou");
        (await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(detail) })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Memorial_revisado_depois_do_contrato_marca_o_item_que_difere_do_vendido_e_a_troca_de_roteiro_regrava()
    {
        await SetConfiguratorAsync(true);
        var (owner, order, project, projectItem) = await OrderAsync();
        var sold = await MemorialAsync(project, projectItem, Spec(("largura", "2,40", "largura: 2,40 m"), ("cor", "Branco", "cor: Branco")));
        await MemorialAsync(project, projectItem, Spec(("largura", "2,60", "largura: 2,60 m"), ("cor", "Branco", "cor: Branco")), sold, commercialChanged: true);
        var detail = await DetailAsync(owner, order);
        var brought = await OkAsync(await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(detail) }));
        var checks = QualityStep(brought).GetProperty("contractChecks").EnumerateArray().ToList();
        checks.Single(c => c.GetProperty("differsFromContract").GetBoolean()).GetProperty("text").GetString().Should().Be("largura: 2,60 m");

        // CA 5: trocar o roteiro regrava os itens do contrato do memorial vigente, sem duplicar.
        var options = await OkAsync(await owner.GetAsync($"{Base}/{order}/routings"));
        var routing = options.EnumerateArray().First().GetProperty("id").GetGuid();
        var changed = await owner.PostAsJsonAsync($"{Base}/{order}/routing", new { routingTemplateId = routing, version = Version(brought) });
        changed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await RowsAsync(order)).Count(c => c.Origin == ChecklistItemOrigin.Contract).Should().Be(2);
    }

    [Fact]
    public async Task Editar_etapas_sem_etapa_de_qualidade_avisa_depois_de_gravar_e_a_gravacao_recusada_nao_avisa()
    {
        await SetConfiguratorAsync(true);
        var (owner, order, project, projectItem) = await OrderAsync();
        await MemorialAsync(project, projectItem, Spec(("largura", "2,40", "largura: 2,40 m")));
        var detail = await DetailAsync(owner, order);
        var brought = await OkAsync(await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(detail) }));
        var key = $"os-contract-no-quality:{order}";
        Task<int> NoticesAsync() => WithDbAsync(db => db.Notifications.CountAsync(n => n.DedupKey == key));

        // Gravação recusada (versão velha, 409): nenhum aviso sai.
        var withoutQuality = brought.GetProperty("steps").EnumerateArray().Select(s => (object)new
        {
            id = s.GetProperty("id").GetGuid(), name = s.GetProperty("name").GetString(), code = s.GetProperty("code").GetString(),
            workCenterId = s.GetProperty("workCenterId").ValueKind == JsonValueKind.Null ? (Guid?)null : s.GetProperty("workCenterId").GetGuid(),
            standardHours = s.GetProperty("standardHours").GetDecimal(), isQualityStep = false, requiresApproval = s.GetProperty("requiresApproval").GetBoolean(),
            checklist = s.GetProperty("checklist").EnumerateArray().Select(c => c.GetString()).ToArray(),
        }).ToList();
        (await owner.PutAsJsonAsync($"{Base}/{order}/steps", StepsBody(detail, withoutQuality))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await NoticesAsync()).Should().Be(0);

        // Com a versão certa, grava e o aviso "sem etapa de qualidade" sai.
        (await owner.PutAsJsonAsync($"{Base}/{order}/steps", StepsBody(brought, withoutQuality))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await NoticesAsync()).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Difere_do_contrato_compara_com_a_revisao_vendida_e_nao_com_a_revisao_0()
    {
        await SetConfiguratorAsync(true);
        var (owner, order, project, projectItem) = await OrderAsync();
        // rev 0 do orçamento; rev 1 revisada antes do contrato (a vendida, sem a marca); rev 2 depois da visita técnica (marcada).
        var first = await MemorialAsync(project, projectItem, Spec(("largura", "2,40", "largura: 2,40 m"), ("cor", "Branco", "cor: Branco")));
        var sold = await MemorialAsync(project, projectItem, Spec(("largura", "2,50", "largura: 2,50 m"), ("cor", "Preto", "cor: Preto")), first);
        await MemorialAsync(project, projectItem, Spec(("largura", "2,60", "largura: 2,60 m"), ("cor", "Preto", "cor: Preto")), sold, commercialChanged: true);

        var detail = await DetailAsync(owner, order);
        var brought = await OkAsync(await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(detail) }));
        var checks = QualityStep(brought).GetProperty("contractChecks").EnumerateArray().ToList();
        checks.Where(c => c.GetProperty("differsFromContract").GetBoolean()).Select(c => c.GetProperty("text").GetString())
            .Should().Equal(["largura: 2,60 m"], "a cor mudou da rev 0 para a vendida (rev 1), não depois do contrato");
    }

    [Fact]
    public async Task Mais_de_30_itens_o_roteiro_tem_prioridade_e_texto_longo_e_cortado()
    {
        await SetConfiguratorAsync(true);
        var (owner, order, project, projectItem) = await OrderAsync();
        var many = Enumerable.Range(1, 40).Select(i => ($"k{i}", "v", (string?)(i == 1 ? new string('x', 200) : $"item {i}"))).ToArray();
        await MemorialAsync(project, projectItem, Spec(many));
        var brought = await OkAsync(await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(await DetailAsync(owner, order)) }));
        var step = QualityStep(brought);
        var routingCount = step.GetProperty("checklist").GetArrayLength();
        var contract = step.GetProperty("contractChecks").EnumerateArray().ToList();
        (routingCount + contract.Count).Should().Be(30);
        contract[0].GetProperty("text").GetString()!.Length.Should().Be(120);
    }

    [Fact]
    public async Task Regressao_modulo_desligado_ou_item_sem_memorial_o_checklist_e_o_do_roteiro()
    {
        await SetConfiguratorAsync(false);
        var (owner, order, project, projectItem) = await OrderAsync();
        await MemorialAsync(project, projectItem, Spec(("largura", "2,40", "largura: 2,40 m")));
        var detail = await DetailAsync(owner, order);
        detail.TryGetProperty("contract", out var contract).Should().BeTrue();
        contract.ValueKind.Should().Be(JsonValueKind.Null);
        (await owner.PostAsJsonAsync($"{Base}/{order}/contract-checklist", new { version = Version(detail) })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await RowsAsync(order)).Should().OnlyContain(c => c.Origin == ChecklistItemOrigin.Routing && c.ConfigurationId == null);

        await SetConfiguratorAsync(true);
        var (_, loose, _, _) = await OrderAsync(); // item sem memorial
        (await RowsAsync(loose)).Should().OnlyContain(c => c.Origin == ChecklistItemOrigin.Routing);
        (await DetailAsync(owner, loose)).GetProperty("contract").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
