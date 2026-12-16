using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Logging;
using BemAqui.BuildingBlocks.Lookups;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.Host.Observability;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Host.Persistence;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Endpoints;
using BemAqui.Host.Security;
using Serilog;

namespace BemAqui.Host.Cli;

/// <summary>
/// Modo CLI da imagem (ADR 0006): <c>migrate</c> (catálogo e todos os tenants, antes da subida da API) e
/// <c>tenant provision</c> (FND-03a), <c>platform-admin create</c> (FND-13) e <c>alert raise</c> (FND-10, falha do backup), <c>tenant invite-owner</c> (link do convite do proprietário sem e-mail) e <c>tenant import-dolibarr</c> (MIG-01a); na virada (GOL-01a) <c>tenant promote</c>, <c>reencrypt-secrets</c> e <c>tenant copy-files</c>. Saída em PT-BR; código de saída 0 = sucesso.
/// </summary>
public static class CliCommand
{
    /// <summary>
    /// Módulos compostos no CLI. Todo módulo com <c>ITenantSeeder</c> precisa estar aqui, senão o seed não roda no
    /// <c>migrate</c> dos tenants existentes (teste <c>CliModulesTests</c>). A importação grava nos destinos pelos
    /// <c>I*Import</c> dos módulos donos (ADR 0017).
    /// </summary>
    public static IReadOnlyList<BemAqui.BuildingBlocks.Modules.IModule> Modules { get; } =
    [
        new PlatformModule(),
        new BemAqui.Identity.Endpoints.IdentityModule(),
        new BemAqui.Parties.Endpoints.PartiesModule(),
        new BemAqui.Finance.Endpoints.FinanceModule(),
        new BemAqui.Inventory.Endpoints.InventoryModule(),
        new BemAqui.Engineering.Endpoints.EngineeringModule(),
        new BemAqui.Production.Endpoints.ProductionModule(),
        new BemAqui.HR.Endpoints.HRModule(),
        new BemAqui.Fiscal.Endpoints.FiscalModule(),
        new BemAqui.Assets.Endpoints.AssetsModule(),
        new BemAqui.Catalog.Endpoints.CatalogModule(),
        new BemAqui.Migrations.Endpoints.MigrationModule(),
    ];

    public static bool IsCli(string[] args) => args is ["migrate", ..] or ["tenant", "provision", ..] or ["tenant", "invite-owner", ..] or ["tenant", "status", ..] or ["tenant", "import-dolibarr", ..] or ["platform-admin", "create", ..] or ["alert", "raise", ..] or ["reencrypt-secrets", ..]
        or ["tenant", "promote", ..] or ["tenant", "copy-files", ..] or ["demo", ..];

