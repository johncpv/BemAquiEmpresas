using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.WhatsApp;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>
/// ATD-06a CA 11, revisão de segurança E4: o hash do telefone na auditoria do opt-out é HMAC com pepper derivado de <c>Auth:SigningKey</c>, não o SHA-256
/// sem chave (que se reverte por força bruta nos telefones possíveis).
/// </summary>
public class PhoneAuditHashTests
{
    private static PhoneAuditHash With(byte value) => new(new TokenSigning(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:SigningKey"] = Convert.ToBase64String(Enumerable.Repeat(value, 32).ToArray()),
        }).Build(),
        new Env()));

    [Fact]
    public void Hash_do_telefone_depende_do_segredo_do_servidor_e_da_empresa()
    {
        var tenant = Guid.NewGuid();
        const string phone = "+5511999998888";
        var hash = With(1).Of(tenant, phone);

        hash.Should().StartWith(PhoneAuditHash.Prefix).And.HaveLength(PhoneAuditHash.Prefix.Length + 32);
        With(1).Of(tenant, phone).Should().Be(hash, "o mesmo segredo dá o mesmo hash (a auditoria liga os registros do mesmo telefone)");
        With(2).Of(tenant, phone).Should().NotBe(hash, "sem o segredo do servidor não se recalcula o hash");
        With(1).Of(Guid.NewGuid(), phone).Should().NotBe(hash, "outra empresa, outro hash");
        hash.Should().NotContain(IntegrationData.TermHash(tenant, "phone", phone), "não é mais o SHA-256 sem chave").And.NotContain("999998888");
        With(1).ToString().Should().Be(nameof(PhoneAuditHash), "o pepper nunca aparece em log");
    }

    private sealed class Env : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "testes";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
