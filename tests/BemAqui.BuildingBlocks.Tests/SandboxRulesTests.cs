using System.Text.Json;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>INT-12a: regras puras do ambiente de teste (convite, CPF, falha fechada, host, aviso de exemplo).</summary>
public class SandboxRulesTests
{
    private static ResolvedTenant Tenant(bool sandbox) =>
        new(new TenantInfo(Guid.NewGuid(), sandbox ? "sbx-a" : "a", TenantStatus.Active), "A", null, "a.localhost", "x") { IsSandbox = sandbox, Kind = sandbox ? BemAqui.SharedKernel.TenantKind.Sandbox : BemAqui.SharedKernel.TenantKind.Live };

    private static readonly SandboxInvitePolicy Policy = new("dev@parceiro.test", ["Suporte@Integrador.test", "pessoa@gmail.com"], ["aprovada@outro.test"]);

    /// <summary>
    /// CA 14 e revisão de segurança (M2): o padrão é o endereço exato (Proprietário, contato técnico, aprovado); o domínio inteiro só o do contato técnico, e
    /// nunca webmail (nem quando o contato técnico é de webmail).
    /// </summary>
    [Theory]
    [InlineData("dev@parceiro.test", true)]
    [InlineData("DEV@Parceiro.test", true)]
    [InlineData("colega@parceiro.test", false)]
    [InlineData("suporte@integrador.test", true)]
    [InlineData("outro@integrador.test", true)]
    [InlineData("Outro@INTEGRADOR.test", true)]
    [InlineData("pessoa@gmail.com", true)]
    [InlineData("estranho@gmail.com", false)]
    [InlineData("aprovada@outro.test", true)]
    [InlineData("nao@outro.test", false)]
    [InlineData("parceiro.test", false)]
    [InlineData(null, false)]
    public void Convite_so_para_o_dominio_ou_endereco_aprovado(string? email, bool allowed) =>
        SandboxInviteRules.IsAllowed(email, Policy).Should().Be(allowed);

    /// <summary>M2: contato técnico num webmail novo da lista não abre o domínio.</summary>
    [Theory]
    [InlineData("globo.com")]
    [InlineData("r7.com")]
    [InlineData("zipmail.com.br")]
    [InlineData("mac.com")]
    [InlineData("pm.me")]
    [InlineData("tutanota.com")]
    [InlineData("gmx.de")]
    [InlineData("mail.ru")]
    public void Webmail_do_contato_tecnico_vale_so_o_endereco_exato(string domain)
    {
        var policy = new SandboxInvitePolicy("dev@parceiro.test", ["contato@" + domain], []);
        SandboxInviteRules.IsAllowed("contato@" + domain, policy).Should().BeTrue();
        SandboxInviteRules.IsAllowed("outra@" + domain, policy).Should().BeFalse();
    }

    /// <summary>CA 9 (P7b): só CPF da lista em empresa de teste; empresa real, CNPJ e CPF inválido seguem o caminho normal.</summary>
    [Fact]
    public void Cpf_fora_da_lista_e_recusado_so_em_empresa_de_teste()
    {
        SandboxDocuments.RefusesCpf(Tenant(true), "390.533.447-05").Should().BeTrue();
        SandboxDocuments.RefusesCpf(Tenant(true), "123.456.789-09").Should().BeFalse("está na lista de teste");
        SandboxDocuments.RefusesCpf(Tenant(false), "390.533.447-05").Should().BeFalse();
        SandboxDocuments.RefusesCpf(Tenant(true), SandboxDocuments.CompanyCnpj).Should().BeFalse();
        SandboxDocuments.RefusesCpf(Tenant(true), "111.111.111-11").Should().BeFalse("CPF inválido é da validação do cadastro");
        SandboxDocuments.TestCpfs.Should().OnlyContain(c => SharedKernel.BrazilianDocuments.IsValidCpf(c));
        SandboxDocuments.CustomerCnpjs.Append(SandboxDocuments.CompanyCnpj).Should().OnlyContain(c => SharedKernel.BrazilianDocuments.IsValidCnpj(c));
    }

    /// <summary>CA 10: saída barrada só sai de empresa real resolvida; sem tenant, recusa.</summary>
    [Fact]
    public void Saida_barrada_falha_fechada()
    {
        SandboxEffects.RefusesBarred((ResolvedTenant?)null).Should().BeTrue();
        SandboxEffects.RefusesBarred(Tenant(true)).Should().BeTrue();
        SandboxEffects.RefusesBarred(Tenant(false)).Should().BeFalse();
        SandboxEffects.RefusesBarred(new TenantContextHolder()).Should().BeTrue("holder sem tenant resolvido");
        var act = () => SandboxGuard.Require(new TenantContextHolder());
        act.Should().Throw<InvalidOperationException>();
    }

    /// <summary>CA 5: host montado pela chave; o sufixo é reservado (não serve para empresa real).</summary>
    [Fact]
    public void Host_fixo_e_sufixo_reservado()
    {
        var options = new SandboxOptions { HostSuffix = "sandbox.bemaquiapp.com.br" };
        options.HostFor("sbx-acme").Should().Be("sbx-acme.sandbox.bemaquiapp.com.br");
        options.IsReservedHost("loja.sandbox.bemaquiapp.com.br").Should().BeTrue();
        options.IsReservedHost("SANDBOX.bemaquiapp.com.br").Should().BeTrue();
        options.IsReservedHost("app.bemaquiapp.com.br").Should().BeFalse();
        new SandboxOptions().HostFor("sbx-acme").Should().BeEmpty("sem sufixo não há host");
        new SandboxOptions().Enabled.Should().BeFalse("desligado por padrão (I13)");
    }