    public static async Task<int> RunAsync(string[] args, Action<IConfigurationBuilder>? configure = null, TextWriter? output = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        output ??= Console.Out;
        var migrate = args[0] == "migrate";
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environments.Production,
        });
        var demo = args[0] == "demo";
        if (demo)
        {
            // DEMO-03: o CLI só enfileira; o roteiro roda no servidor de jobs da API (que compõe todos os módulos).
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Jobs:ServerEnabled"] = "false" });
        }

        if (migrate)
        {
            // O migrator é quem migra catálogo e key ring; a API em homolog/prod não migra sozinha.
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Catalog:AutoMigrate"] = "true", ["DataProtection:AutoMigrate"] = "true" });
        }

        builder.Configuration.AddSecretFiles();
        configure?.Invoke(builder.Configuration);
        AddCliServices(builder.Services, builder.Configuration, builder.Environment, demo);

        using var host = builder.Build();
        await host.StartAsync();
        try
        {
            await using var scope = host.Services.CreateAsyncScope();
            return args[0] switch
            {
                "migrate" => await MigrateAsync(scope.ServiceProvider, output),
                "demo" => await DemoCommand.RunAsync(scope.ServiceProvider, args, output),
                "reencrypt-secrets" => await Reencryption.ReencryptSecretsCommand.RunAsync(scope.ServiceProvider, new CliArguments(args.Skip(1).ToList()), output),
                "tenant" when args[1] == "import-dolibarr" => await DolibarrImportCommand.RunAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
                "tenant" when args[1] == "promote" => await GoLive.TenantPromoteCommand.RunAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
                "tenant" when args[1] == "copy-files" => await GoLive.TenantFilesCopyCommand.RunAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
                "tenant" when args[1] == "status" => await StatusAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
                "tenant" when args[1] == "invite-owner" => await InviteOwnerAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
                "alert" => await RaiseAlertAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
                "platform-admin" => await CreatePlatformAdminAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
                _ => await ProvisionAsync(scope.ServiceProvider, new CliArguments(args.Skip(2).ToList()), output),
            };
        }
        catch (Exception ex)
        {
            // Exceção que escapa do comando vira mensagem em PT-BR e código 1: nada termina em silêncio (bug de 15/12, provisionamento da demo).
            Log.Error(ex, "Comando {Command} terminou com erro", string.Join(' ', args.Take(2)));
            await output.WriteLineAsync("O comando \"" + string.Join(' ', args.Take(2)) + "\" terminou com erro: " + ex.GetType().Name + ": " + ex.Message);
            await output.WriteLineAsync("Se o provisionamento parou no meio, continue com --resume: a etapa pendente roda de novo.");
            return 1;
        }
        finally
        {
            await host.StopAsync();
        }
    }

    /// <summary>
    /// Composição de serviços do CLI (sem HTTP/API). Separada de <see cref="RunAsync"/> para o teste resolver o que os pacotes de seed dos perfis usam.
    /// </summary>
    public static void AddCliServices(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, bool demo)
    {
        services.AddSerilog(lc => LoggingSetup.Configure(lc, configuration, environment));
        services.AddBemAquiEmail(configuration);
        // Consultas públicas (IIbgeLookup, CEP): o seed do perfil varejo resolve IParties, que usa o IBGE do município (bug de 16/12, provisionamento da demo).
        services.AddBemAquiLookups(configuration);
        // O convite do proprietário vai para o outbox do tenant; quem envia é a API (dispatcher desligado aqui).
        services.AddBemAquiMessaging(configuration, HostEvents.Register, runDispatcher: false);
        services.AddBemAquiSecrets(configuration, environment);
        foreach (var module in Modules)
        {
            module.AddServices(services, configuration);
        }

        services.AddTenantPersistence();
        services.Configure<BemAqui.Host.Tenancy.PlatformHostOptions>(configuration.GetSection(BemAqui.Host.Tenancy.PlatformHostOptions.Section));
        services.AddSingleton<ITenantDatabaseMigrator, TenantDatabaseMigrator>();
        services.AddScoped<TenantMigrationRunner>();
        if (demo)
        {
            BemAqui.BuildingBlocks.Jobs.JobsServiceCollectionExtensions.AddBemAquiJobs(services, configuration);
        }
    }

    private static async Task<int> MigrateAsync(IServiceProvider services, TextWriter output)
    {
        await output.WriteLineAsync("Catálogo e key ring migrados. Migrando os bancos de tenant...");
        var reports = await services.GetRequiredService<TenantMigrationRunner>().MigrateAllAsync(CancellationToken.None);
        foreach (var r in reports)
        {
            await output.WriteLineAsync(r.Success
                ? $"  OK     {r.Tenant,-20} {r.From ?? "(vazio)"} -> {r.To}  ({r.Duration.TotalSeconds:0.0}s)"
                : $"  FALHOU {r.Tenant,-20} {r.Error}");
        }

        var failed = reports.Count(r => !r.Success);
        // INT-12a CA 31: falha só em empresa de teste vira alerta, sem falhar o código de saída (o deploy das empresas reais segue).
        var failedReal = reports.Count(r => !r.Success && !r.Sandbox);
        if (failed > 0)
        {
            var details = string.Join(Environment.NewLine, reports.Select(r => (r.Success ? "OK     " : "FALHOU ") + r.Tenant + " " + (r.Error ?? r.To)));
            await services.GetRequiredService<IAlertSink>().RaiseAsync(new Alert(AlertKinds.MigrationFailed, null, "Migração falhou em " + failed + " de " + reports.Count + " tenant(s)", details));
        }

        await output.WriteLineAsync(failed == 0
            ? $"Migração concluída: {reports.Count} tenant(s)."
            : $"Migração com falha em {failed} de {reports.Count} tenant(s). A API responde 503 para eles até migrar.");
        return failedReal == 0 ? 0 : 2;
    }

    /// <summary>
    /// Único jeito de criar super admin (FND-13 CA 1): não há rota pública. O link de definição de senha aparece só
    /// aqui, uma vez, para quem tem acesso SSH ao servidor; o 2FA é configurado no primeiro login.
    /// </summary>
    private static async Task<int> CreatePlatformAdminAsync(IServiceProvider services, CliArguments args, TextWriter output)
    {
        var result = await services.GetRequiredService<BemAqui.Platform.Application.Auth.PlatformAuthService>().InviteAsync(args.Get("email") ?? string.Empty);
        if (result.IsFailure)
        {
            await output.WriteLineAsync("Super admin não criado: " + result.Error!.Message);
            return 1;
        }

        var host = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BemAqui.Host.Tenancy.PlatformHostOptions>>().Value.Host;
        await output.WriteLineAsync("Super admin criado. Abra o link abaixo para definir a senha (vale até " + result.Value.ExpiresAt.ToString("u", System.Globalization.CultureInfo.InvariantCulture) + " e não aparece de novo):");
        await output.WriteLineAsync("https://" + host + "/plataforma/definir-senha?token=" + Uri.EscapeDataString(result.Value.SetPasswordToken));
        await output.WriteLineAsync("No primeiro login, a configuração do 2FA é obrigatória.");
        return 0;
    }

    /// <summary>
    /// Alerta vindo de fora da API (FND-10 CA 14): o cron do backup chama <c>alert raise --kind backup_failed --summary ...</c>
    /// quando o backup falha, e o alerta segue o mesmo caminho dos outros (e-mail aos super admins, dedup de 30 min).
    /// </summary>
    private static async Task<int> RaiseAlertAsync(IServiceProvider services, CliArguments args, TextWriter output)
    {
        var kind = args.Get("kind");
        var summary = args.Get("summary");
        if (kind is null || !AlertKinds.External.Contains(kind) || string.IsNullOrWhiteSpace(summary))
        {
            await output.WriteLineAsync("Uso: alert raise --kind <" + string.Join("|", AlertKinds.External) + "> --summary \"texto\" [--details \"texto\"]");
            return 1;
        }

        await services.GetRequiredService<IAlertSink>().RaiseAsync(new Alert(kind, args.Get("tenant"), summary, args.Get("details")));
        await output.WriteLineAsync("Alerta enviado: " + kind + ".");
        return 0;
    }

    /// <summary>
    /// Link do convite do proprietário sem e-mail (FND-10b): como no <c>platform-admin create</c>, aparece só aqui, uma vez,
    /// para quem tem SSH no servidor. Gera um token novo; o link anterior (inclusive o do e-mail) deixa de valer.
    /// </summary>
    private static async Task<int> InviteOwnerAsync(IServiceProvider services, CliArguments args, TextWriter output)
    {
        var key = args.Get("key");
        var tenant = (await services.GetRequiredService<BemAqui.BuildingBlocks.Tenancy.ITenantDirectory>().GetActiveAsync()).FirstOrDefault(t => t.Key == key);
        if (tenant is null)
        {
            await output.WriteLineAsync("Tenant não encontrado ou não ativo. Uso: tenant invite-owner --key <chave>");
            return 1;
        }

        await using var scope = await services.GetRequiredService<BemAqui.BuildingBlocks.Tenancy.ITenantScopeFactory>().CreateScopeAsync(tenant);
        var link = await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Contracts.ITenantOwnerOnboarding>().IssueOwnerLinkAsync(scope.ServiceProvider, CancellationToken.None);
        if (link is null)
        {
            await output.WriteLineAsync("Não há convite pendente do proprietário: ele já criou a senha. Para recuperar o acesso, use \"Esqueci minha senha\".");
            return 1;
        }

        await output.WriteLineAsync("Convite do proprietário " + link.Email + ". Abra o link abaixo para criar a senha (vale até " + link.ExpiresAt.ToString("u", System.Globalization.CultureInfo.InvariantCulture) + " e não aparece de novo; links anteriores deixam de valer):");
        await output.WriteLineAsync(link.Link);
        return 0;
    }

    /// <summary><c>tenant status --key k</c>: imprime a situação do tenant; código 0 só se estiver Active (usado pelo demo-provisionar.sh).</summary>
    private static async Task<int> StatusAsync(IServiceProvider services, CliArguments args, TextWriter output)
    {
        var key = args.Get("key") ?? string.Empty;
        var tenant = await services.GetRequiredService<IProvisioningCatalog>().FindByKeyAsync(key, CancellationToken.None);
        if (tenant is null)
        {
            await output.WriteLineAsync("Tenant " + key + ": não existe.");
            return 3;
        }

        await output.WriteLineAsync("Tenant " + key + ": " + tenant.Status + (tenant.SchemaVersion is null ? string.Empty : " (schema " + tenant.SchemaVersion + ")"));
        return tenant.Status == BemAqui.Platform.Domain.TenantLifecycle.Active ? 0 : 2;
    }

    private static async Task<int> ProvisionAsync(IServiceProvider services, CliArguments args, TextWriter output)
    {
        var request = new ProvisionRequest(
            args.Get("key") ?? string.Empty,
            args.Get("legal-name") ?? string.Empty,
            args.Get("document"),
            args.Get("host") ?? string.Empty,
            args.Get("owner-email") ?? string.Empty,
            args.Get("plan"),
            args.Has("resume"),
            Sandbox: args.Has("sandbox"), // INT-12a CA 4: sem 2FA (quem roda a CLI já está no servidor); o host é montado pelo serviço
            // DEMO-02 CA 4: --demo-role showcase|lab|model --demo-branch <ramo>; a chave e o host saem do papel e do ramo.
            DemoRole: BemAqui.SharedKernel.DemoTenants.ParseRole(args.Get("demo-role")),
            DemoBranch: args.Get("demo-branch"));
        if (args.Get("demo-role") is { } role && request.DemoRole is null)
        {
            await output.WriteLineAsync("Papel de demonstração inválido: " + role + ". Use showcase, lab ou model.");
            return 1;
        }

        var result = await services.GetRequiredService<ProvisioningService>().ProvisionAsync(request);
        foreach (var step in result.Steps)
        {
            await output.WriteLineAsync($"  {step.Status,-12} {step.Step,-15} {step.Duration.TotalSeconds:0.0}s {step.Message}");
        }

        await output.WriteLineAsync(result.Success ? "Tenant provisionado." : "Provisionamento não concluído: " + result.Error);
        if (result.NextStep is not null)
        {
            await output.WriteLineAsync(result.NextStep);
        }

        return result.Success ? 0 : 1;
    }
}
