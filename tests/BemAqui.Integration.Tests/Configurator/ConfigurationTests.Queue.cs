using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Application;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-03c: avisos do pedido e da validação do memorial e a fila "memoriais a validar" na Minha pauta.</summary>
public partial class ConfigurationTests
{
    private const string Pauta = "/api/v1/me/agenda?categories=" + ConfiguratorAgendaSource.ValidationPending;

    private async Task<List<Notification>> NoticesAsync(Tenant t, HttpClient who, string type)
    {
        Guid id;
        lock (UserIds)
        {
            id = UserIds[who];
        }

        return await WithDbAsync(t, db => db.Notifications.AsNoTracking().Where(n => n.UserId == id && n.Type == type).OrderBy(n => n.CreatedAt).ToListAsync());
    }

    private static JsonElement? QueueItem(JsonElement agenda) =>
        agenda.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("category").GetString() == ConfiguratorAgendaSource.ValidationPending).Select(i => (JsonElement?)i).FirstOrDefault();

    [Fact]
    public async Task Pedir_validacao_avisa_quem_valida_uma_vez_por_hora_e_a_validacao_avisa_de_volta()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var seller = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "view", "configure"));
        var approver = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "view", "approve", "configure"));
        var memorial = await SaveAsync(seller, Answers(b, 1000));
        var number = memorial.GetProperty("number").GetString()!;

        // CA 1 e 2: o aviso leva número, produto e link do memorial; pedir de novo na mesma hora não repete.
        memorial = await OkAsync(await seller.PostAsync($"{Memorials}/{Id(memorial)}/request-validation", null));
        memorial.GetProperty("validationRequestedAt").ValueKind.Should().Be(JsonValueKind.String);
        memorial = await OkAsync(await seller.PostAsync($"{Memorials}/{Id(memorial)}/request-validation", null));
        var asked = await NoticesAsync(main, approver, ConfigurationNotifier.RequestedType);
        var notice = asked.Should().ContainSingle(n => n.Link == $"/app/configurador/memoriais/{Id(memorial)}").Subject;
        notice.Title.Should().Contain(number).And.Contain("Portão sob medida").And.NotContain("R$");
        (await NoticesAsync(main, seller, ConfigurationNotifier.RequestedType)).Should().BeEmpty("quem pediu não é avisado do próprio pedido");

        // CA 3: validado sem ajustes avisa quem pediu, sem a marca de ajuste.
        var validated = await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(memorial) }));
        validated.GetProperty("status").GetString().Should().Be("Validated");
        var back = (await NoticesAsync(main, seller, ConfigurationNotifier.ValidatedType)).Should().ContainSingle().Subject;
        back.Title.Should().Contain(number).And.NotContain("ajustes");
        back.Link.Should().Be($"/app/configurador/memoriais/{Id(memorial)}", "memorial avulso não tem orçamento: o link leva ao memorial");

        // CA 3: com ajuste da Engenharia, o texto manda atualizar o item.
        var second = await SaveAsync(seller, Answers(b, 1000));
        second = await OkAsync(await seller.PostAsync($"{Memorials}/{Id(second)}/request-validation", null));
        var line = LineOf(second, b.Component);
        var adjusted = await OkAsync(await AdjustAsync(approver, second, new { version = Version(second), kind = "Change", lineId = line.GetProperty("id").GetGuid(), itemId = b.Component.Id, quantity = 2100m, reason = "Perda maior no corte" }));
        await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(second)}/validate", new { version = Version(adjusted) }));
        var withAdjustments = (await NoticesAsync(main, seller, ConfigurationNotifier.ValidatedType)).Where(n => n.Title.Contains(second.GetProperty("number").GetString()!)).Should().ContainSingle().Subject;
        withAdjustments.Title.Should().Contain("validado com ajustes: atualize o item");

        // Sem pedido, ninguém é avisado de volta.
        var plain = await SaveAsync(seller, Answers(b, 1000));
        await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(plain)}/validate", new { version = Version(plain) }));
        (await NoticesAsync(main, seller, ConfigurationNotifier.ValidatedType)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Fila_da_pauta_so_conta_pedidos_vivos_e_o_pedido_some_ao_recalcular_ou_cancelar()
    {
        var pauta = await tenancy.ProvisionAsync("cfg-pauta", "Fábrica Pauta Ltda", "cfg-pauta.localhost");
        await using (var scope = tenancy.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(pauta.Id, [new ModuleReleaseChange("configurator", true)], null, null)).IsSuccess.Should().BeTrue();
        }

        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        var owner = await ActorAsync(pauta, "cfg-pauta.localhost");
        var b = await BuildReleasedAsync(owner, pauta);
        var approver = await ActorAsync(pauta, "cfg-pauta.localhost", groupId: await GroupWithAsync(pauta, "view", "approve", "configure"));
        var none = await GroupWithAsync(pauta, "view", "configure");
        var configurer = await ActorAsync(pauta, "cfg-pauta.localhost", groupId: none);

        // CA 6: sem pedido, a pauta não mostra nada; e quem só configura não vê a categoria (permissão approve).
        var older = await SaveAsync(owner, Answers(b, 1000));
        var newer = await SaveAsync(owner, Answers(b, 1100));
        var unrequested = await SaveAsync(owner, Answers(b, 1200));
        QueueItem(await JsonAsync(await approver.GetAsync(Pauta))).Should().BeNull();

        // CA 5: os pedidos entram, o mais antigo primeiro, com o link para a lista no filtro "Pedidas".
        older = await OkAsync(await owner.PostAsync($"{Memorials}/{Id(older)}/request-validation", null));
        await Task.Delay(50);
        newer = await OkAsync(await owner.PostAsync($"{Memorials}/{Id(newer)}/request-validation", null));
        var item = QueueItem(await JsonAsync(await approver.GetAsync(Pauta)))!.Value;
        item.GetProperty("count").GetInt32().Should().Be(2);
        item.GetProperty("link").GetString().Should().Be("/app/configurador/memoriais?pedidas=true");
        item.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("link").GetString()).Should()
            .Equal($"/app/configurador/memoriais/{Id(older)}", $"/app/configurador/memoriais/{Id(newer)}");
        QueueItem(await JsonAsync(await configurer.GetAsync(Pauta))).Should().BeNull("sem configurator.approve a categoria não é pedida");

        // CA 4: recalcular limpa o pedido; cancelar também.
        var recalculated = await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(older)}/recalculate",
            new { version = Version(older), answers = new Dictionary<string, object> { ["largura_mm"] = 1300m, ["altura_mm"] = 2100m }, discardAdjustments = false }));
        recalculated.GetProperty("validationRequestedAt").ValueKind.Should().Be(JsonValueKind.Null);
        QueueItem(await JsonAsync(await approver.GetAsync(Pauta)))!.Value.GetProperty("count").GetInt32().Should().Be(1);
        var newerFresh = await OkAsync(await owner.GetAsync($"{Memorials}/{Id(newer)}"));
        await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(newer)}/cancel", new { version = Version(newerFresh), reason = "Cliente desistiu" }));
        QueueItem(await JsonAsync(await approver.GetAsync(Pauta))).Should().BeNull();

        // A validação também tira da fila.
        await OkAsync(await owner.PostAsync($"{Memorials}/{Id(unrequested)}/request-validation", null));
        QueueItem(await JsonAsync(await approver.GetAsync(Pauta)))!.Value.GetProperty("count").GetInt32().Should().Be(1);
        await OkAsync(await approver.PostAsJsonAsync($"{Memorials}/{Id(unrequested)}/validate", new { version = Version(await OkAsync(await owner.GetAsync($"{Memorials}/{Id(unrequested)}"))) }));
        QueueItem(await JsonAsync(await approver.GetAsync(Pauta))).Should().BeNull();
    }

    [Fact]
    public async Task Modulo_nao_liberado_nao_mostra_a_categoria_nem_para_o_proprietario()
    {
        await TenantsAsync();
        var owner = await ActorAsync(offTenant!, Off);
        var agenda = await JsonAsync(await owner.GetAsync("/api/v1/me/agenda"));
        agenda.GetProperty("items").EnumerateArray().Should().NotContain(i => i.GetProperty("category").GetString()!.StartsWith("configurator.", StringComparison.Ordinal));
        agenda.GetProperty("failures").EnumerateArray().Should().BeEmpty();
        QueueItem(await JsonAsync(await owner.GetAsync(Pauta))).Should().BeNull();
    }
}