    /// <summary>CA 29: o aviso de exemplo leva "sample": true no fim do envelope; o resource sai sem a marca; o aviso normal não muda.</summary>
    [Fact]
    public void Aviso_de_exemplo_leva_sample_e_o_normal_nao_muda()
    {
        var id = Guid.CreateVersion7();
        var connection = Guid.CreateVersion7();
        var at = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var normal = OutboundWebhookBody.Build(id, "ping", at, "a", connection, "{}", "/api/v1/integration/connection");
        var sample = OutboundWebhookBody.Build(id, "ping", at, "a", connection, "{}", OutboundWebhookBody.SamplePrefix + "/api/v1/integration/connection");

        using var plain = JsonDocument.Parse(normal);
        plain.RootElement.TryGetProperty("sample", out _).Should().BeFalse();
        using var marked = JsonDocument.Parse(sample);
        marked.RootElement.GetProperty("sample").GetBoolean().Should().BeTrue();
        marked.RootElement.GetProperty("resource").GetString().Should().Be("/api/v1/integration/connection");
        sample.AsSpan(0, normal.Length - 1).SequenceEqual(normal.AsSpan(0, normal.Length - 1)).Should().BeTrue("o campo novo entra só no fim");
    }

    /// <summary>M4: o aviso de empresa de teste leva "environment": "test" dentro do corpo assinado, no fim; o de empresa real não muda.</summary>
    [Fact]
    public void Aviso_de_empresa_de_teste_leva_o_ambiente_no_corpo_assinado()
    {
        var id = Guid.CreateVersion7();
        var connection = Guid.CreateVersion7();
        var at = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var live = OutboundWebhookBody.Build(id, "ping", at, "a", connection, "{}", "/api/v1/integration/connection");
        var test = OutboundWebhookBody.Build(id, "ping", at, "a", connection, "{}", "/api/v1/integration/connection", sandbox: true);
        var sample = OutboundWebhookBody.Build(id, "ping", at, "a", connection, "{}", OutboundWebhookBody.SamplePrefix + "/api/v1/integration/connection", sandbox: true);

        using var plain = JsonDocument.Parse(live);
        plain.RootElement.TryGetProperty("environment", out _).Should().BeFalse("empresa real: o corpo não muda");
        using var marked = JsonDocument.Parse(test);
        marked.RootElement.GetProperty("environment").GetString().Should().Be(OutboundWebhookSigner.EnvironmentTest);
        test.AsSpan(0, live.Length - 1).SequenceEqual(live.AsSpan(0, live.Length - 1)).Should().BeTrue("o campo novo entra só no fim");
        using var both = JsonDocument.Parse(sample);
        both.RootElement.EnumerateObject().Select(p => p.Name).TakeLast(2).Should().Equal("environment", "sample");
    }

    /// <summary>CA 29: os dados fictícios cobrem os campos do tipo e nenhum campo proibido.</summary>
    [Fact]
    public void Dados_do_aviso_de_exemplo_sao_os_campos_do_catalogo()
    {
        foreach (var type in OutboundWebhookCatalog.All)
        {
            var data = SandboxSampleEventService.SampleData(type, Guid.NewGuid(), DateTimeOffset.UtcNow);
            data.Keys.Should().BeEquivalentTo(type.Fields);
            data.Keys.Should().NotIntersectWith(OutboundWebhookCatalog.ForbiddenFields);
        }
    }

    private sealed class Recipients(params string[] users) : ISandboxAccountRecipients
    {
        public Task<bool> IsAccountRecipientAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult(users.Contains(email, StringComparer.OrdinalIgnoreCase));
    }

    private sealed class Services(ISandboxAccountRecipients? recipients) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ISandboxAccountRecipients) ? recipients : null;
    }

    private static TenantContextHolder Holder(bool? sandbox)
    {
        var holder = new TenantContextHolder();
        if (sandbox is { } value)
        {
            holder.Set(Tenant(value));
        }

        return holder;
    }

    private static Email.EmailLog Log(string template, string to = "dev@parceiro.test", string? cc = null) =>
        new() { To = to, Template = template, Model = "{}", Cc = cc };

    /// <summary>CA 14: em empresa de teste só sai e-mail de conta para usuário da empresa; empresa real não muda; sem tenant, não sai.</summary>
    [Fact]
    public async Task Email_de_empresa_de_teste_so_de_conta_para_usuario_da_empresa()
    {
        var users = new Services(new Recipients("dev@parceiro.test"));
        (await new Email.SandboxEmailGuard(Holder(false), users).SkipReasonAsync(Log("collection-reminder"), default)).Should().BeNull("empresa real não muda");
        var sandbox = new Email.SandboxEmailGuard(Holder(true), users);
        (await sandbox.SkipReasonAsync(Log("invite"), default)).Should().BeNull();
        (await sandbox.SkipReasonAsync(Log("password-reset"), default)).Should().BeNull();
        (await sandbox.SkipReasonAsync(Log("collection-reminder"), default)).Should().Be(SandboxErrors.EmailSkippedReason);
        (await sandbox.SkipReasonAsync(Log("invite", "fora@outro.test"), default)).Should().Be(SandboxErrors.EmailSkippedReason);
        (await sandbox.SkipReasonAsync(Log("invite", cc: "copia@parceiro.test"), default)).Should().Be(SandboxErrors.EmailSkippedReason);
        (await new Email.SandboxEmailGuard(Holder(true), new Services(null)).SkipReasonAsync(Log("invite"), default)).Should().Be(SandboxErrors.EmailSkippedReason);
        (await new Email.SandboxEmailGuard(Holder(null), users).SkipReasonAsync(Log("invite"), default)).Should().Be(SandboxErrors.EmailSkippedReason, "sem tenant, falha fechada");
    }
}
