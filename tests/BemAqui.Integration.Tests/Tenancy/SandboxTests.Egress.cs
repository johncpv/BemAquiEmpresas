using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Application;
using BemAqui.Finance.Infrastructure.Inter;
using BemAqui.Fiscal.Application;
using BemAqui.Identity.Application.Ai;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Tenancy;

/// <summary>Chamadas feitas aos falsos das saídas barradas (o teste confere que a lista fica vazia).</summary>
public sealed class SandboxEgressTraps
{
    public ConcurrentQueue<string> Calls { get; } = new();
}

/// <summary>
/// <c>SandboxEgressTests</c> (INT-12a CA 17; revisão de segurança, lacuna de teste): com os handlers HTTP das saídas barradas (Emissor, provedores de IA), o
/// handler mTLS do Inter e o transporte SMTP trocados por falsos que registram e falham se chamados, numa empresa de teste rodam as ações barradas e os jobs
/// recorrentes que tocam banco, nota, e-mail, WhatsApp e avisos. Nenhum falso é chamado.
/// </summary>
public partial class SandboxTests
{
    private sealed class TrapHandler(SandboxEgressTraps traps, string name) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            traps.Calls.Enqueue(name + " " + request.RequestUri);
            throw new InvalidOperationException("Saída barrada chamada na empresa de teste: " + name);
        }
    }

    private sealed class TrapInterFactory(SandboxEgressTraps traps) : IInterHandlerFactory
    {
        public HttpMessageHandler Create(X509Certificate2 clientCertificate)
        {
            traps.Calls.Enqueue("inter (handler mTLS montado)");
            return new TrapHandler(traps, "inter");
        }
    }

    private sealed class TrapTransport(SandboxEgressTraps traps) : IEmailTransport
    {
        public Task SendAsync(OutgoingEmail email, CancellationToken cancellationToken)
        {
            // E-mail de conta com a prova selada da guarda (o convite do Proprietário no provisionamento) é a única saída permitida (CA 10, M6).
            if (email.TenantId is { } tenantId && email.SandboxClearance?.Covers(email, tenantId) == true)
            {
                return Task.CompletedTask;
            }

            traps.Calls.Enqueue("smtp " + email.Content.Subject);
            throw new InvalidOperationException("SMTP chamado na empresa de teste.");
        }
    }

    /// <summary>Troca o handler primário de todo cliente HTTP nomeado de saída barrada (pela lista do CA 10) por um falso.</summary>
    private sealed class TrapBarredClients(SandboxEgressTraps traps) : IConfigureNamedOptions<HttpClientFactoryOptions>
    {
        private static readonly HashSet<string> Barred = SandboxEffects.HttpClients
            .Where(c => SandboxEffects.Find(c.Value).Kind == SandboxEgressKind.Barred).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);

        public void Configure(string? name, HttpClientFactoryOptions options)
        {
            if (name is not null && Barred.Contains(name))
            {
                options.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = new TrapHandler(traps, name));
            }
        }

        public void Configure(HttpClientFactoryOptions options) => Configure(Options.DefaultName, options);
    }

    private WebApplicationFactory<Program> EgressHost => tenancy.Shared("sandbox-egress", b => b
        .UseSetting("Platform:Sandbox:Enabled", "true")
        .UseSetting("Platform:Sandbox:HostSuffix", Suffix)
        .UseSetting("Platform:Sandbox:MaxTenants", "200") // a classe cria mais de 20 empresas de teste no mesmo catálogo; o teto padrão (P8) segue 20
        .ConfigureTestServices(s =>
        {
            var traps = tenancy.State<SandboxEgressTraps>();
            s.AddSingleton<IConfigureOptions<HttpClientFactoryOptions>>(new TrapBarredClients(traps));
            s.RemoveAll<IInterHandlerFactory>();
            s.AddSingleton<IInterHandlerFactory>(new TrapInterFactory(traps));
            s.RemoveAll<IEmailTransport>();
            s.AddSingleton<IEmailTransport>(new TrapTransport(traps));
            s.RemoveAll<Hangfire.IBackgroundJobClient>();
            s.AddSingleton<Hangfire.IBackgroundJobClient>(tenancy.State<Messaging.CapturingJobClient>());
        }));

    /// <summary>Jobs recorrentes que levam a banco, nota, e-mail, WhatsApp e avisos (os que podem gerar saída por tenant).</summary>
    private static readonly Type[] EgressRecurringJobs =
    [
        typeof(BemAqui.Finance.Application.InterBillingReconcileRecurringJob),
        typeof(BemAqui.Finance.Application.Statements.InterStatementImportRecurringJob),
        typeof(BemAqui.Finance.Application.InterCertificateExpiryRecurringJob),
        typeof(BemAqui.Finance.Application.CollectionRemindersRecurringJob),
        typeof(BemAqui.Finance.Application.OverdueReceivablesRecurringJob),
        typeof(BemAqui.Finance.Application.SubscriptionBillingRecurringJob),
        typeof(BemAqui.Fiscal.Application.Invoices.FiscalPendingCheckRecurringJob),
        typeof(BemAqui.Fiscal.Application.Certificates.FiscalCertificateExpiryRecurringJob),
        typeof(BemAqui.BuildingBlocks.Webhooks.OutboundWebhookSweepRecurringJob),
        typeof(BemAqui.BuildingBlocks.WhatsApp.WhatsAppSweepRecurringJob),
        typeof(BemAqui.Identity.Application.ConnectedApps.ConnectedAppDailyRecurringJob),
    ];

    [Fact]
    public async Task SandboxEgressTests_nenhum_falso_e_chamado_nas_acoes_nem_nos_jobs_recorrentes()
    {
        var sandbox = await SandboxAsync();
        var host = EgressHost;
        var traps = tenancy.State<SandboxEgressTraps>();
        var jobs = tenancy.State<Messaging.CapturingJobClient>();
        var resolver = host.Services.GetRequiredService<ITenantResolver>();
        resolver.Invalidate();
        var info = (await resolver.FindByIdAsync(sandbox.Id))!.Tenant;

        // Ações: cada ponto de decisão devolve a recusa certa, sem tocar nos falsos.
        Guid businessEmail;
        await using (var scope = await host.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var sp = scope.ServiceProvider;
            (await sp.GetRequiredService<BankIntegrationService>().EffectsAllowedAsync(Guid.NewGuid())).Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode, "boleto e extrato");
            (await sp.GetRequiredService<FiscalEmitterAccess>().CurrentAsync()).Value.Should().BeOfType<BemAqui.Fiscal.Application.Emitter.SimulatedFiscalEmitter>("NF-e: emissor simulado (INT-12b CA 6)");
            (await sp.GetRequiredService<OutboundSubscriptionService>().UpdateAsync(Guid.NewGuid(), new OutboundSubscriptionInput("https://x.test", null)))
                .Error!.Code.Should().Be(SandboxErrors.LiveOnlyCode, "webhook da empresa");
            foreach (var provider in sp.GetServices<IAiProvider>())
            {
                var ask = () => provider.CompleteAsync(new AiRequest("modelo", new Secret("chave"), "sistema", "pergunta", 10), CancellationToken.None);
                (await ask.Should().ThrowAsync<AiProviderException>()).Which.Kind.Should().Be(AiFailureKind.Unavailable);
            }

            businessEmail = sp.GetRequiredService<IEmailSender>().Enqueue("collection-reminder", "cliente@exemplo.invalid", new Dictionary<string, object?> { ["tenant_name"] = "Teste" });
            await sp.GetRequiredService<BemAquiDbContext>().SaveChangesAsync();
        }

        await ActivatorUtilities.CreateInstance<SendEmailJob>(host.Services).ExecuteAsync(sandbox.Id, new SendEmailArgs(businessEmail), CancellationToken.None);
        await using (var scope = await host.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            (await scope.ServiceProvider.GetRequiredService<BemAquiDbContext>().EmailLogs.AsNoTracking().SingleAsync(l => l.Id == businessEmail)).Status
                .Should().Be(EmailStatus.Skipped, "cobrança por e-mail não sai");
        }

        // Jobs recorrentes: rodam como o Hangfire rodaria; os jobs por tenant da empresa de teste que eles enfileiram rodam também (até 3 rodadas).
        var seen = jobs.Created.Count;
        foreach (var type in EgressRecurringJobs)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var recurring = ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
            await (Task)type.GetMethod("ExecuteAsync", [typeof(CancellationToken)])!.Invoke(recurring, [CancellationToken.None])!;
        }

        var failures = new List<string>();
        var ran = new List<string>();
        for (var round = 0; round < 3; round++)
        {
            var pending = jobs.Created.Skip(seen).ToList();
            seen = jobs.Created.Count;
            foreach (var (job, _) in pending.Where(c => c.Job.Args.Count > 0 && c.Job.Args[0] is Guid tenantId && tenantId == sandbox.Id))
            {
                ran.Add(job.Type.Name);
                try
                {
                    await using var scope = host.Services.CreateAsyncScope();
                    var instance = ActivatorUtilities.CreateInstance(scope.ServiceProvider, job.Type);
                    await (Task)job.Method.Invoke(instance, [.. job.Args])!;
                }
                catch (Exception ex) when ((ex is TargetInvocationException { InnerException: { } inner } ? inner : ex) is not SandboxRefusedException)
                {
                    failures.Add(job.Type.Name + ": " + (ex.InnerException ?? ex).Message);
                }
            }
        }

        traps.Calls.Should().BeEmpty("nenhuma saída barrada é chamada (jobs rodados: " + string.Join(", ", ran) + ")");
        failures.Should().BeEmpty();
    }
}
