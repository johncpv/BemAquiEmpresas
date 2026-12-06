using BemAqui.Marketplaces.Application.Health;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00d2: as regras puras da saúde (chip por conta, dias do acesso, título do aviso agrupado, e-mail agrupado), sem banco.</summary>
public class ChannelHealthRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly HealthThresholds Limits = new(15, 120, 7);

    private static HealthInputs Healthy() => new(ChannelAccountStatus.Connected, true, false, null, 0, 0, 0, null);

    [Fact]
    public void Conta_sem_problema_esta_tudo_certo()
    {
        var verdict = ChannelHealthRules.Evaluate(Healthy(), Limits, Now);
        verdict.Chip.Should().Be(HealthChip.Ok);
        verdict.Reason.Should().Be(HealthReasons.Ok);
    }

    [Fact]
    public void Canal_desligado_e_canal_nao_liberado_e_nao_parado_mesmo_com_acesso_vencido()
    {
        var verdict = ChannelHealthRules.Evaluate(Healthy() with { ChannelReleased = false, Status = ChannelAccountStatus.AccessExpired }, Limits, Now);
        verdict.Chip.Should().Be(HealthChip.NotReleased);
        verdict.Reason.Should().Be(HealthReasons.NotReleased);
    }

    [Theory]
    [InlineData(ChannelAccountStatus.AccessExpired, HealthReasons.AccessExpired)]
    [InlineData(ChannelAccountStatus.Paused, HealthReasons.AccountPaused)]
    public void Acesso_vencido_e_conta_pausada_ficam_parados(ChannelAccountStatus status, string reason)
    {
        var verdict = ChannelHealthRules.Evaluate(Healthy() with { Status = status }, Limits, Now);
        verdict.Chip.Should().Be(HealthChip.Stopped);
        verdict.Reason.Should().Be(reason);
    }

    [Fact]
    public void Fila_atrasada_pede_atencao_e_muito_atrasada_fica_parada()
    {
        ChannelHealthRules.Evaluate(Healthy() with { PendingDue = 142, DelayMinutes = 6 }, Limits, Now).Chip.Should().Be(HealthChip.Ok, "seis minutos de atraso ainda é normal");
        var attention = ChannelHealthRules.Evaluate(Healthy() with { PendingDue = 142, DelayMinutes = 20 }, Limits, Now);
        (attention.Chip, attention.Reason, attention.Count).Should().Be((HealthChip.Attention, HealthReasons.QueueDelayed, 142));
        var stopped = ChannelHealthRules.Evaluate(Healthy() with { PendingDue = 5, DelayMinutes = 300 }, Limits, Now);
        (stopped.Chip, stopped.Reason).Should().Be((HealthChip.Stopped, HealthReasons.QueueStopped));
    }

    [Fact]
    public void Aplicativo_pausado_e_do_nosso_lado_e_pede_so_atencao()
    {
        var verdict = ChannelHealthRules.Evaluate(Healthy() with { AppPaused = true }, Limits, Now);
        (verdict.Chip, verdict.Reason).Should().Be((HealthChip.Attention, HealthReasons.AppPaused));
    }

    [Fact]
    public void Canal_que_pediu_para_ir_devagar_diz_ate_quando_e_pausa_vencida_nao_conta()
    {
        var until = Now.AddMinutes(20);
        var verdict = ChannelHealthRules.Evaluate(Healthy() with { ThrottledUntil = until }, Limits, Now);
        (verdict.Chip, verdict.Reason, verdict.At).Should().Be((HealthChip.Attention, HealthReasons.Throttled, until));
        ChannelHealthRules.Evaluate(Healthy() with { ThrottledUntil = Now.AddMinutes(-1) }, Limits, Now).Chip.Should().Be(HealthChip.Ok);
    }

    [Fact]
    public void Problema_aberto_pede_atencao_e_acesso_a_vencer_conta_os_dias()
    {
        ChannelHealthRules.Evaluate(Healthy() with { OpenProblems = 12 }, Limits, Now).Reason.Should().Be(HealthReasons.CallsFailed);
        var expiring = ChannelHealthRules.Evaluate(Healthy() with { AccessDaysLeft = 3 }, Limits, Now);
        (expiring.Chip, expiring.Reason, expiring.Count).Should().Be((HealthChip.Attention, HealthReasons.AccessExpiring, 3));
        ChannelHealthRules.Evaluate(Healthy() with { AccessDaysLeft = 7 }, Limits, Now).Chip.Should().Be(HealthChip.Ok, "só avisa com menos de sete dias");
    }

    [Fact]
    public void Dias_que_faltam_arredondam_para_cima_e_sem_data_nao_ha_contagem()
    {
        ChannelHealthRules.DaysLeft(Now.AddDays(2).AddHours(1), Now).Should().Be(3);
        ChannelHealthRules.DaysLeft(Now.AddHours(2), Now).Should().Be(1);
        ChannelHealthRules.DaysLeft(Now.AddHours(-1), Now).Should().Be(0);
        ChannelHealthRules.DaysLeft(null, Now).Should().BeNull();
    }

    [Fact]
    public void Aviso_de_chamadas_que_falharam_vem_agrupado_com_a_conta()
    {
        SyncRunner.FailureTitle(1, "Loja Exemplo").Should().StartWith("1 chamada falhou na conta Loja Exemplo");
        SyncRunner.FailureTitle(12, "Loja Exemplo").Should().StartWith("12 chamadas falharam na conta Loja Exemplo").And.NotContainAny("token", "429", "rate limit", "dead letter");
    }

    [Fact]
    public void Titulo_do_email_agrupa_pelo_numero_de_pedidos()
    {
        UrgentEventNotifier.Headline(HealthKinds.SoldWithoutStock, 3, "Loja").Should().Be("3 pedidos vendidos sem saldo na conta Loja");
        UrgentEventNotifier.Headline(HealthKinds.SoldWithoutStock, 1, "Loja").Should().Be("1 pedido vendido sem saldo na conta Loja");
        UrgentEventNotifier.Headline(HealthKinds.ShippingDeadline, 2, "Loja").Should().Contain("prazo de despacho vencendo");
    }

    [Fact]
    public void So_dois_tipos_sao_urgentes_e_a_conta_nasce_com_os_dois_ligados()
    {
        HealthKinds.Urgent.Should().BeEquivalentTo([HealthKinds.SoldWithoutStock, HealthKinds.ShippingDeadline]);
        HealthKinds.IsUrgent(HealthKinds.CallFailed).Should().BeFalse();
        var account = ChannelAccount.Connect("test", "S1", "Loja", null, Now).Value;
        account.WantsEmailFor(HealthKinds.SoldWithoutStock).Should().BeTrue();
        account.WantsEmailFor(HealthKinds.ShippingDeadline).Should().BeTrue();
        account.WantsEmailFor(HealthKinds.CallFailed).Should().BeFalse();
        account.SetEmailNotices(false, true).IsSuccess.Should().BeTrue();
        account.WantsEmailFor(HealthKinds.SoldWithoutStock).Should().BeFalse();
        account.WantsEmailFor(HealthKinds.ShippingDeadline).Should().BeTrue();
        account.Disconnect(Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        account.SetEmailNotices(true, true).IsFailure.Should().BeTrue("conta desconectada não muda");
    }
}
