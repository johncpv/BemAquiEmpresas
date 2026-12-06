using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Commercial.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Production.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// CFG-05b Parte B (ADR 0061): "Gerar OS dos conjuntos" pela BOM liberada da OS de origem — prévia, geração com idempotência, 409 e complemento,
/// linha e quantidade forjadas (B-11), leitura no bloco e no Kanban, cancelamento da origem sem cascata, o CHECK novo e o custo da OS do conjunto
/// fora do projeto até ser cancelada (B-8).
/// </summary>
public sealed class FabricationComponentOrderTests(TenancyFixture tenancy) : FabricationTestBase(tenancy), IClassFixture<TenancyFixture>
{
    private async Task<Guid> MadeAsync(string name)
    {
        var id = await MaterialAsync(name, ItemType.Component, "UN");
        await using var scope = await ScopeAsync();
        await scope.ServiceProvider.GetRequiredService<IInventoryDb>().Items.Where(i => i.Id == id).ExecuteUpdateAsync(s => s.SetProperty(i => i.SupplyMode, SupplyMode.Make));
        return id;
    }

    /// <summary>OS de origem (quantidade 2) com a BOM liberada: uma cabine fabricada por unidade e a chapa comprada.</summary>
    private async Task<(HttpClient Owner, Guid Order, Guid Cabin, Guid CabinLine, Guid SteelLine)> OriginAsync()
    {
        var (owner, order, _, _) = await BomOrderAsync(quantity: 2m);
        var (_, engineer) = await ActorAsync("engineering");
        var cabin = await MadeAsync(Unique("Cabine B"));
        var steel = await MaterialAsync(Unique("Chapa B"));
        var bom = await ReleasedBomAsync(engineer, order, BomLine(cabin, 1m), BomLine(steel, 3m));
        var lines = bom.GetProperty("lines").EnumerateArray().ToList();
        Guid LineOf(Guid item) => lines.Single(l => l.GetProperty("itemId").GetGuid() == item).GetProperty("id").GetGuid();
        return (owner, order, cabin, LineOf(cabin), LineOf(steel));
    }

    private static HttpRequestMessage Generate(Guid order, object body, Guid? key = null) => Post($"{Base}/{order}/component-orders", body, key);

