using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00p2, unidade: a regra da emissão sem clique (consentimento, quedas sozinhas, pausa da conta e geral, teto diário e falhas seguidas).</summary>
public class ChannelAutoInvoiceRulesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Person = Guid.CreateVersion7();

    private static ChannelAccount Consented(int count = 10, decimal amount = 1000m, int failures = 3)
    {
        var account = ChannelAccount.Connect("test", "S-1", "Loja Teste", Person, At).Value;
        account.GrantAutoInvoice(Person, At, count, amount, failures).IsSuccess.Should().BeTrue();
        return account;
    }

    [Fact]
    public void Conta_nasce_sem_consentimento_e_sem_consentimento_nada_emite()
    {
        var account = ChannelAccount.Connect("test", "S-1", "Loja Teste", Person, At).Value;
        account.AutoInvoice.Should().BeFalse();
        ChannelAutoInvoiceRules.Blocker(account, null).Should().Be(ChannelAutoInvoiceRules.NoConsent);
    }

    [Fact]
    public void Consentimento_grava_quem_quando_e_o_texto_e_so_com_limites_validos_e_conta_conectada()
    {
        var account = ChannelAccount.Connect("test", "S-1", "Loja Teste", Person, At).Value;
        account.GrantAutoInvoice(Person, At, 0, 100m, 3).IsSuccess.Should().BeFalse("teto de notas obrigatório");
        account.GrantAutoInvoice(Person, At, 10, 0m, 3).IsSuccess.Should().BeFalse("teto de valor obrigatório");
        account.GrantAutoInvoice(Person, At, 10, 100.001m, 3).IsSuccess.Should().BeFalse("centavos");
        account.GrantAutoInvoice(Person, At, 10, 100m, 0).IsSuccess.Should().BeFalse("falhas seguidas de 1 a 10");
        account.AutoInvoice.Should().BeFalse();

        account.GrantAutoInvoice(Person, At, 10, 100m, 3).IsSuccess.Should().BeTrue();
        (account.AutoInvoiceBy, account.AutoInvoiceAt, account.AutoInvoiceTerms).Should().Be((Person, At, ChannelAutoInvoiceRules.Terms));
        ChannelAutoInvoiceRules.Blocker(account, null).Should().BeNull();

        account.Pause(Person, At).IsSuccess.Should().BeTrue();
        ChannelAutoInvoiceRules.Blocker(account, null).Should().Be(ChannelAutoInvoiceRules.NotConnected, "conta pausada não emite");
    }

    [Theory]
    [InlineData("Expire", ChannelAutoInvoiceRules.FellAccessExpired)]
    [InlineData("Exit", ChannelAutoInvoiceRules.FellAccessExpired)]
    [InlineData("Disconnect", ChannelAutoInvoiceRules.FellDisconnected)]
    [InlineData("Release", ChannelAutoInvoiceRules.FellDisconnected)]
    public void Consentimento_cai_sozinho_com_o_acesso_vencido_ou_a_conta_desconectada(string how, string reason)
    {
        var account = Consented();
        _ = how switch
        {
            "Expire" => account.MarkAccessExpired("revogado no canal", At).IsSuccess,
            "Exit" => account.EndAccessOnExit(At),
            "Disconnect" => account.Disconnect(Person, At).IsSuccess,
            _ => account.ReleaseByPlatform(At),
        };

        (account.AutoInvoice, account.AutoInvoiceEndReason).Should().Be((false, reason));
        ChannelAutoInvoiceRules.Blocker(account, null).Should().Be(ChannelAutoInvoiceRules.NoConsent);
        account.Reauthorize().IsSuccess.Should().Be(how is "Expire" or "Exit");
        account.AutoInvoice.Should().BeFalse("reautorizar não devolve o consentimento: é preciso autorizar de novo");
    }

    [Fact]
    public void Copia_de_outro_ambiente_e_reautorizar_encerram_o_consentimento()
    {
        var account = ChannelAccount.Connect("test", "S-1", "Loja Teste", Person, At, originEnvironment: "prod").Value;
        account.GrantAutoInvoice(Person, At, 10, 1000m, 3).IsSuccess.Should().BeTrue();
        account.PauseIfFromOtherEnvironment("copia", At).Should().BeTrue();
        (account.AutoInvoice, account.AutoInvoiceEndReason).Should().Be((false, ChannelAutoInvoiceRules.FellOtherEnvironment));
        account.Reauthorize("copia").IsSuccess.Should().BeTrue();
        account.AutoInvoice.Should().BeFalse("revisão M1: reautorizar a cópia não religa a emissão sem clique");

        var same = Consented();
        same.Reauthorize().IsSuccess.Should().BeTrue();
        (same.AutoInvoice, same.AutoInvoiceEndReason).Should().Be((false, ChannelAutoInvoiceRules.FellReauthorized));
    }

    [Fact]
    public void Revogado_nao_emite_e_pausa_da_conta_ou_geral_segura_na_hora()
    {
        var account = Consented();
        ChannelAutoInvoiceRules.Blocker(account, At).Should().Be(ChannelAutoInvoiceRules.GeneralPaused);

        account.PauseAutoInvoice(Person, At, "Pausada por pessoa.").Should().BeTrue();
        account.PauseAutoInvoice(Person, At, "de novo").Should().BeFalse();
        ChannelAutoInvoiceRules.Blocker(account, null).Should().Be(ChannelAutoInvoiceRules.AccountPaused);

        account.GrantAutoInvoice(Person, At.AddHours(1), 10, 1000m, 3).IsSuccess.Should().BeTrue("retomar é autorizar de novo");
        ChannelAutoInvoiceRules.Blocker(account, null).Should().BeNull();

        account.EndAutoInvoice(Person, At, ChannelAutoInvoiceRules.Revoked).Should().BeTrue();
        (account.AutoInvoice, account.AutoInvoiceEndedBy).Should().Be((false, Person));
        ChannelAutoInvoiceRules.Blocker(account, null).Should().Be(ChannelAutoInvoiceRules.NoConsent);
    }

    [Theory]
    [InlineData(3, 1000, 2, 600, 300, true)]
    [InlineData(3, 1000, 3, 600, 1, false)]
    [InlineData(3, 1000, 2, 800, 300, false)]
    [InlineData(3, 1000, 2, 700, 300, true)]
    public void Teto_diario_de_notas_e_de_valor(int count, int amount, int todayCount, int todayAmount, int next, bool fits) =>
        (ChannelAutoInvoiceRules.CapBlocker(count, amount, todayCount, todayAmount, next) is null).Should().Be(fits);

    [Fact]
    public void Falhas_seguidas_pausam_a_conta_e_a_nota_emitida_zera()
    {
        var account = Consented(failures: 2);
        account.RecordAutoInvoiceAttempt(failed: true, At).Should().BeFalse();
        account.RecordAutoInvoiceAttempt(failed: false, At).Should().BeFalse();
        account.AutoInvoiceFailures.Should().Be(0);
        account.RecordAutoInvoiceAttempt(failed: true, At).Should().BeFalse();
        account.RecordAutoInvoiceAttempt(failed: true, At).Should().BeTrue("a segunda falha seguida pausa");
        (account.AutoInvoicePausedAt, account.AutoInvoicePausedBy).Should().Be((At, (Guid?)null));
        ChannelAutoInvoiceRules.Blocker(account, null).Should().Be(ChannelAutoInvoiceRules.AccountPaused);
    }

    [Fact]
    public void Pedido_tomado_uma_vez_e_solto_so_na_falha_antes_da_SEFAZ()
    {
        var order = (ChannelOrder)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ChannelOrder));
        order.ClaimAutoInvoice(300m, At).Should().BeTrue();
        order.ClaimAutoInvoice(300m, At).Should().BeFalse("outra réplica não toma o mesmo pedido");
        order.RecordAutoInvoice("Authorized", release: false, At);
        order.AutoInvoiceClaimedAt.Should().Be(At);
        order.RecordAutoInvoice("Failed", release: true, At);
        (order.AutoInvoiceClaimedAt, order.AutoInvoiceAmount).Should().Be(((DateTimeOffset?)null, (decimal?)null));
    }
}
