using System.Linq.Expressions;
using BemAqui.DemoScripts;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Platform.Application.Demo;
using BemAqui.Platform.Application.Tenants;
using BemAqui.SharedKernel;
using Hangfire;
using Microsoft.AspNetCore.Identity;

namespace BemAqui.Host.Cli;

/// <summary>
/// Comandos dos ambientes de demonstração (DEMO-03), que só enfileiram: quem roda o roteiro é a API, que compõe todos os módulos e o relógio de escopo.
/// <list type="bullet">
/// <item><c>demo model build --branch &lt;ramo&gt; [--rebuild] [--password-file &lt;arquivo&gt;]</c>: a senha comum vem do arquivo (montado só leitura no container)
/// ou de <c>BQ_DEMO_PASSWORD</c>, fora do git; só o hash vai para a fila.</item>
/// <item><c>demo showcase restore --branch &lt;ramo&gt;</c>: restaura a vitrine agora.</item>
/// <item><c>demo lab reload --branch &lt;ramo&gt; --confirm-tenant lab-&lt;ramo&gt;</c>: recarrega o laboratório do modelo (o banco atual fica como <c>_antes</c>).</item>
/// </list>
/// Todo pedido vai para a auditoria do catálogo antes de enfileirar, e a recusa também (B6 da revisão do #484). Ramo com execução em andamento: recusa (M1).
/// </summary>
public static class DemoCommand
{
    public const string PasswordVariable = "BQ_DEMO_PASSWORD";

    /// <summary>Código de saída quando o ramo está ocupado (o equivalente ao 409 da Plataforma).</summary>
    public const int BusyExitCode = 2;

    public const string Usage = "Uso: demo model build --branch <ramo> [--rebuild] [--password-file <arquivo>] | demo showcase restore --branch <ramo> | "
        + "demo lab reload --branch <ramo> --confirm-tenant lab-<ramo>";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        var options = new CliArguments(args.Skip(3).ToList());
        var branch = options.Get("branch");
        if (args.Length < 3 || !DemoTenants.IsKnownBranch(branch))
        {
            await output.WriteLineAsync("Informe o ramo (" + string.Join(", ", DemoTenants.Branches) + ").\n" + Usage);
            return 1;
        }

        var jobs = services.GetRequiredService<IBackgroundJobClient>();
        var catalog = services.GetRequiredService<IDemoCatalog>();
        var audit = services.GetRequiredService<TenantAdminService>();
        var clock = services.GetRequiredService<TimeProvider>();

        async Task AuditAsync(string key, string action, object changes) => await audit.AuditAsync(key, action, null, "cli", changes, CancellationToken.None);

        async Task<bool> BusyAsync(string key, string action)
        {
            if (!await catalog.BranchBusyAsync(branch!, clock.GetUtcNow() - DemoActions.BusyWindow, CancellationToken.None))
            {
                return false;
            }

            await AuditAsync(key, action, new { key, code = DemoActions.BusyCode });
            await output.WriteLineAsync(DemoActions.BusyMessage + " Nada foi enfileirado.");
            return true;
        }

        switch (args[1], args[2])
        {
            case ("model", "build"):
            {
                var key = DemoTenants.KeyFor(DemoRole.Model, branch!);
                await AuditAsync(key, "DemoModelBuildRequested", new { key, rebuild = options.Has("rebuild") });
                if (await BusyAsync(key, "DemoModelBuildRefused"))
                {
                    return BusyExitCode;
                }

                var password = await ReadPasswordAsync(options.Get("password-file"));
                string? hash = null;
                if (password is not null)
                {
                    try
                    {
                        hash = DemoUsers.HashPassword(new PasswordHasher<User>(), password);
                    }
                    catch (ArgumentException ex)
                    {
                        await AuditAsync(key, "DemoModelBuildRefused", new { key, code = "demo_password" });
                        await output.WriteLineAsync(ex.Message + " Nada foi enfileirado.");
                        return 1;
                    }
                }

                var build = new DemoJobArgs(Guid.Empty, "cli", hash, options.Has("rebuild"), branch);
                Expression<Func<DemoModelBuildJob, Task>> call = j => j.ExecuteAsync(build, CancellationToken.None);
                await output.WriteLineAsync($"Modelo {key} na fila (job {jobs.Enqueue(call)}). Acompanhe em Plataforma → Tenants.");
                return 0;
            }

            case ("showcase", "restore"):
            {
                var key = DemoTenants.KeyFor(DemoRole.Showcase, branch!);
                await AuditAsync(key, "DemoShowcaseRestoreRequested", new { key });
                if (await catalog.FindDemoAsync(key, CancellationToken.None) is not { } showcase)
                {
                    await AuditAsync(key, "DemoShowcaseRestoreRefused", new { key, code = Error.Codes.NotFound });
                    await output.WriteLineAsync("Vitrine " + key + " não encontrada.");
                    return 1;
                }

                if (await BusyAsync(key, "DemoShowcaseRestoreRefused"))
                {
                    return BusyExitCode;
                }

                var restore = new DemoJobArgs(showcase.Id, "cli");
                Expression<Func<DemoShowcaseRestoreJob, Task>> call = j => j.ExecuteAsync(restore, CancellationToken.None);
                await output.WriteLineAsync($"Restauração de {showcase.Key} na fila (job {jobs.Enqueue(call)}).");
                return 0;
            }

            case ("lab", "reload"):
            {
                var key = DemoTenants.KeyFor(DemoRole.Lab, branch!);
                var typed = options.Get("confirm-tenant");
                await AuditAsync(key, "DemoLabReloadRequested", new { key, confirmation = typed is { Length: > 64 } ? typed[..64] : typed });
                if (typed != key)
                {
                    await AuditAsync(key, "DemoLabReloadRefused", new { key, code = "demo_confirmation" });
                    await output.WriteLineAsync("Para recarregar, repita a chave em --confirm-tenant " + key + ". O laboratório atual vira a cópia _antes. Nada foi enfileirado.");
                    return 1;
                }

                if (await catalog.FindDemoAsync(key, CancellationToken.None) is not { } lab)
                {
                    await AuditAsync(key, "DemoLabReloadRefused", new { key, code = Error.Codes.NotFound });
                    await output.WriteLineAsync("Laboratório " + key + " não encontrado.");
                    return 1;
                }

                if (await BusyAsync(key, "DemoLabReloadRefused"))
                {
                    return BusyExitCode;
                }

                var reload = new DemoJobArgs(lab.Id, "cli", Confirmation: key);
                Expression<Func<DemoLabReloadJob, Task>> call = j => j.ExecuteAsync(reload, CancellationToken.None);
                await output.WriteLineAsync($"Recarga de {lab.Key} na fila (job {jobs.Enqueue(call)}).");
                return 0;
            }

            default:
                await output.WriteLineAsync(Usage);
                return 1;
        }
    }

    private static async Task<string?> ReadPasswordAsync(string? file)
    {
        if (!string.IsNullOrWhiteSpace(file))
        {
            return (await File.ReadAllTextAsync(file)).Trim();
        }

        return Environment.GetEnvironmentVariable(PasswordVariable) is { Length: > 0 } value ? value : null;
    }
}
