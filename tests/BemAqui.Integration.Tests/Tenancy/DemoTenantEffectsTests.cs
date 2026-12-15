using BemAqui.BuildingBlocks.Demo;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.BuildingBlocks.WhatsApp;
using BemAqui.Finance.Application;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Application.Incoming;
using BemAqui.Identity.Application.Ai;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>
/// DEMO-02 (ADR 0063 §1, §2 e §4): tipo de tenant no catálogo, imutável e com as travas no banco; provisionamento da vitrine, do laboratório e do modelo; nada sai
/// de verdade; 2FA desligado em todas as regras; vitrine com usuários fixos; empresa real intocada. Um host com a demonstração ligada para a classe toda; os três
/// tenants do ramo "industria" nascem uma vez (a chave é o papel e o ramo).
/// </summary>
public sealed class DemoTenantEffectsTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string ShowcaseSuffix = "demo.localhost";
    private const string LabSuffix = "lab.localhost";
    private const string Branch = "industria";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<DemoRole, Guid> Created = [];

    private WebApplicationFactory<Program> Demo => tenancy.Shared("demo", b => b
        .UseSetting("Platform:Demo:Enabled", "true")
        .UseSetting("Platform:Demo:ShowcaseHostSuffix", ShowcaseSuffix)
        .UseSetting("Platform:Demo:LabHostSuffix", LabSuffix));

    private static async Task<ProvisioningResult> ProvisionAsync(ProvisionRequest request, WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ProvisioningService>().ProvisionAsync(request);
    }

    private static ProvisionRequest DemoRequest(DemoRole role) =>
        new(string.Empty, "Amostra Plataformas e Estruturas (DEMO)", null, string.Empty, string.Empty, null, DemoRole: role, DemoBranch: Branch);

    private async Task<Tenant> DemoTenantAsync(DemoRole role)
    {
        await Gate.WaitAsync();
        try
        {
            if (!Created.ContainsKey(role))
            {
                var result = await ProvisionAsync(DemoRequest(role), Demo);
                result.Success.Should().BeTrue(result.Error);
                Created[role] = result.TenantId!.Value;
            }
        }
        finally
        {
            Gate.Release();
        }

        return await tenancy.FindAsync(DemoTenants.KeyFor(role, Branch));
    }

    private async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        var resolver = Demo.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        var info = (await resolver.FindByIdAsync(tenant.Id))!.Tenant;
        return await Demo.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    /// <summary>CA 1, 4 e 15: tipo, papel e ramo na linha; chave e host pelo papel; o modelo sem domínio; 2FA desligado, fiscal em homologação, sem cobrança real.</summary>
    [Fact]
    public async Task Vitrine_laboratorio_e_modelo_nascem_com_tipo_papel_ramo_e_travas()
    {
        var showcase = await DemoTenantAsync(DemoRole.Showcase);
        showcase.Key.Should().Be("demo-industria");
        showcase.Kind.Should().Be(TenantKind.Demo);
        showcase.IsSandbox.Should().BeFalse();
        showcase.DemoRole.Should().Be(DemoRole.Showcase);
        showcase.DemoBranch.Should().Be(Branch);
        showcase.TwoFactorMode.Should().Be(TwoFactorMode.Off);
        showcase.FiscalEnvironmentAllowed.Should().Be(FiscalEnvironmentAllowance.Homologation);
        showcase.BankProductionAllowed.Should().BeFalse();
        showcase.Domains.Should().ContainSingle().Which.Host.Should().Be("industria." + ShowcaseSuffix);

        (await DemoTenantAsync(DemoRole.Lab)).Domains.Should().ContainSingle().Which.Host.Should().Be("industria." + LabSuffix);
        var model = await DemoTenantAsync(DemoRole.Model);
        model.Key.Should().Be("modelo-industria");
        model.Domains.Should().BeEmpty("o modelo não responde por host");

        var resolved = await Demo.Services.GetRequiredService<ITenantResolver>().FindByIdAsync(showcase.Id);
        resolved!.IsDemo.Should().BeTrue();
        resolved.IsDemoShowcase.Should().BeTrue();
        SandboxEffects.IsLive(resolved).Should().BeFalse("demonstração não é empresa real");
        TwoFactorPolicy.IsOff(resolved).Should().BeTrue();
        resolved.IsReleased("production").Should().BeTrue("perfil Fábrica do ramo indústria");
    }

    /// <summary>CA 3 e 18: desligada no servidor, recusa e o tenant que existir fica suspenso; chave e endereço reservados não vão para empresa real.</summary>
    [Fact]
    public async Task Demonstracao_desligada_recusa_e_reservas_valem_para_empresa_real()
    {
        var off = await ProvisionAsync(DemoRequest(DemoRole.Showcase) with { DemoBranch = "oficina" }, tenancy.Factory);
        off.Success.Should().BeFalse("desligada por padrão (dedicado)");
        off.Error.Should().Be(ProvisioningService.DemoDisabledMessage);

        var showcase = await DemoTenantAsync(DemoRole.Showcase);
        var resolver = tenancy.Factory.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        (await resolver.FindByIdAsync(showcase.Id))!.Tenant.Status.Should().Be(TenantStatus.Suspended, "fora do SaaS, a demonstração fica suspensa");

        var reservedKey = await ProvisionAsync(new ProvisionRequest("demo-x" + Guid.NewGuid().ToString("N")[..5], "Real Ltda", "47.225.005/0001-86", "x" + Guid.NewGuid().ToString("N")[..6] + ".localhost", "dono@real.test", null), Demo);
        reservedKey.Success.Should().BeFalse("prefixo reservado");
        var real = "real-" + Guid.NewGuid().ToString("N")[..8];
        var reservedHost = await ProvisionAsync(new ProvisionRequest(real, "Real Ltda", "47.225.005/0001-86", real + "." + ShowcaseSuffix, "dono@real.test", null), Demo);
        reservedHost.Success.Should().BeFalse("endereço da demonstração");

        // O tenant real do fixture (o "konebras" dos testes) segue real: nenhuma política de demonstração vale nele.
        var live = await resolver.FindByIdAsync(tenancy.TenantA.Id);
        SandboxEffects.IsLive(live).Should().BeTrue();
        TwoFactorPolicy.IsOff(live).Should().BeFalse();
    }

    /// <summary>CA 2 e 5: o banco segura tipo, papel, ramo, 2FA, fiscal, chave e domínio, mesmo gravando por fora da aplicação.</summary>
    [Fact]
    public async Task Catalogo_segura_o_tipo_e_as_travas_por_SQL()
    {
        var showcase = await DemoTenantAsync(DemoRole.Showcase);
        var model = await DemoTenantAsync(DemoRole.Model);
        await using var connection = new NpgsqlConnection(tenancy.CatalogConnection);
        await connection.OpenAsync();

        async Task Refused(string sql, Guid id)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", id);
            var act = async () => await command.ExecuteNonQueryAsync();
            await act.Should().ThrowAsync<PostgresException>(sql);
        }

        await Refused("UPDATE catalog.tenants SET kind = 'Live', demo_role = NULL, demo_branch = NULL WHERE id = @id", showcase.Id);
        await Refused("UPDATE catalog.tenants SET demo_role = 'Lab' WHERE id = @id", showcase.Id);
        await Refused("UPDATE catalog.tenants SET demo_branch = 'oficina' WHERE id = @id", showcase.Id);
        await Refused("UPDATE catalog.tenants SET two_factor_mode = 'Rules' WHERE id = @id", showcase.Id);
        await Refused("UPDATE catalog.tenants SET fiscal_environment_allowed = 'Production' WHERE id = @id", showcase.Id);
        await Refused("UPDATE catalog.tenants SET bank_production_allowed = true WHERE id = @id", showcase.Id);
        await Refused("UPDATE catalog.tenants SET kind = 'Demo', demo_role = 'Lab', demo_branch = 'loja' WHERE id = @id", tenancy.TenantA.Id);
        await Refused("INSERT INTO catalog.tenant_domains (id, tenant_id, host, is_primary) VALUES (gen_random_uuid(), @id, 'outro.localhost', false)", showcase.Id);
        await Refused("INSERT INTO catalog.tenant_domains (id, tenant_id, host, is_primary) VALUES (gen_random_uuid(), @id, 'modelo.localhost', true)", model.Id);
    }

    /// <summary>CA 5 a 11 e 15: banco e emissor simulados; webhooks, WhatsApp, IA, e-mail e canais barrados; importação de XML liberada; 2FA por ação sem código.</summary>
    [Fact]
    public async Task Nada_sai_de_verdade_e_o_2fa_nao_pede_codigo()
    {
        var showcase = await DemoTenantAsync(DemoRole.Showcase);
        await using var scope = await ScopeAsync(showcase);
        var sp = scope.ServiceProvider;

        (await sp.GetRequiredService<BankIntegrationService>().EffectsAllowedAsync(Guid.NewGuid())).Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode, "sem a conta simulada");
        (await sp.GetRequiredService<FiscalEmitterAccess>().CurrentAsync()).Value.Should().BeOfType<BemAqui.Fiscal.Application.Emitter.SimulatedFiscalEmitter>();
        (await sp.GetRequiredService<OutboundSubscriptionService>().UpdateAsync(Guid.NewGuid(), new OutboundSubscriptionInput("https://x.test", null)))
            .Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode);
        var imported = await sp.GetRequiredService<IncomingInvoiceService>().ImportAsync("nota.xml", [1, 2, 3]);
        imported.Error!.Code.Should().NotBe(SandboxErrors.LiveOnlyCode, "importação de XML liberada na demonstração (o arquivo é que é inválido)");
        (await sp.GetRequiredService<WhatsAppDispatcher>().ChannelAsync()).Reason.Should().Be(SandboxErrors.UnavailableMessage);
        foreach (var provider in sp.GetServices<IAiProvider>())
        {
            var ask = () => provider.CompleteAsync(new AiRequest("modelo", new Secret("chave"), "sistema", "pergunta", 10), CancellationToken.None);
            (await ask.Should().ThrowAsync<AiProviderException>()).Which.Kind.Should().Be(AiFailureKind.Unavailable);
        }

        var smtp = sp.GetRequiredService<IEmailTransport>();
        var mail = new OutgoingEmail(DemoTenants.OwnerEmail, new RenderedEmail("assunto", "<p>x</p>", "x")) { TenantId = showcase.Id };
        await FluentActions.Awaiting(() => smtp.SendAsync(mail, CancellationToken.None)).Should().ThrowAsync<SandboxRefusedException>("nada chega ao destinatário");

        var stepUp = sp.GetRequiredService<IStepUpTwoFactor>();
        (await stepUp.VerifyAsync(Guid.NewGuid(), null)).Should().BeTrue("2FA desligado em todas as regras, inclusive por ação");
        (await stepUp.IsEnrolledAsync(Guid.NewGuid())).Should().BeTrue("a tela não manda ativar");
    }

    /// <summary>CA 16: na vitrine, convidar, desativar, mudar grupos e ativar 2FA são travados; a varredura acha a marca em cada rota.</summary>
    [Fact]
    public void Rotas_de_usuario_e_2fa_sao_travadas_na_vitrine()
    {
        var locked = Demo.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(e => e.Metadata.GetMetadata<ShowcaseLockedMetadata>() is not null)
            .Select(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)
            .ToList();
        locked.Should().Contain(["InviteUser", "ResendInvite", "CancelInvite", "DeactivateUser", "ReactivateUser", "SetUserGroups", "SetGroupMembers",
            "BeginTwoFactorSetup", "ConfirmTwoFactorSetup", "ForgotPassword", "ResetPassword", "AcceptInvite", "UpdateGroup", "DeactivateGroup", "SetMyPosPin",
            "DeleteMyPosPin", "SetMyPosOfflineCode", "DeleteMyPosOfflineCode", "CreateOperationUser", "UpdateOperationUser", "ResetOperationUserPin", "SaveSecuritySettings"]);
    }
}