    [Fact]
    public async Task Previa_gera_com_idempotencia_recusa_a_repeticao_e_o_complemento_completa()
    {
        var (owner, order, cabin, cabinLine, _) = await OriginAsync();

        // B-1: só a linha do item fabricado, com a sugestão = o que falta (sem estoque) e o limite de 20%.
        var preview = await OkAsync(await owner.GetAsync($"{Base}/{order}/component-orders/preview"));
        preview.GetProperty("bomReleased").GetBoolean().Should().BeTrue();
        var line = preview.GetProperty("lines").EnumerateArray().Should().ContainSingle().Subject;
        line.GetProperty("itemId").GetGuid().Should().Be(cabin);
        var required = line.GetProperty("required").GetDecimal();
        required.Should().BeGreaterThan(0m);
        line.GetProperty("suggested").GetDecimal().Should().Be(required);
        line.GetProperty("maxQuantity").GetDecimal().Should().Be(required * 1.2m);

        // B-2: gera uma OS, ligada à origem, no mesmo projeto; a mesma chave devolve o resultado original.
        var key = Guid.NewGuid();
        var body = new { lines = new[] { new { bomLineId = cabinLine, quantity = required } }, complement = false };
        var first = await owner.SendAsync(Generate(order, body, key));
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var again = await owner.SendAsync(Generate(order, body, key));
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        var created = (await JsonAsync(first)).GetProperty("orders").EnumerateArray().Should().ContainSingle().Subject;
        var componentId = created.GetProperty("id").GetGuid();
        var origin = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == order));
        var component = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == componentId));
        component.ParentOrderId.Should().Be(order);
        component.ProjectItemId.Should().BeNull();
        component.ProjectId.Should().Be(origin.ProjectId);
        component.ProductId.Should().Be(cabin);
        component.ComponentSeq.Should().Be((short)1);
        (await WithDbAsync(db => db.ProductionOrders.CountAsync(o => o.ParentOrderId == order))).Should().Be(1, "a mesma chave não duplica");

        // B-4: outra geração para o mesmo item → 409 com o número; o complemento completa até o limite.
        var repeated = await owner.SendAsync(Generate(order, body));
        repeated.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(repeated);
        Code(problem).Should().Be("component_order_exists");
        problem.GetRawText().Should().Contain(component.Number);
        var complement = await owner.SendAsync(Generate(order, new { lines = new[] { new { bomLineId = cabinLine, quantity = required * 0.2m } }, complement = true }));
        complement.StatusCode.Should().Be(HttpStatusCode.OK, await complement.Content.ReadAsStringAsync());
        (await WithDbAsync(db => db.ProductionOrders.Where(o => o.ParentOrderId == order).Select(o => o.ComponentSeq).ToListAsync())).Should().BeEquivalentTo(new short?[] { 1, 2 });

        // B-5: o bloco da origem lista as duas; a OS do conjunto aponta para a origem; o Kanban mostra "de OS-…".
        var view = await OkAsync(await owner.GetAsync($"{Base}/{order}/component-orders"));
        view.GetProperty("orders").GetArrayLength().Should().Be(2);
        var child = await OkAsync(await owner.GetAsync($"{Base}/{componentId}/component-orders"));
        child.GetProperty("parentOrderNumber").GetString().Should().Be(origin.Number);
        var detail = await GetOrderAsync(owner, componentId);
        detail.GetProperty("parentOrderNumber").GetString().Should().Be(origin.Number);
    }

    [Fact]
    public async Task Linha_de_outra_BOM_ou_comprada_e_quantidade_acima_do_limite_sao_recusadas()
    {
        var (owner, order, _, cabinLine, steelLine) = await OriginAsync();
        var (_, _, _, otherLine, _) = await OriginAsync();
        var preview = await OkAsync(await owner.GetAsync($"{Base}/{order}/component-orders/preview"));
        var max = preview.GetProperty("lines")[0].GetProperty("maxQuantity").GetDecimal();

        foreach (var forged in new[] { otherLine, steelLine })
        {
            var response = await owner.SendAsync(Generate(order, new { lines = new[] { new { bomLineId = forged, quantity = 1m } } }));
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "a linha precisa ser de item fabricado da BOM liberada desta OS");
        }

        var tooMuch = await owner.SendAsync(Generate(order, new { lines = new[] { new { bomLineId = cabinLine, quantity = max + 0.0001m } } }));
        tooMuch.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await tooMuch.Content.ReadAsStringAsync()).Should().Contain("mais 20%");
        (await owner.SendAsync(Generate(Guid.NewGuid(), new { lines = new[] { new { bomLineId = cabinLine, quantity = 1m } } }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await WithDbAsync(db => db.ProductionOrders.CountAsync(o => o.ParentOrderId == order))).Should().Be(0);

        var (_, viewer) = await ActorAsync("production:view");
        (await viewer.SendAsync(Generate(order, new { lines = new[] { new { bomLineId = cabinLine, quantity = 1m } } }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Cancelar_a_origem_nao_cancela_o_conjunto_e_o_cancelado_leva_as_horas_ao_projeto()
    {
        var (owner, order, _, cabinLine, _) = await OriginAsync();
        var generated = await JsonAsync(await owner.SendAsync(Generate(order, new { lines = new[] { new { bomLineId = cabinLine, quantity = 1m } } })));
        var componentId = generated.GetProperty("orders")[0].GetProperty("id").GetGuid();

        // B-8: a hora apontada na OS do conjunto não entra no projeto enquanto ela está aberta.
        await ComponentStepAsync(componentId);
        await LaborCostAsync(componentId, 80m);
        var entry = await WithDbAsync(db => db.LaborEntries.AsNoTracking().SingleAsync(l => l.OrderId == componentId));
        var project = (await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == order))).ProjectId;
        await using (var scope = await ScopeAsync())
        {
            var sp = scope.ServiceProvider;
            await new LaborCostConsumer(sp.GetRequiredService<ICommercialDb>(), TimeProvider.System, sp.GetRequiredService<IProductionOrders>())
                .HandleAsync(new LaborEntryClosed(entry.Id, componentId, project, entry.OrderStepId, entry.EmployeeId, 120, 1, 0m, 80m, Today), CancellationToken.None);
        }

        (await WithDbAsync(db => db.ProjectCosts.AsNoTracking().CountAsync(c => c.SourceId == entry.Id))).Should().Be(0);
        (await InProgressAsync(project)).Should().Be(new ProjectComponentCost(1, 80m), "\"Em conjuntos\" mostra a hora da OS aberta");

        // B-6: a origem cancelada não leva o conjunto junto.
        var origin = await GetOrderAsync(owner, order);
        (await owner.PostAsJsonAsync($"{Base}/{order}/cancel", new { reason = "Cliente desistiu", version = Version(origin) })).StatusCode.Should().Be(HttpStatusCode.OK);
        await DrainOutboxAsync();
        (await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == componentId))).Status.ToString().Should().NotBe("Cancelled");
        (await InProgressAsync(project)).Should().Be(new ProjectComponentCost(0, 0m), "origem cancelada: o conjunto não infla \"Em conjuntos\"");

        // Decisão 6 do PO: a OS do conjunto cancelada leva ao projeto, uma vez, o que já tinha gasto.
        var component = await GetOrderAsync(owner, componentId);
        (await owner.PostAsJsonAsync($"{Base}/{componentId}/cancel", new { reason = "Não precisa mais", version = Version(component) })).StatusCode.Should().Be(HttpStatusCode.OK);
        await DrainOutboxAsync();
        await DrainOutboxAsync();
        var costs = await WithDbAsync(db => db.ProjectCosts.AsNoTracking().Where(c => c.SourceId == entry.Id).ToListAsync());
        costs.Should().ContainSingle().Which.Amount.Should().Be(80m);
    }

    [Fact]
    public async Task Check_novo_recusa_OS_de_fabricacao_sem_item_e_sem_origem()
    {
        var (_, order, _, _, _) = await OriginAsync();
        var act = () => WithDbAsync(db => db.ProductionOrders.Where(o => o.Id == order).ExecuteUpdateAsync(s => s.SetProperty(o => o.ProjectItemId, (Guid?)null)));
        (await act.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("ck_production_orders_fabrication");
    }
    // ---- Revisão de segurança da CFG-05b (A1, M1, M2, B1, B2) ----

    private async Task<ProjectComponentCost> InProgressAsync(Guid project)
    {
        await using var scope = await ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IProjectProductionCosts>().ComponentsInProgressAsync(project);
    }

    /// <summary>A OS do conjunto pronta para concluir: uma etapa feita direto no banco (o roteiro do conjunto tem os próprios testes).</summary>
    /// <summary>O conjunto do teste não tem roteiro (com vários ativos no tenant, nenhum é sugerido): a OS nasce sem etapas, então o teste põe uma.</summary>
    private async Task ComponentStepAsync(Guid component) => await WithDbAsync(async db =>
    {
        if (!await db.ProductionOrderSteps.AnyAsync(s => s.OrderId == component))
        {
            db.ProductionOrderSteps.Add(new BemAqui.Production.Domain.ProductionOrderStep { OrderId = component, Sequence = 1, Name = "Montagem", Code = "M" });
            await db.SaveChangesAsync();
        }

        return 0;
    });

    private async Task ReadyAsync(Guid component) => await WithDbAsync(async db =>
    {
        await ComponentStepAsync(component);
        var now = DateTimeOffset.UtcNow;
        await db.ProductionOrderSteps.Where(s => s.OrderId == component).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, (BemAqui.Production.Domain.ProductionStepStatus?)BemAqui.Production.Domain.ProductionStepStatus.Done)
            .SetProperty(x => x.ActualEnd, now).SetProperty(x => x.CompletedAt, now));
        return await db.ProductionOrders.Where(o => o.Id == component)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, BemAqui.Production.Domain.ProductionOrderStatus.ReadyToComplete));
    });

    /// <summary>Local novo e ativo (o conjunto concluído entra nele).</summary>
    private async Task<Guid> LocationAsync() => await WithDbAsync(async db =>
    {
        var location = new BemAqui.Inventory.Domain.Location { Code = Unique("L"), Name = "Local " + Guid.NewGuid().ToString("N")[..4], CreatedAt = DateTimeOffset.UtcNow };
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    });

    private async Task<HttpResponseMessage> CompleteComponentAsync(HttpClient owner, Guid component, Guid location)
    {
        await ReadyAsync(component);
        return await CompleteWithAsync(owner, component, 0, new { version = await OrderVersionAsync(component), locationId = location, confirmZeroCost = true });
    }

    private static async Task<Guid> GenerateOneAsync(HttpClient owner, Guid order, Guid bomLine, decimal quantity, bool complement = false)
    {
        var response = await owner.SendAsync(Generate(order, new { lines = new[] { new { bomLineId = bomLine, quantity } }, complement }));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await JsonAsync(response)).GetProperty("orders")[0].GetProperty("id").GetGuid();
    }

    private async Task<decimal> ReservedAsync(Guid order, Guid item) =>
        (await ReservationsOfAsync(order)).Where(r => r.ItemId == item).Sum(r => r.Quantity);

    [Fact]
    public async Task Conjunto_concluido_reserva_primeiro_para_a_OS_de_origem_mesmo_com_BOM_mais_antiga_de_outro_projeto()
    {
        // A1: outra OS (outro projeto) espera a mesma cabine, com a BOM liberada antes da OS de origem.
        var cabin = await MadeAsync(Unique("Cabine A1"));
        var (_, engineer) = await ActorAsync("engineering");
        var (_, other, _, _) = await BomOrderAsync(quantity: 2m);
        await ReleasedBomAsync(engineer, other, BomLine(cabin, 1m));
        var (owner, order, _, _) = await BomOrderAsync(quantity: 2m);
        var bom = await ReleasedBomAsync(engineer, order, BomLine(cabin, 1m));
        await DrainOutboxAsync();
        var line = bom.GetProperty("lines")[0].GetProperty("id").GetGuid();
        var required = (await OkAsync(await owner.GetAsync($"{Base}/{order}/component-orders/preview"))).GetProperty("lines")[0].GetProperty("required").GetDecimal();
        (await OrderAsync(other)).ProjectId.Should().NotBe((await OrderAsync(order)).ProjectId);

        var component = await GenerateOneAsync(owner, order, line, required);
        await OkAsync(await CompleteComponentAsync(owner, component, await LocationAsync()));
        await DrainOutboxAsync();

        (await ReservedAsync(order, cabin)).Should().Be(required, "a entrada do conjunto vai primeiro para a OS de origem (ADR 0061 §6)");
        (await ReservedAsync(other, cabin)).Should().Be(0m, "a BOM mais antiga de outro projeto não leva o conjunto");
    }

    [Fact]
    public async Task Limite_de_20_porcento_conta_as_OS_do_conjunto_concluidas()
    {
        // M1: gerar 12 de necessidade 10, concluir e tentar gerar mais → recusado.
        var (owner, order, _, cabinLine, _) = await OriginAsync();
        var required = (await OkAsync(await owner.GetAsync($"{Base}/{order}/component-orders/preview"))).GetProperty("lines")[0].GetProperty("required").GetDecimal();
        var component = await GenerateOneAsync(owner, order, cabinLine, required * 1.2m);
        await OkAsync(await CompleteComponentAsync(owner, component, await LocationAsync()));

        var preview = await OkAsync(await owner.GetAsync($"{Base}/{order}/component-orders/preview"));
        preview.GetProperty("lines")[0].GetProperty("maxQuantity").GetDecimal().Should().Be(0m);
        foreach (var complement in new[] { false, true })
        {
            var more = await owner.SendAsync(Generate(order, new { lines = new[] { new { bomLineId = cabinLine, quantity = 1m } }, complement }));
            more.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await more.Content.ReadAsStringAsync());
            (await more.Content.ReadAsStringAsync()).Should().Contain("já cobrem a necessidade");
        }

        (await WithDbAsync(db => db.ProductionOrders.CountAsync(o => o.ParentOrderId == order))).Should().Be(1);
    }

    [Fact]
    public async Task Estorno_do_conjunto_libera_a_reserva_da_origem_e_recusa_se_ja_foi_baixado_na_origem()
    {
        var cabin = await MadeAsync(Unique("Cabine M2"));
        var (_, engineer) = await ActorAsync("engineering");
        var (owner, order, _, _) = await BomOrderAsync(quantity: 2m);
        var bom = await ReleasedBomAsync(engineer, order, BomLine(cabin, 1m));
        await DrainOutboxAsync();
        var line = bom.GetProperty("lines")[0].GetProperty("id").GetGuid();
        var required = (await OkAsync(await owner.GetAsync($"{Base}/{order}/component-orders/preview"))).GetProperty("lines")[0].GetProperty("required").GetDecimal();
        var component = await GenerateOneAsync(owner, order, line, required);
        var location = await LocationAsync();
        await OkAsync(await CompleteComponentAsync(owner, component, location));
        (await ReservedAsync(order, cabin)).Should().Be(required);

        // M2: a entrada é sem projeto; a reserva dirigida ainda intacta sai e o estorno passa (sem o falso "O produto já foi expedido.").
        var preview = await OkAsync(await owner.GetAsync($"{Base}/{component}/completion"));
        preview.GetProperty("reverseBlocker").ValueKind.Should().Be(JsonValueKind.Null, preview.GetRawText());
        await OkAsync(await ReverseOrderAsync(owner, component, await OrderVersionAsync(component)));
        (await ReservedAsync(order, cabin)).Should().Be(0m, "a falta volta para a OS de origem");
        (await ProductionMovementsAsync(component)).Sum(m => m.Quantity).Should().Be(0m);

        // Concluído de novo e baixado na origem: o estorno é recusado com a mensagem própria.
        await OkAsync(await CompleteComponentAsync(owner, component, location));
        (await ReservedAsync(order, cabin)).Should().Be(required);
        var draft = await OkAsync(await owner.GetAsync($"{Inventory}/production-orders/{order}/requisitions/draft"));
        var draftLine = draft.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("itemId").GetGuid() == cabin);
        await CreatedAsync(await IssueAsync(owner, order, null, ReqLine(draftLine, required)));
        var number = (await OrderAsync(order)).Number;
        var refused = await ReverseOrderAsync(owner, component, await OrderVersionAsync(component));
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(refused);
        Code(problem).Should().Be("component_issued");
        problem.GetProperty("detail").GetString().Should().Be($"O conjunto já foi baixado na {number}.");
        (await OrderAsync(component)).Status.Should().Be(BemAqui.Production.Domain.ProductionOrderStatus.Completed);
    }

    [Fact]
    public async Task OS_do_conjunto_concluida_nao_aceita_correcao_de_apontamento_nem_devolucao_de_material()
    {
        // B2: o custo já entrou no estoque com o conjunto; mexer depois perderia a diferença.
        var (owner, order, _, cabinLine, _) = await OriginAsync();
        var component = await GenerateOneAsync(owner, order, cabinLine, 1m);
        await ReadyAsync(component);
        await LaborCostAsync(component, 80m);
        var location = await LocationAsync();
        await OkAsync(await CompleteWithAsync(owner, component, 0, new { version = await OrderVersionAsync(component), locationId = location, confirmZeroCost = true }));

        var entry = await WithDbAsync(db => db.LaborEntries.AsNoTracking().SingleAsync(l => l.OrderId == component));
        var fix = new { startedAt = entry.EndedAt!.Value.AddHours(-3), endedAt = entry.EndedAt!.Value, pauses = Array.Empty<object>(), reason = "Faltou meia hora.", version = entry.Version };
        var corrected = await owner.PostAsJsonAsync($"{Base}/{component}/labor-entries/{entry.Id}/correct", fix);
        corrected.StatusCode.Should().Be(HttpStatusCode.Conflict, await corrected.Content.ReadAsStringAsync());
        Code(await JsonAsync(corrected)).Should().Be("component_order_completed");

        var returned = await owner.SendAsync(Post($"{Inventory}/production-orders/{component}/returns", new { locationId = location, lines = new[] { new { issueLineId = Guid.NewGuid(), quantity = 1m } } }));
        returned.StatusCode.Should().Be(HttpStatusCode.Conflict, await returned.Content.ReadAsStringAsync());
        Code(await JsonAsync(returned)).Should().Be("component_order_completed");
    }
}
