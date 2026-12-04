using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00a CA 13: a máquina de estados da conta do canal (fluxos §1.1). Só as transições declaradas; <c>Disconnected</c> é final.</summary>
public class ChannelAccountRulesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Person = Guid.CreateVersion7();

    private static ChannelAccount Account(ChannelAccountStatus status)
    {
        var account = ChannelAccount.Connect("test", "S-1", "Loja Teste", Person, At).Value;
        switch (status)
        {
            case ChannelAccountStatus.Paused:
                account.Pause(Person, At);
                break;
            case ChannelAccountStatus.AccessExpired:
                account.MarkAccessExpired("revogado no canal");
                break;
            case ChannelAccountStatus.Disconnected:
                account.Disconnect(Person, At);
                break;
        }

        account.Status.Should().Be(status);
        return account;
    }

    [Fact]
    public void Conta_nasce_conectada_com_as_tres_chaves_desligadas()
    {
        var account = Account(ChannelAccountStatus.Connected);
        account.ImportOrdersEnabled.Should().BeFalse();
        account.PublishStockEnabled.Should().BeFalse();
        account.PublishPriceEnabled.Should().BeFalse();
        account.PausedBy.Should().BeNull();
    }

    [Theory]
    [InlineData(ChannelAccountStatus.Connected, "Pause", true, ChannelAccountStatus.Paused)]
    [InlineData(ChannelAccountStatus.Paused, "Pause", false, ChannelAccountStatus.Paused)]
    [InlineData(ChannelAccountStatus.AccessExpired, "Pause", false, ChannelAccountStatus.AccessExpired)]
    [InlineData(ChannelAccountStatus.Disconnected, "Pause", false, ChannelAccountStatus.Disconnected)]
    [InlineData(ChannelAccountStatus.Paused, "Resume", true, ChannelAccountStatus.Connected)]
    [InlineData(ChannelAccountStatus.Connected, "Resume", false, ChannelAccountStatus.Connected)]
    [InlineData(ChannelAccountStatus.AccessExpired, "Resume", false, ChannelAccountStatus.AccessExpired)]
    [InlineData(ChannelAccountStatus.Disconnected, "Resume", false, ChannelAccountStatus.Disconnected)]
    [InlineData(ChannelAccountStatus.Connected, "Expire", true, ChannelAccountStatus.AccessExpired)]
    [InlineData(ChannelAccountStatus.Paused, "Expire", false, ChannelAccountStatus.Paused)]
    [InlineData(ChannelAccountStatus.Disconnected, "Expire", false, ChannelAccountStatus.Disconnected)]
    [InlineData(ChannelAccountStatus.AccessExpired, "Reauthorize", true, ChannelAccountStatus.Connected)]
    [InlineData(ChannelAccountStatus.Connected, "Reauthorize", false, ChannelAccountStatus.Connected)]
    [InlineData(ChannelAccountStatus.Paused, "Reauthorize", false, ChannelAccountStatus.Paused)]
    [InlineData(ChannelAccountStatus.Connected, "Disconnect", true, ChannelAccountStatus.Disconnected)]
    [InlineData(ChannelAccountStatus.Paused, "Disconnect", true, ChannelAccountStatus.Disconnected)]
    [InlineData(ChannelAccountStatus.AccessExpired, "Disconnect", true, ChannelAccountStatus.Disconnected)]
    [InlineData(ChannelAccountStatus.Disconnected, "Disconnect", false, ChannelAccountStatus.Disconnected)]
    public void So_as_transicoes_dos_fluxos_valem(ChannelAccountStatus from, string action, bool allowed, ChannelAccountStatus expected)
    {
        var account = Account(from);
        var result = action switch
        {
            "Pause" => account.Pause(Person, At),
            "Resume" => account.Resume(),
            "Expire" => account.MarkAccessExpired(null),
            "Reauthorize" => account.Reauthorize(),
            _ => account.Disconnect(Person, At),
        };

        result.IsSuccess.Should().Be(allowed);
        if (!allowed)
        {
            result.Error!.Code.Should().Be("invalid_status_transition");
        }

        account.Status.Should().Be(expected);
    }

    [Fact]
    public void Pausar_guarda_quem_e_quando_e_retomar_limpa()
    {
        var account = Account(ChannelAccountStatus.Connected);
        account.Pause(Person, At);
        account.PausedBy.Should().Be(Person);
        account.PausedAt.Should().Be(At);
        account.Resume();
        account.PausedBy.Should().BeNull();
        account.PausedAt.Should().BeNull();
    }

    [Fact]
    public void Conta_desconectada_nao_aceita_parametros()
    {
        var account = Account(ChannelAccountStatus.Disconnected);
        account.SetParameters("Outro nome", null, null).Error!.Code.Should().Be("invalid_status_transition");
    }

    [Fact]
    public void Apelido_do_ERP_vazio_volta_ao_do_canal_e_o_invalido_e_recusado()
    {
        var account = Account(ChannelAccountStatus.Connected);
        account.SetParameters("  Loja principal  ", null, null).IsSuccess.Should().BeTrue();
        account.DisplayName.Should().Be("Loja principal");
        account.SetParameters("  ", null, null).IsSuccess.Should().BeTrue();
        account.DisplayName.Should().Be("Loja Teste");
        account.SetParameters("linha 1\nlinha 2", null, null).Error!.Fields.Should().ContainKey("label");
        account.SetParameters(new string('a', 81), null, null).IsFailure.Should().BeTrue();
    }

    [Theory]
    [InlineData("test", "S-1", "Loja", true)]
    [InlineData("Test", "S-1", "Loja", false)]
    [InlineData("t", "S-1", "Loja", false)]
    [InlineData("test", "S/1", "Loja", false)]
    [InlineData("test", "", "Loja", false)]
    [InlineData("test", "S-1", "Loja\tTeste", false)]
    public void Conectar_confere_os_valores_que_vem_do_canal(string channel, string seller, string nickname, bool ok) =>
        ChannelAccount.Connect(channel, seller, nickname, Person, At).IsSuccess.Should().Be(ok);

    [Theory]
    [InlineData("duas\nlinhas")]
    [InlineData("com‮invisível")]
    public void Motivo_do_acesso_vencido_fora_da_forma_e_recusado(string reason)
    {
        var account = Account(ChannelAccountStatus.Connected);
        account.MarkAccessExpired(reason).IsSuccess.Should().BeFalse();
        account.Status.Should().Be(ChannelAccountStatus.Connected);
        account.MarkAccessExpired(new string('a', 201)).IsSuccess.Should().BeFalse("o motivo nunca é cortado");
        account.Status.Should().Be(ChannelAccountStatus.Connected);
        account.MarkAccessExpired("revogado no canal").IsSuccess.Should().BeTrue();
        account.StatusReason.Should().Be("revogado no canal");
    }
}
