using System.Diagnostics;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Provisioning;

/// <summary>
/// Provisiona um tenant em etapas idempotentes e retomáveis (FND-03a e PERF-02): Register, Profile, CreateRole, CreateDatabase,
/// Migrate, Seed, NewTenantDefaults (FIN-10a), CreateOwner, SendInvite e Activate. Cada etapa registra Started, Succeeded ou Failed. Na
/// retomada, as etapas já concluídas são puladas. A senha do role nunca sai do processo em texto.
/// </summary>
public sealed partial class ProvisioningService(
    IProvisioningCatalog catalog,
    ITenantDatabaseAdmin admin,
    ITenantDatabaseMigrator migrator,
    ITenantScopeFactory scopes,
    ITenantResolver resolver,
    IEnumerable<ITenantSeeder> seeders,
    IEnumerable<ITenantProvisioningDefaults> newTenantDefaults,
    ITenantOwnerOnboarding onboarding,
    TenantModuleService modules,
    ISecretProtector protector,
    TimeProvider clock,
    IOptions<SandboxOptions> sandboxOptions,
    IEnumerable<ISandboxSeedPackage> sandboxPackages,
    IOptions<BemAqui.BuildingBlocks.Demo.DemoOptions> demoOptions)
{
    [GeneratedRegex("^[a-z][a-z0-9-]{1,29}[a-z0-9]$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?[.])+[a-z][a-z0-9-]*$")]
    private static partial Regex HostPattern();

    public static string DatabaseName(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return "tenant_" + key.Replace("-", "_", StringComparison.Ordinal);
    }

    public async Task<ProvisioningResult> ProvisionAsync(ProvisionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sandbox = sandboxOptions.Value;
        var demo = demoOptions.Value;
        if (request.IsDemo)
        {
            // DEMO-02 CA 3 e 4: só onde a demonstração está ligada (o SaaS); a chave e o host saem do papel e do ramo.
            if (DemoProblem(request, demo) is { } demoProblem)
            {
                return Failure(demoProblem);
            }

            request = request with
            {
                Key = DemoTenants.KeyFor(request.DemoRole!.Value, request.DemoBranch!),
                OwnerEmail = string.IsNullOrWhiteSpace(request.OwnerEmail) ? DemoTenants.OwnerEmail : request.OwnerEmail,
                Profiles = request.Profiles is { Count: > 0 } ? request.Profiles : DemoBranchProfiles(request.DemoBranch!),
            };
        }

        if (request.Sandbox && !request.Resume && !sandbox.Enabled)
        {
            return Failure("O ambiente de teste não está ligado neste servidor (Platform:Sandbox:Enabled).");
        }

        // INT-12a CA 5: o host da empresa de teste é montado aqui; o informado no pedido é ignorado.
        var host = request.Sandbox ? sandbox.HostFor(request.Key ?? string.Empty)
            : request.IsDemo ? demo.HostFor(request.DemoRole!.Value, request.DemoBranch!)
            : string.IsNullOrWhiteSpace(request.Host) ? string.Empty : TenantDomain.Normalize(request.Host);
        var invalid = Validate(request, host) ?? SandboxProblem(request, host, sandbox) ?? ReservedForDemo(request, host, demo);
        if (invalid is not null)
        {
            return Failure(invalid);
        }

        var tenant = await catalog.FindByKeyAsync(request.Key!, cancellationToken); // validada acima
        if (tenant is not null && !request.Resume)
        {
            return Failure("Já existe um tenant com a chave " + request.Key + ". Para continuar um provisionamento interrompido, use --resume.");
        }

        if (tenant is null && request.Resume)
        {
            return Failure("Não há provisionamento em andamento para a chave " + request.Key + ".");
        }

        if (tenant is { IsSandbox: true } && !sandbox.Enabled)
        {
            return Failure("O ambiente de teste não está ligado neste servidor (Platform:Sandbox:Enabled).");
        }

        if (tenant is { IsDemo: true } && !demo.Enabled)
        {
            return Failure(DemoDisabledMessage);
        }

        if (tenant is null && host.Length > 0 && await catalog.HostInUseAsync(host, cancellationToken))
        {
            return Failure("O endereço " + host + " já está em uso por outro tenant.");
        }

        var steps = new List<ProvisioningStepResult>();
        if (tenant is null)
        {
            var registerStarted = Stopwatch.GetTimestamp();
            tenant = request.Sandbox ? await RegisterSandboxAsync(request, host, sandbox, cancellationToken)
                : request.IsDemo ? await RegisterDemoAsync(request, host, cancellationToken)
                : await RegisterAsync(request, host, cancellationToken);
            if (tenant is null)
            {
                return Failure("O limite de " + sandbox.MaxTenants + " empresas de teste foi atingido. Suspenda ou reaproveite uma antes de criar outra.");
            }

            steps.Add(new ProvisioningStepResult(ProvisioningSteps.Register, "Concluída", Stopwatch.GetElapsedTime(registerStarted), null));
        }

        var connection = protector.Unprotect(SecretScope.ForTenant(tenant.Id), SecretKind.TenantConnection, tenant.ConnectionSecret).Reveal();
        var completed = await catalog.CompletedStepsAsync(tenant.Id, cancellationToken);

        foreach (var step in ProvisioningSteps.For(tenant.Kind).Skip(1))
        {
            if (completed.Contains(step))
            {
                steps.Add(new ProvisioningStepResult(step, "Já concluída", TimeSpan.Zero, null));
                continue;
            }

            var started = Stopwatch.GetTimestamp();
            await catalog.LogAsync(tenant.Id, step, ProvisioningStatus.Started, null, cancellationToken);
            try
            {
                var done = await RunStepAsync(step, tenant, request, connection, cancellationToken);
                await catalog.LogAsync(tenant.Id, step, ProvisioningStatus.Succeeded, done, cancellationToken);
                steps.Add(new ProvisioningStepResult(step, "Concluída", Stopwatch.GetElapsedTime(started), done));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var message = Sanitize(ex.Message, connection);
                await catalog.LogAsync(tenant.Id, step, ProvisioningStatus.Failed, message, cancellationToken);
                steps.Add(new ProvisioningStepResult(step, "Falhou", Stopwatch.GetElapsedTime(started), message));
                return new ProvisioningResult(false, tenant.Id, steps, "A etapa " + step + " falhou: " + message,
                    "Corrija o problema e rode de novo com: tenant provision --key " + request.Key + " --resume");
            }
        }

        var primary = tenant.Domains.FirstOrDefault(d => d.IsPrimary)?.Host ?? host;
        if (tenant.IsDemo)
        {
            return new ProvisioningResult(true, tenant.Id, steps, null, tenant.DemoRole == DemoRole.Model
                ? "Modelo pronto. Gere os dados e os usuários com: demo model build --branch " + tenant.DemoBranch
                : "Tenant de demonstração criado em https://" + primary + ". Copie o modelo com: demo showcase restore --branch " + tenant.DemoBranch);
        }

        return new ProvisioningResult(true, tenant.Id, steps, null,
            "Convite enviado para " + request.OwnerEmail + ". Acesse https://" + primary + " para concluir o cadastro.");
    }

    /// <summary>
    /// Empresa de teste (INT-12a CA 4 e 6): razão social "Empresa de teste — {nome}", sem CNPJ, plano fixo, marca e e-mail do Proprietário na linha; o teto é
    /// conferido na mesma transação do INSERT, sob trava consultiva. Null quando o teto foi atingido.
    /// </summary>
    private async Task<Tenant?> RegisterSandboxAsync(ProvisionRequest request, string host, SandboxOptions sandbox, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var database = DatabaseName(request.Key);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var connection = admin.TenantConnectionString(database, database, password);
        var tenant = Tenant.CreateSandbox(id, request.Key, SandboxLegalName(request.LegalName), database,
            protector.Protect(SecretScope.ForTenant(id), SecretKind.TenantConnection, new Secret(connection)), clock.GetUtcNow(), request.OwnerEmail.Trim().ToLowerInvariant());
        tenant.Domains.Add(new TenantDomain { TenantId = id, Host = host, IsPrimary = true });
        if (!await catalog.AddSandboxTenantAsync(tenant, sandbox.MaxTenants, sandbox.HostSuffix.Trim().Trim('.').ToLowerInvariant(), SandboxPlanModules, cancellationToken))
        {
            return null;
        }

        await catalog.LogAsync(id, ProvisioningSteps.Register, ProvisioningStatus.Succeeded, null, cancellationToken);
        resolver.Invalidate();
        return tenant;
    }

    /// <summary>Módulos do plano fixo da empresa de teste (P9): só o que o contrato financeiro usa. <c>partner_apps</c> entra por exceção, na etapa Profile.</summary>
    public static readonly IReadOnlyList<string> SandboxPlanModules = ["dashboard", "parties", "quotes", "projects", "subscriptions", "finance", "fiscal", "identity", "settings"];

    /// <summary>Perfil fixo da empresa de teste (P9).</summary>
    public const string SandboxProfile = BusinessProfileCatalog.Services;

    /// <summary>Razão social da empresa de teste (CA 4).</summary>
    public static string SandboxLegalName(string? name)
    {
        var value = (name ?? string.Empty).Trim();
        const string prefix = "Empresa de teste — ";
        return value.StartsWith(prefix, StringComparison.Ordinal) ? value : prefix + value;
    }

    /// <summary>Perfil e segmento de cada ramo de demonstração (plano, §2; ADR 0046).</summary>
    public static IReadOnlyList<ProfileChoice> DemoBranchProfiles(string branch) => branch switch
    {
        "lanchonete" => [new(BusinessProfileCatalog.Retail, "snack_bar")],
        "restaurante" => [new(BusinessProfileCatalog.Retail, "restaurant")],
        "supermercado" => [new(BusinessProfileCatalog.Retail, "supermarket")],
        // DEMO-08b (decisão do PO de 16/12/2026): oficina vende serviço e peça; o Comércio traz o caixa do balcão (pacote pos.retail).
        "oficina" => [new(BusinessProfileCatalog.Services, "workshop"), new(BusinessProfileCatalog.Retail, "counter")],
        "loja" => [new(BusinessProfileCatalog.Retail, "counter"), new(BusinessProfileCatalog.Ecommerce, null)],
        _ => [new(BusinessProfileCatalog.Factory, null)],
    };

    /// <summary>Módulos fora dos perfis que o ramo de demonstração libera por exceção manual (DEMO-10: o configurador na indústria).</summary>
    public static IReadOnlyList<string> DemoManualModules(string? branch) => branch == "industria" ? ["configurator"] : [];

    public const string DemoDisabledMessage = "Os ambientes de demonstração não estão ligados neste servidor (Platform:Demo:Enabled).";

    /// <summary>Pedido de demonstração (DEMO-02 CA 3 e 4): ligada no servidor, papel e ramo conhecidos, chave coerente, host configurado (o modelo não tem).</summary>
    private static string? DemoProblem(ProvisionRequest request, BemAqui.BuildingBlocks.Demo.DemoOptions demo)
    {
        if (!demo.Enabled)
        {
            return DemoDisabledMessage;
        }

        if (request.Sandbox)
        {
            return "Um tenant não é de teste e de demonstração ao mesmo tempo.";
        }

        if (!DemoTenants.IsKnownBranch(request.DemoBranch))
        {
            return "Ramo desconhecido: use " + string.Join(", ", DemoTenants.Branches) + ".";
        }

        var key = DemoTenants.KeyFor(request.DemoRole!.Value, request.DemoBranch!);
        if (!string.IsNullOrWhiteSpace(request.Key) && request.Key != key)
        {
            return "A chave deste tenant de demonstração é " + key + ".";
        }

        if (!string.IsNullOrWhiteSpace(request.Host) && !request.Resume)
        {
            return "O endereço do tenant de demonstração é montado pelo servidor; não informe --host.";
        }

        return request.DemoRole != DemoRole.Model && demo.HostFor(request.DemoRole!.Value, request.DemoBranch!).Length == 0
            ? "Configure os sufixos dos endereços de demonstração (Platform:Demo:ShowcaseHostSuffix e LabHostSuffix)."
            : null;
    }

    /// <summary>Chave e endereço reservados à demonstração não vão para empresa real ou de teste (DEMO-02, ADR 0063 §6).</summary>
    private static string? ReservedForDemo(ProvisionRequest request, string host, BemAqui.BuildingBlocks.Demo.DemoOptions demo)
    {
        if (request.Resume || request.IsDemo)
        {
            return null;
        }

        if (DemoTenants.IsReservedKey(request.Key))
        {
            return "As chaves demo-, lab- e modelo- são reservadas aos ambientes de demonstração.";
        }

        return demo.IsReservedHost(host) ? "Este endereço é reservado aos ambientes de demonstração." : null;
    }

    /// <summary>
    /// Tenant de demonstração (DEMO-02 CA 4): tipo, papel e ramo na linha, 2FA desligado e fiscal em homologação (o banco confere de novo); o modelo nasce sem
    /// domínio. Plano pedido ou o padrão.
    /// </summary>
    private async Task<Tenant> RegisterDemoAsync(ProvisionRequest request, string host, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var role = request.DemoRole!.Value;
        var database = DatabaseName(request.Key);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var connection = admin.TenantConnectionString(database, database, password);
        var tenant = Tenant.CreateDemo(id, role, request.DemoBranch!, request.LegalName.Trim(), database,
            protector.Protect(SecretScope.ForTenant(id), SecretKind.TenantConnection, new Secret(connection)), clock.GetUtcNow());
        tenant.TradeName = string.IsNullOrWhiteSpace(request.TradeName) ? null : request.TradeName.Trim();
        tenant.PlanId = await catalog.EnsurePlanAsync(request.Plan, cancellationToken);
        if (role != DemoRole.Model)
        {
            tenant.Domains.Add(new TenantDomain { TenantId = id, Host = host, IsPrimary = true });
        }

        await catalog.AddTenantAsync(tenant, cancellationToken);
        await catalog.LogAsync(id, ProvisioningSteps.Register, ProvisioningStatus.Succeeded, null, cancellationToken);
        resolver.Invalidate();
        return tenant;
    }

    private async Task<Tenant> RegisterAsync(ProvisionRequest request, string host, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var database = DatabaseName(request.Key);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var connection = admin.TenantConnectionString(database, database, password);
        var tenant = Tenant.Create(id, request.Key, request.LegalName, database,
            protector.Protect(SecretScope.ForTenant(id), SecretKind.TenantConnection, new Secret(connection)), clock.GetUtcNow());
        tenant.Document = request.Document;
        tenant.TradeName = string.IsNullOrWhiteSpace(request.TradeName) ? null : request.TradeName.Trim();
        tenant.PlanId = await catalog.EnsurePlanAsync(request.Plan, cancellationToken);
        tenant.Domains.Add(new TenantDomain { TenantId = id, Host = host, IsPrimary = true });
        await catalog.AddTenantAsync(tenant, cancellationToken);
        await catalog.LogAsync(id, ProvisioningSteps.Register, ProvisioningStatus.Succeeded, null, cancellationToken);
        resolver.Invalidate();
        return tenant;
    }

    /// <summary>
    /// Perfil de negócio (PERF-02 CA 4 e 5; FND-06 CA 7): aplica os perfis escolhidos, e com eles o plano, que o
    /// <see cref="BemAqui.Platform.Application.Modules.TenantModuleService.ApplyProfileAsync"/> recalcula logo depois de gravar o perfil.
    /// Sem escolha, Fábrica (o comportamento de antes). Idempotente: na retomada, um perfil já gravado não é aplicado de novo, e uma
    /// retomada sem a escolha em mãos mantém o que já existe (ou Fábrica, se nada foi gravado).
    /// </summary>
    private async Task<string> ApplyProfilesAsync(Tenant tenant, ProvisionRequest request, CancellationToken cancellationToken)
    {
        var existing = await modules.GetProfilesAsync(tenant.Id, cancellationToken);
        if (tenant.IsSandbox)
        {
            return await ApplySandboxProfileAsync(tenant, request, cancellationToken);
        }

        IReadOnlyList<ProfileChoice> choices = request.Profiles is { Count: > 0 } chosen
            ? chosen
            : existing.Count > 0 ? existing.Select(p => new ProfileChoice(p.Code, p.Segment)).ToList() : [new ProfileChoice(BusinessProfileCatalog.Factory, null)];
        foreach (var choice in choices)
        {
            var applied = await modules.ApplyProfileAsync(tenant.Id, choice.Code, choice.Segment, request.RequestedBy, cancellationToken: cancellationToken);
            if (applied.IsFailure)
            {
                throw new InvalidOperationException(applied.Error!.Message);
            }
        }

        // DEMO-10: a indústria de demonstração mostra o configurador de produto, que fica fora de todos os perfis e planos (ManualOnly) e entra por exceção
        // manual (ADR 0046), como numa empresa real que o contrata.
        if (tenant.IsDemo && DemoManualModules(tenant.DemoBranch) is { Count: > 0 } manual)
        {
            var released = await modules.SaveAsync(tenant.Id, manual.Select(code => new ModuleReleaseChange(code, true)).ToList(), request.RequestedBy, null, cancellationToken);
            if (released.IsFailure)
            {
                throw new InvalidOperationException(released.Error!.Message);
            }

            return "Perfil aplicado: " + string.Join(", ", choices.Select(c => TenantModuleService.Label(c.Code, c.Segment))) + "; liberado por exceção: " + string.Join(", ", manual) + ".";
        }

        return "Perfil aplicado: " + string.Join(", ", choices.Select(c => TenantModuleService.Label(c.Code, c.Segment))) + ".";
    }

    private async Task<string?> RunStepAsync(string step, Tenant tenant, ProvisionRequest request, string connection, CancellationToken cancellationToken)
    {
        var info = new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Provisioning);
        switch (step)
        {
            case ProvisioningSteps.Profile:
                return await ApplyProfilesAsync(tenant, request, cancellationToken);
            case ProvisioningSteps.CreateRole:
                await admin.EnsureRoleAsync(tenant.DbName, connection, cancellationToken);
                if (tenant.IsDemo)
                {
                    // B1 da revisão do #484: o motor copia os bancos com o bemaqui_demo_admin, membro só dos roles das demonstrações.
                    await admin.GrantToDemoAdminAsync(tenant.DbName, cancellationToken);
                }

                break;
            case ProvisioningSteps.CreateDatabase:
                await admin.EnsureDatabaseAsync(tenant.DbName, tenant.DbName, cancellationToken);
                break;
            case ProvisioningSteps.Migrate:
                var (_, to) = await migrator.MigrateAsync(connection, cancellationToken);
                tenant.SchemaVersion = to;
                tenant.MigratedAt = clock.GetUtcNow();
                await catalog.SaveAsync(cancellationToken);
                resolver.Invalidate();
                break;
            case ProvisioningSteps.Seed:
                await using (var scope = await scopes.CreateScopeAsync(info, cancellationToken))
                {
                    foreach (var seeder in seeders.OrderBy(s => s.Order))
                    {
                        await seeder.SeedAsync(scope.ServiceProvider, cancellationToken);
                    }
                }

                break;
            case ProvisioningSteps.NewTenantDefaults:
                return await ApplyNewTenantDefaultsAsync(tenant, info, cancellationToken);
            case ProvisioningSteps.SandboxSeed:
                return await ApplySandboxSeedAsync(tenant, info, cancellationToken);
            case ProvisioningSteps.CreateOwner:
                await using (var scope = await scopes.CreateScopeAsync(info, cancellationToken))
                {
                    await onboarding.CreateOwnerAsync(tenant.Id, tenant.Key, request.OwnerEmail, scope.ServiceProvider, cancellationToken);
                }

                break;
            case ProvisioningSteps.SendInvite:
                await using (var scope = await scopes.CreateScopeAsync(info, cancellationToken))
                {
                    await onboarding.SendInviteAsync(tenant.Id, tenant.Key, request.OwnerEmail, scope.ServiceProvider, cancellationToken);
                }

                break;
            case ProvisioningSteps.Activate:
                tenant.Activate();
                await catalog.SaveAsync(cancellationToken);
                resolver.Invalidate();
                break;
        }

        return null;
    }

    /// <summary>
    /// Padrões de tenant novo (FIN-10a CA 2): só com o tenant em Provisioning. Numa retomada de tenant ativo (o passo não está no log
    /// dos tenants provisionados antes dele), registra o passo sem gravar nada, para não mudar o que o tenant já usa.
    /// </summary>
    private async Task<string> ApplyNewTenantDefaultsAsync(Tenant tenant, TenantInfo info, CancellationToken cancellationToken)
    {
        if (tenant.Status != TenantLifecycle.Provisioning)
        {
            return "Pulada: tenant já ativo.";
        }

        var applied = new List<string>();
        await using var scope = await scopes.CreateScopeAsync(info, cancellationToken);
        foreach (var defaults in newTenantDefaults.OrderBy(d => d.Order))
        {
            applied.Add(await defaults.ApplyAsync(scope.ServiceProvider, cancellationToken));
        }

        return applied.Count == 0 ? "Nenhum padrão a gravar." : string.Join(" ", applied);
    }

    /// <summary>Regras da chave e do host por tipo de empresa (INT-12a CA 4 e 5). A retomada usa o que já está no catálogo.</summary>
    private static string? SandboxProblem(ProvisionRequest request, string host, SandboxOptions sandbox)
    {
        if (request.Resume)
        {
            return null;
        }

        if ((request.Key ?? string.Empty).StartsWith(SandboxOptions.KeyPrefix, StringComparison.Ordinal) != request.Sandbox)
        {
            return request.Sandbox
                ? "A chave da empresa de teste começa por " + SandboxOptions.KeyPrefix + "."
                : "A chave " + SandboxOptions.KeyPrefix + "… é reservada à empresa de teste.";
        }

        if (request.Sandbox)
        {
            if (host.Length == 0)
            {
                return "Configure o sufixo do endereço das empresas de teste (Platform:Sandbox:HostSuffix).";
            }

            return string.IsNullOrWhiteSpace(request.Document) ? null : "Empresa de teste não tem CNPJ.";
        }

        return sandbox.IsReservedHost(host) ? ReservedHostMessage : null;
    }

    /// <summary>Mensagem do host com o sufixo do ambiente de teste pedido para empresa real (CA 5).</summary>
    public const string ReservedHostMessage = "Este endereço é reservado ao ambiente de teste.";

    /// <summary>
    /// Perfil e módulos da empresa de teste (P9): perfil Serviços e o plano fixo; o módulo <c>partner_apps</c> liberado por exceção manual (ADR 0046).
    /// Idempotente.
    /// </summary>
    private async Task<string> ApplySandboxProfileAsync(Tenant tenant, ProvisionRequest request, CancellationToken cancellationToken)
    {
        var applied = await modules.ApplyProfileAsync(tenant.Id, SandboxProfile, null, request.RequestedBy, cancellationToken: cancellationToken);
        if (applied.IsFailure)
        {
            throw new InvalidOperationException(applied.Error!.Message);
        }

        var released = await modules.SaveAsync(tenant.Id, [new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, true)], request.RequestedBy, null, cancellationToken);
        if (released.IsFailure)
        {
            throw new InvalidOperationException(released.Error!.Message);
        }

        return "Perfil aplicado: " + TenantModuleService.Label(SandboxProfile, null) + "; aplicativos parceiros liberados por exceção.";
    }

    /// <summary>Pacote de exemplo (INT-12a CA 8), só com o tenant em Provisioning; cada módulo dono grava o seu.</summary>
    private async Task<string> ApplySandboxSeedAsync(Tenant tenant, TenantInfo info, CancellationToken cancellationToken)
    {
        if (!tenant.IsSandbox || tenant.Status != TenantLifecycle.Provisioning)
        {
            return "Pulada: não se aplica.";
        }

        var applied = new List<string>();
        await using var scope = await scopes.CreateScopeAsync(info, cancellationToken);
        foreach (var package in sandboxPackages.OrderBy(p => p.Order))
        {
            applied.Add(await package.SeedAsync(scope.ServiceProvider, cancellationToken));
        }

        return "Pacote de exemplo v" + ISandboxSeedPackage.Version + ": " + string.Join(" ", applied);
    }

    private static string? Validate(ProvisionRequest request, string host)
    {
        if (string.IsNullOrWhiteSpace(request.Key) || !KeyPattern().IsMatch(request.Key))
        {
            return "Chave inválida: use de 3 a 31 letras minúsculas, números ou hífen, começando por letra.";
        }

        if (request.Resume)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(request.LegalName))
        {
            return "Informe a razão social (--legal-name).";
        }

        if (host != "localhost" && !HostPattern().IsMatch(host) && !(request.DemoRole == DemoRole.Model && host.Length == 0)) // o modelo não tem domínio
        {
            return "Endereço inválido: " + request.Host + ".";
        }

        if (string.IsNullOrWhiteSpace(request.OwnerEmail) || !MailAddress.TryCreate(request.OwnerEmail, out _))
        {
            return "Informe um e-mail válido para o proprietário (--owner-email).";
        }

        if (request.Profiles?.FirstOrDefault(p => p.Code is null || !BusinessProfileCatalog.IsKnown(p.Code, p.Segment)) is { } unknown)
        {
            return "Perfil de negócio ou segmento desconhecido: " + unknown.Code + (unknown.Segment is null ? string.Empty : "/" + unknown.Segment) + ".";
        }

        if (request.Document is { } document && document.Count(char.IsDigit) is not (11 or 14))
        {
            return "CPF/CNPJ inválido (--document).";
        }

        return null;
    }

    // Defesa extra: nenhuma mensagem de erro sai com a connection string do tenant.
    private static string Sanitize(string message, string connection)
    {
        var safe = message.Replace(connection, "***", StringComparison.Ordinal);
        return safe.Length > 1000 ? safe[..1000] : safe;
    }

    private static ProvisioningResult Failure(string error) => new(false, null, [], error, null);
}
