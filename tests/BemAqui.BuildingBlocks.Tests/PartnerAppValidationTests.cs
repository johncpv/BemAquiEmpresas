using BemAqui.BuildingBlocks.Integration;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>INT-11 CA 6: a validação da gravação pela plataforma (<see cref="PartnerAppRules.Validate"/>) e a carga (<see cref="PartnerAppRules.Load"/>) concordam.</summary>
public class PartnerAppValidationTests
{
    private static PartnerAppRecord Valid(string clientId = "aplicativo-exemplo") =>
        new(clientId, "Aplicativo Exemplo", AppStatus.Homologated, ["https://exemplo.test/cb"], "https://exemplo.test/iniciar", string.Empty, [], ["parties.view"], [], false, []);

    /// <summary>Propriedade: todo registro aceito por <c>Validate</c> carrega em <c>Load</c> sem problema nenhum (variações geradas com semente fixa).</summary>
    [Fact]
    public void Todo_registro_aceito_pela_validacao_carrega_sem_problema()
    {
        var random = new Random(20261203);
        string[] scopes = ["parties.view", "finance.view", "finance.create", "subscriptions.view", "settings.edit", "conecta.send_whatsapp", "nao.existe", "kiosk.view"];
        string[] urls = ["https://exemplo.test/cb", "http://exemplo.test/cb", "https://exemplo.test/cb#x", "https://u:p@exemplo.test/cb", "https://*.exemplo.test/cb", "nao-e-url"];
        string[] events = ["billing_slip.issued", "billing_slip.paid", "ping", "nao.existe", "app.disconnected"];
        var accepted = 0;

        // Em 3 de 4 vezes cada campo fica com o valor válido (o primeiro da lista), para a geração produzir muitos registros aceitos.
        string Pick(string[] values) => random.Next(4) == 0 ? values[random.Next(values.Length)] : values[0];
        for (var i = 0; i < 2000; i++)
        {
            var record = Valid("ex-" + i) with
            {
                RedirectUris = [.. Enumerable.Range(0, random.Next(4) == 0 ? random.Next(0, 3) : 1).Select(_ => Pick(urls))],
                StartUrl = Pick(urls),
                AllowedScopes = [.. Enumerable.Range(0, random.Next(4) == 0 ? random.Next(0, 3) : 1).Select(_ => Pick(scopes))],
                EventTypes = [.. Enumerable.Range(0, random.Next(4) == 0 ? 1 : 0).Select(_ => events[random.Next(events.Length)])],
                WebhookUrl = random.Next(3) == 0 ? "https://8.8.8.8/avisos" : string.Empty,
            };
            if (PartnerAppRules.Validate(record).Count > 0)
            {
                continue;
            }

            accepted++;
            var load = PartnerAppRules.Load(record);
            load.Definition.Should().NotBeNull(string.Join(" | ", load.Problems));
            load.Problems.Should().BeEmpty(record.ToString());
            load.Definition!.AllowedScopes.Should().BeEquivalentTo(record.AllowedScopes, "a carga não tira nada do que a validação aceitou");
        }

        accepted.Should().BeGreaterThan(50, "a geração precisa produzir registros válidos para o teste valer");
    }

    [Theory]
    [InlineData("conecta", "clientId")]
    [InlineData("conecta-sync", "clientId")]
    [InlineData("bemaqui-app", "clientId")]
    [InlineData("teste-x1", "clientId")]
    [InlineData("outro-x1", "clientId")]
    [InlineData("Maiuscula", "clientId")]
    [InlineData("ab", "clientId")]
    public void Client_id_reservado_ou_fora_do_formato_e_recusado(string clientId, string field) =>
        PartnerAppRules.Validate(Valid(clientId), new PartnerAppValidationContext("conecta", [])).Should().ContainKey(field);

