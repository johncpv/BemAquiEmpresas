using BemAqui.BuildingBlocks.Jobs;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00d1: as regras puras da fila (junção, esquema do <c>payload</c>, espera, tempo pedido pelo canal, fatia de aviso, reenvio), sem banco.</summary>
public class ChannelQueueRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 30, TimeSpan.Zero);

    [Fact]
    public void Tempo_da_chamada_ao_canal_fica_bem_abaixo_da_reserva_do_pedido()
    {
        var defaults = new BemAqui.Marketplaces.Application.Queue.ChannelQueueOptions();
        defaults.EffectiveCallTimeout.TotalSeconds.Should().BeLessThanOrEqualTo(defaults.LeaseSeconds / 3.0, "a chamada acaba antes de o pedido em execução ser tratado como perdido");
        var absurd = new BemAqui.Marketplaces.Application.Queue.ChannelQueueOptions { CallTimeoutSeconds = 100_000, LeaseSeconds = 90 };
        absurd.EffectiveCallTimeout.TotalSeconds.Should().BeLessThanOrEqualTo(30, "configuração absurda é limitada a um terço da reserva");
    }

    [Fact]
    public void Fila_dos_canais_existe_e_fica_na_lista_de_filas_do_servidor_unico()
    {
        JobQueues.Channels.Should().Be("channels");
        JobQueues.All.Should().Contain(JobQueues.Channels).And.Contain([JobQueues.Outbox, JobQueues.Fiscal]);
    }

    [Theory]
    [InlineData("sweep", true)]
    [InlineData("orders.fetch", true)]
    [InlineData("stock_publish", true)]
    [InlineData("Orders", false)]
    [InlineData("x", false)]
    [InlineData("1abc", false)]
    [InlineData("a b", false)]
    [InlineData("a-b", false)]
    public void Tipo_do_pedido_e_texto_conferido_no_dominio(string kind, bool valid) => SyncKinds.IsKind(kind).Should().Be(valid);

    [Theory]
    [InlineData("MLB123-4", true)]
    [InlineData("a:b|c.d_e", true)]
    [InlineData("", false)]
    [InlineData("com espaco", false)]
    [InlineData("nome@exemplo.com", false)]
    [InlineData("../x", false)]
    public void Chave_do_pedido_e_id_de_recurso_nunca_texto_livre(string key, bool valid) => SyncKinds.IsKey(key).Should().Be(valid);

    [Fact]
    public void Criar_pedido_de_tipo_desconhecido_ou_chave_invalida_e_recusado()
    {
        SyncRequest.Create(Guid.NewGuid(), "Tipo Ruim", "k1", "{}", SyncPriority.Stock, SyncRequestOrigin.System, Now, Now).IsFailure.Should().BeTrue();
        SyncRequest.Create(Guid.NewGuid(), "test.stock", "k 1", "{}", SyncPriority.Stock, SyncRequestOrigin.System, Now, Now).IsFailure.Should().BeTrue();
        SyncRequest.Create(Guid.NewGuid(), "test.stock", "k1", "{}", SyncPriority.Stock, SyncRequestOrigin.System, Now, Now).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Payload_so_leva_as_chaves_do_esquema_e_so_ids()
    {
        string[] allowed = ["item", "page"];
        SyncPayload.Validate(new Dictionary<string, string> { ["item"] = "A-1", ["page"] = "2" }, allowed).Value.Should().Be("{\"item\":\"A-1\",\"page\":\"2\"}");
        SyncPayload.Validate(null, allowed).Value.Should().Be("{}");
        SyncPayload.Validate(new Dictionary<string, string> { ["item"] = "A-1", ["email"] = "x" }, allowed).IsFailure.Should().BeTrue("chave fora do esquema");
        SyncPayload.Validate(new Dictionary<string, string> { ["item"] = "Maria da Silva, rua 1" }, allowed).IsFailure.Should().BeTrue("texto livre não é id");
        SyncPayload.Validate(new Dictionary<string, string> { ["item"] = new string('a', 130) }, allowed).IsFailure.Should().BeTrue();
        SyncPayload.Read("{\"item\":\"A-1\"}")["item"].Should().Be("A-1");
        SyncPayload.Read(null).Should().BeEmpty();
    }

    [Fact]
    public void Espera_cresce_com_variacao_e_respeita_o_teto()
    {
        var baseDelay = TimeSpan.FromSeconds(30);
        var max = TimeSpan.FromMinutes(15);
        SyncPolicy.Backoff(1, baseDelay, max, 0).Should().Be(TimeSpan.FromSeconds(30));
        SyncPolicy.Backoff(2, baseDelay, max, 0).Should().Be(TimeSpan.FromSeconds(60));
        SyncPolicy.Backoff(3, baseDelay, max, 0).Should().Be(TimeSpan.FromSeconds(120));
        SyncPolicy.Backoff(1, baseDelay, max, 0.5).Should().BeGreaterThan(SyncPolicy.Backoff(1, baseDelay, max, 0)).And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(36));
        SyncPolicy.Backoff(50, baseDelay, max, 0).Should().Be(max);
        SyncPolicy.Backoff(50, baseDelay, max, 0.99).Should().BeLessThanOrEqualTo(max * 1.2);
        SyncPolicy.Backoff(0, baseDelay, max, 0).Should().Be(baseDelay);
    }

    [Fact]
    public void Tempo_pedido_pelo_canal_e_entrada_nao_confiavel_com_piso_teto_e_fallback()
    {
        var floor = TimeSpan.FromSeconds(5);
        var ceiling = TimeSpan.FromHours(1);
        var fallback = TimeSpan.FromSeconds(90);
        SyncPolicy.ClampRetryAfter(TimeSpan.FromSeconds(30), floor, ceiling, fallback).Should().Be(TimeSpan.FromSeconds(30));
        SyncPolicy.ClampRetryAfter(TimeSpan.FromSeconds(1), floor, ceiling, fallback).Should().Be(floor);
        SyncPolicy.ClampRetryAfter(TimeSpan.FromDays(400), floor, ceiling, fallback).Should().Be(ceiling);
        SyncPolicy.ClampRetryAfter(TimeSpan.Zero, floor, ceiling, fallback).Should().Be(fallback);
        SyncPolicy.ClampRetryAfter(TimeSpan.FromSeconds(-10), floor, ceiling, fallback).Should().Be(fallback);
        SyncPolicy.ClampRetryAfter(null, floor, ceiling, fallback).Should().Be(fallback);
        SyncPolicy.ClampRetryAfter(null, floor, ceiling, TimeSpan.FromDays(2)).Should().Be(ceiling);
    }

    [Fact]
    public void Janela_e_fatia_de_aviso()
    {
        SyncPolicy.WindowOf(Now).Should().Be(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));
        SyncPolicy.NextWindow(Now).Should().Be(new DateTimeOffset(2026, 12, 4, 10, 1, 0, TimeSpan.Zero));
        SyncPolicy.NextWindow(SyncPolicy.WindowOf(Now)).Should().Be(SyncPolicy.WindowOf(Now) + TimeSpan.FromMinutes(1));
        SyncPolicy.NoticeAllowance(60, 0.25).Should().Be(15);
        SyncPolicy.NoticeAllowance(8, 0.25).Should().Be(2);
        SyncPolicy.NoticeAllowance(2, 0.25).Should().Be(1, "no mínimo uma chamada");
        SyncPolicy.NoticeAllowance(60, 5).Should().Be(60, "a fatia nunca passa do orçamento");
    }

    [Fact]
    public void Reenviar_so_vale_para_pedido_que_falhou_e_zera_as_tentativas()
    {
        var request = SyncRequest.Create(Guid.NewGuid(), "test.stock", "k1", "{}", SyncPriority.Stock, SyncRequestOrigin.System, Now, Now).Value;
        request.Resend(Now).IsFailure.Should().BeTrue("pendente não se reenvia");
        request.StartRunning(Now.AddMinutes(5), Now);
        request.DeadLetter("transient: esgotou", Now);
        request.Status.Should().Be(SyncRequestStatus.DeadLettered);
        request.Attempts.Should().Be(1);
        request.Resend(Now.AddHours(1)).IsSuccess.Should().BeTrue();
        request.Status.Should().Be(SyncRequestStatus.Pending);
        request.Attempts.Should().Be(0);
        request.CompletedAt.Should().BeNull();
    }

    [Fact]
    public void Erro_guardado_e_cortado_em_300_caracteres()
    {
        var request = SyncRequest.Create(Guid.NewGuid(), "test.stock", "k1", "{}", SyncPriority.Stock, SyncRequestOrigin.System, Now, Now).Value;
        request.Fail("codigo: " + new string('x', 500), Now);
        request.LastError!.Length.Should().Be(300);
        request.Status.Should().Be(SyncRequestStatus.Failed);
    }

    [Fact]
    public void Adiar_sem_contar_tentativa_nao_mexe_nas_tentativas()
    {
        var request = SyncRequest.Create(Guid.NewGuid(), "test.stock", "k1", "{}", SyncPriority.Stock, SyncRequestOrigin.System, Now, Now).Value;
        request.StartRunning(Now.AddMinutes(5), Now);
        request.Defer(Now.AddMinutes(1), Now, countAttempt: false);
        request.Attempts.Should().Be(0);
        request.Status.Should().Be(SyncRequestStatus.Pending);
        request.Defer(Now.AddMinutes(2), Now, countAttempt: true, "transient: x");
        request.Attempts.Should().Be(1);
        request.NotBefore.Should().Be(Now.AddMinutes(2));
    }
}