    [Theory]
    [InlineData("Conecta Pagamentos")]
    [InlineData("Bem Aqui Cobranças")]
    [InlineData("Bém-Aquí")]
    [InlineData("Аplicativo")] // "А" cirílico, parecido com o latino
    [InlineData("App​nome")] // caractere invisível
    [InlineData(" Aplicativo")] // sem aparar
    [InlineData("A")]
    public void Nome_com_marca_do_bemaqui_outro_alfabeto_ou_invisivel_e_recusado(string name) =>
        PartnerAppRules.Validate(Valid() with { Name = name }).Should().ContainKey("name");

    [Fact]
    public void Nome_latino_com_acento_e_pontuacao_basica_passa_e_a_chave_ignora_caixa_acento_e_espaco()
    {
        PartnerAppRules.Validate(Valid() with { Name = "Ação & Cia. (Sul) - O'Brien/Teste" }).Should().BeEmpty();
        PartnerAppRules.NameKey("Aplicativo  Éxemplo").Should().Be(PartnerAppRules.NameKey("aplicativo exemplo"));
    }

    [Fact]
    public void Escopo_proibido_derruba_a_gravacao_com_o_codigo_na_mensagem_e_aviso_sem_endereco_e_recusado()
    {
        PartnerAppRules.Validate(Valid() with { AllowedScopes = ["parties.view", "settings.edit"] })["allowedScopes"]
            .Should().Be("O escopo settings.edit não pode ser dado a aplicativo parceiro.");
        PartnerAppRules.Validate(Valid() with { AllowedScopes = ["finance.view"], EventTypes = ["billing_slip.issued"] }).Should().ContainKey("eventTypes");
    }

    [Fact]
    public void Endereco_de_avisos_da_plataforma_ou_de_empresa_e_recusado()
    {
        var context = new PartnerAppValidationContext("conecta", ["app.exemplo.com.br", "8.8.4.4"]);
        PartnerAppRules.Validate(Valid() with { WebhookUrl = "https://8.8.4.4/avisos" }, context).Should().ContainKey("webhookUrl");
        PartnerAppRules.Validate(Valid() with { WebhookUrl = "https://10.0.0.1/avisos" }).Should().ContainKey("webhookUrl", "rede privada");
        PartnerAppRules.Validate(Valid() with { WebhookUrl = "https://avisos.exemplo.test/avisos" }, context).Should().BeEmpty();
    }

    /// <summary>Revisão B4: a lista proibida compara pela forma canônica (caixa, ponto final, IDN) e o parceiro não usa IP literal nem ponto final.</summary>
    [Theory]
    [InlineData("https://APP.Exemplo.com.br/avisos")]
    [InlineData("https://app.exemplo.com.br./avisos")]
    [InlineData("https://xn--caf-dma.exemplo.com.br/avisos")]
    [InlineData("https://café.exemplo.com.br/avisos")]
    [InlineData("https://8.8.8.8/avisos")]
    [InlineData("https://[2001:4860:4860::8888]/avisos")]
    [InlineData("https://avisos.exemplo.test./avisos")]
    public void Host_proibido_em_outra_forma_ou_IP_literal_e_recusado(string url)
    {
        var context = new PartnerAppValidationContext("conecta", ["app.exemplo.com.br", "café.exemplo.com.br"]);
        PartnerAppRules.Validate(Valid() with { WebhookUrl = url }, context).Should().ContainKey("webhookUrl");
    }

    [Fact]
    public void Forma_canonica_do_host_ignora_caixa_ponto_final_e_IDN()
    {
        PartnerAppRules.NormalizeHost("App.Exemplo.COM.").Should().Be("app.exemplo.com");
        PartnerAppRules.NormalizeHost("café.exemplo.com").Should().Be(PartnerAppRules.NormalizeHost("xn--caf-dma.exemplo.com")).And.Be("xn--caf-dma.exemplo.com");
        PartnerAppRules.IsForbiddenHost("APP.exemplo.com.br.", ["app.exemplo.com.br"]).Should().BeTrue();
        PartnerAppRules.IsForbiddenHost("outro.exemplo.com.br", ["app.exemplo.com.br"]).Should().BeFalse();
        PartnerAppRules.NormalizeHost("não é host").Should().BeEmpty();
    }
}
