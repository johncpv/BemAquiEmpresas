using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01d, regras sem banco: acumulado composto de 12 meses, arredondamento, "sem deflação", aniversário, vigência com o prazo do aviso, trava de percentual,
/// a mensalidade por competência e o contrato do JSON do SGS (sem rede).
/// </summary>
public class SubscriptionAdjustmentRulesTests
{
    [Fact]
    public void Acumulado_e_composto_e_arredondado_a_duas_casas()
    {
        AdjustmentRules.Accumulated(Enumerable.Repeat(0.5m, 12).ToList()).Should().Be(6.17m, "1,005^12 − 1 = 6,1678%");
        AdjustmentRules.Accumulated(Enumerable.Repeat(1m, 12).ToList()).Should().Be(12.68m, "composto, não 12%");
        AdjustmentRules.Accumulated(Enumerable.Repeat(0.5m, 11).ToList()).Should().BeNull("falta um mês: não calcula");
        AdjustmentRules.Accumulated([0.16m, 1.31m, 0.56m, 0.43m, 0.26m, 0.24m, -0.02m, 0.44m, 0.24m, 0.56m, 0.39m, 0.52m]).Should().Be(5.20m);
    }

    [Fact]
    public void Sem_deflacao_zera_o_negativo_e_o_novo_valor_arredonda()
    {
        var negative = AdjustmentRules.Accumulated(Enumerable.Repeat(-0.2m, 12).ToList())!.Value;
        negative.Should().BeNegative();
        AdjustmentRules.WithClause(negative, noDeflation: true).Should().Be(0m);
        AdjustmentRules.WithClause(negative, noDeflation: false).Should().Be(negative);
        AdjustmentRules.NewAmount(500m, 4.3m).Should().Be(521.50m);
        AdjustmentRules.NewAmount(333.33m, 4.35m).Should().Be(347.83m, "333,33 × 1,0435 = 347,8299 (2 casas)");
    }

    [Fact]
    public void Aniversario_abre_na_antecedencia_e_nao_gera_retroativo()
    {
        var baseDate = new DateOnly(2025, 12, 15);
        AdjustmentRules.OpenAnniversary(baseDate, new DateOnly(2026, 11, 14), 30).Should().BeNull("faltam 31 dias");
        AdjustmentRules.OpenAnniversary(baseDate, new DateOnly(2026, 11, 15), 30).Should().Be(new DateOnly(2026, 12, 15));
        AdjustmentRules.OpenAnniversary(baseDate, new DateOnly(2026, 12, 15), 30).Should().Be(new DateOnly(2026, 12, 15), "no dia ainda vale");
        AdjustmentRules.OpenAnniversary(baseDate, new DateOnly(2026, 12, 16), 30).Should().BeNull("o de 2026 passou; o de 2027 ainda está longe");
        AdjustmentRules.OpenAnniversary(new DateOnly(2022, 3, 1), new DateOnly(2027, 2, 10), 30).Should().Be(new DateOnly(2027, 3, 1), "conta da data-base, ano a ano");
        AdjustmentRules.OpenAnniversary(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 20), 30).Should().BeNull("o 1º aniversário é daqui a um ano");
    }

    [Fact]
    public void Janela_do_indice_sao_os_12_meses_antes_da_proposta()
    {
        AdjustmentRules.IndexWindow(new DateOnly(2026, 11, 29)).Should().Be((new DateOnly(2025, 11, 1), new DateOnly(2026, 10, 1)));
    }

    [Fact]
    public void Vigencia_respeita_aniversario_titulo_gerado_e_30_dias_do_aviso()
    {
        var anniversary = new DateOnly(2027, 1, 15);
        // Aviso em 16/12: jan vence 10/01 (menos de 30 dias) → fev.
        AdjustmentRules.EffectiveCompetence(anniversary, new DateOnly(2026, 12, 16), 10, new DateOnly(2027, 1, 1)).Should().Be(new DateOnly(2027, 2, 1));
        // Vencimento no dia 28: jan vence 28/01, 43 dias depois do aviso → jan (o mês do aniversário).
        AdjustmentRules.EffectiveCompetence(anniversary, new DateOnly(2026, 12, 16), 28, new DateOnly(2027, 1, 1)).Should().Be(new DateOnly(2027, 1, 1));
        // Aviso cedo, mas nunca antes do mês do aniversário.
        AdjustmentRules.EffectiveCompetence(anniversary, new DateOnly(2026, 10, 1), 28, new DateOnly(2026, 11, 1)).Should().Be(new DateOnly(2027, 1, 1));
        // Jan e fev já titulados (o Finance diz que a próxima aberta é mar): nunca muda título gerado.
        AdjustmentRules.EffectiveCompetence(anniversary, new DateOnly(2026, 12, 16), 28, new DateOnly(2027, 3, 1)).Should().Be(new DateOnly(2027, 3, 1));
        // Confirmar depois do prazo empurra para a seguinte; a tela mostra até quando confirmar.
        AdjustmentRules.ConfirmBy(new DateOnly(2027, 1, 1), 28).Should().Be(new DateOnly(2026, 12, 29));
        AdjustmentRules.EffectiveCompetence(anniversary, new DateOnly(2026, 12, 30), 28, new DateOnly(2027, 1, 1)).Should().Be(new DateOnly(2027, 2, 1));
    }

    [Fact]
    public void Trava_pede_motivo_e_CONFIRMAR_fora_do_comum()
    {
        AdjustmentRules.Check(4.3m, 4.3m, null, null, true).Should().BeNull("igual ao índice: sem motivo");
        AdjustmentRules.Check(null, 4.3m, null, null, true)!.Field.Should().Be("appliedPct");
        AdjustmentRules.Check(5m, 4.3m, null, null, true)!.Field.Should().Be("reason", "difere do índice");
        AdjustmentRules.Check(5m, 4.3m, "Combinado com o cliente", null, true).Should().BeNull();
        AdjustmentRules.Check(5m, null, null, null, true)!.Field.Should().Be("reason", "índice a informar: o digitado pede motivo");
        AdjustmentRules.Check(4.333m, 4.3m, "x", null, true)!.Field.Should().Be("appliedPct", "no máximo 2 casas");

        // Acima de 2× o índice (8,6%) ou de 30%: digitar CONFIRMAR.
        var twice = AdjustmentRules.Check(9m, 4.3m, "Reajuste combinado", null, true)!;
        twice.NeedsTyped.Should().BeTrue();
        AdjustmentRules.Check(9m, 4.3m, "Reajuste combinado", "confirmar", true)!.NeedsTyped.Should().BeTrue("tem de ser CONFIRMAR");
        AdjustmentRules.Check(9m, 4.3m, "Reajuste combinado", "CONFIRMAR", true).Should().BeNull();
        AdjustmentRules.Check(31m, 20m, "Reajuste combinado", null, true)!.NeedsTyped.Should().BeTrue("acima de 30%");
        AdjustmentRules.Check(25m, null, "Índice digitado", null, true).Should().BeNull("sem índice, só o teto de 30%");
        AdjustmentRules.TypedThreshold(4.3m).Should().Be(8.6m);
        AdjustmentRules.TypedThreshold(20m).Should().Be(30m);
        AdjustmentRules.TypedThreshold(null).Should().Be(30m);

        // Negativo só com índice negativo e a cláusula permitindo.
        AdjustmentRules.Check(-1m, 0m, "x", null, true)!.Field.Should().Be("appliedPct");
        AdjustmentRules.Check(-1m, -1m, null, null, false).Should().BeNull();
        AdjustmentRules.Check(-2m, -1m, "x", null, false)!.Field.Should().Be("appliedPct", "não pode deflacionar além do índice");
        AdjustmentRules.Check(101m, null, "x", "CONFIRMAR", true)!.Field.Should().Be("appliedPct");
    }

    [Fact]
    public void Mensalidade_por_competencia_nunca_alcanca_antes_da_vigencia()
    {
        var sub = new BillableSubscription(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Plano", 500m, 10, new DateOnly(2025, 12, 15), 0, false, null,
            [new SubscriptionPriceStep(new DateOnly(2027, 2, 1), 521.50m)]);
        sub.AmountFor(new DateOnly(2027, 1, 1)).Should().Be(500m);
        sub.AmountFor(new DateOnly(2027, 2, 1)).Should().Be(521.50m);
        sub.AmountFor(new DateOnly(2027, 2, 20)).Should().Be(521.50m);
        (sub with { PriceSteps = null }).AmountFor(new DateOnly(2030, 1, 1)).Should().Be(500m);

        var charges = SubscriptionSchedule.DueUntil(sub.AmountFor, 10, new DateOnly(2026, 11, 15), 0, false, new DateOnly(2027, 3, 5), 10).ToList();
        charges.Single(c => c.Competence == new DateOnly(2027, 1, 1)).Amount.Should().Be(500m);
        charges.Single(c => c.Competence == new DateOnly(2027, 2, 1)).Amount.Should().Be(521.50m);
        charges.Single(c => c.Competence == new DateOnly(2027, 3, 1)).Amount.Should().Be(521.50m);
    }

    [Fact]
    public void Contrato_do_SGS_le_o_JSON_de_exemplo_sem_rede()
    {
        AdjustmentRules.SeriesOf(AdjustmentIndex.Ipca).Should().Be(433);
        AdjustmentRules.SeriesOf(AdjustmentIndex.IgpM).Should().Be(189);
        AdjustmentRules.SeriesOf(AdjustmentIndex.Fixed).Should().BeNull();

        const string sample = """[{"data":"01/10/2026","valor":"0.56"},{"data":"01/11/2026","valor":"-0.12"}]""";
        BcbSgs.Parse(sample).Should().Equal(new IndexMonth(new DateOnly(2026, 10, 1), 0.56m), new IndexMonth(new DateOnly(2026, 11, 1), -0.12m));
        BcbSgs.Parse("""{"erro":"x"}""").Should().BeNull();
        BcbSgs.Parse("""[{"data":"2026-10-01","valor":"0.56"}]""").Should().BeNull("formato de data inesperado");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"80"}]""").Should().BeNull("valor absurdo não entra no cálculo");
        BcbSgs.Parse("<html>").Should().BeNull();

        // M2 (revisão de segurança): faixa de ±20% ao mês, só sinal e ponto (sem milhar, expoente ou espaço) e mês repetido com outro valor invalida tudo.
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"20"},{"data":"01/11/2026","valor":"-20"}]""").Should().HaveCount(2);
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"20.01"}]""").Should().BeNull("acima de 20% ao mês");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"-20.5"}]""").Should().BeNull("abaixo de −20% ao mês");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"1,5"}]""").Should().BeNull("vírgula de milhar não é aceita");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"1e1"}]""").Should().BeNull("expoente não é aceito");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":" 0.5 "}]""").Should().BeNull("espaço não é aceito");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"(0.5)"}]""").Should().BeNull("parênteses não são aceitos");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"0.5"},{"data":"01/10/2026","valor":"0.6"}]""").Should().BeNull("o mesmo mês com dois valores");
        BcbSgs.Parse("""[{"data":"01/10/2026","valor":"0.5"},{"data":"01/10/2026","valor":"0.50"}]""").Should()
            .Equal([new IndexMonth(new DateOnly(2026, 10, 1), 0.5m)], "repetição com o mesmo valor vira um mês só");

        var path = BcbSgs.PathFor(433, new DateOnly(2025, 11, 1), new DateOnly(2026, 10, 1));
        path.Should().Be("dados/serie/bcdata.sgs.433/dados?formato=json&dataInicial=01/11/2025&dataFinal=31/10/2026");
        BcbSgs.Allowed(new Uri(BcbSgs.BaseUrl, path)).Should().BeTrue();
        BcbSgs.Allowed(new Uri("http://api.bcb.gov.br/dados")).Should().BeFalse("só HTTPS");
        BcbSgs.Allowed(new Uri("https://api.bcb.gov.br.evil.com/dados")).Should().BeFalse("só o host do BCB");
    }

    [Fact]
    public void Proposta_confirma_uma_vez_e_vence_sem_mudar_valor()
    {
        var subscription = ContractSubscription.From(Guid.NewGuid(), Guid.NewGuid(), null, null, "Suporte", SubscriptionTerms.Defaults(500m, 10), DateTimeOffset.UtcNow);
        subscription.AdjustmentNoDeflation.Should().BeTrue("padrão ligado");
        var proposal = SubscriptionAdjustment.Propose(subscription, new DateOnly(2027, 1, 15), 500m, null, new DateOnly(2025, 12, 1), new DateOnly(2026, 11, 1), DateTimeOffset.UtcNow);
        proposal.ProposedAmount.Should().BeNull("índice a informar");
        proposal.FillComputed(4.3m).Should().BeTrue();
        proposal.FillComputed(5m).Should().BeFalse("já tem índice");
        proposal.ProposedAmount.Should().Be(521.50m);

        proposal.MarkOverdue(new DateOnly(2027, 1, 15)).Should().BeFalse("no dia do aniversário ainda não venceu");
        proposal.MarkOverdue(new DateOnly(2027, 1, 16)).Should().BeTrue();
        proposal.Status.Should().Be(AdjustmentStatus.Overdue);
        proposal.NewAmount.Should().BeNull("vencer não muda valor");

        proposal.Confirm(4.3m, null, 500m, new DateOnly(2027, 2, 1), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
        proposal.Status.Should().Be(AdjustmentStatus.Confirmed);
        proposal.NewAmount.Should().Be(521.50m);
        var again = () => proposal.Confirm(4.3m, null, 500m, new DateOnly(2027, 2, 1), null, Guid.NewGuid(), DateTimeOffset.UtcNow);
        again.Should().Throw<InvalidOperationException>();
        SubscriptionAdjustmentService.Summary(proposal, "Suporte", null).Replace((char)0xA0, ' ')
            .Should().Be("Reajuste de Suporte: IPCA 4,30% — R$ 500,00 → R$ 521,50 a partir de fev/2027");
        proposal.Supersede(2028, DateTimeOffset.UtcNow).Should().BeFalse("confirmada não é substituída");

        // M4: a proposta aberta do aniversário anterior é dispensada pela do aniversário seguinte, sem usuário e com o motivo.
        var stale = SubscriptionAdjustment.Propose(subscription, new DateOnly(2027, 1, 15), 500m, null, null, null, DateTimeOffset.UtcNow);
        stale.MarkOverdue(new DateOnly(2027, 2, 1)).Should().BeTrue();
        stale.Supersede(2028, DateTimeOffset.UtcNow).Should().BeTrue();
        stale.Status.Should().Be(AdjustmentStatus.Dismissed);
        stale.Reason.Should().Be("Substituída pelo reajuste de 2028");
        stale.DecidedBy.Should().BeNull();

        // B4: o motivo interno não vai para o texto do aditivo (o PDF do contrato mostra a descrição ao cliente).
        SubscriptionAdjustmentService.AmendmentText("Suporte", AdjustmentIndex.Ipca, 4.3m, 500m, 521.50m, new DateOnly(2027, 2, 1)).Should().NotContain("Motivo");
    }

    [Fact]
    public async Task Leitura_do_BCB_para_em_64_KB_e_o_handler_nao_descomprime()
    {
        // M1: sem descompressão automática (gzip pequeno não vira megabytes) e sem redirect.
        using var handler = BemAqui.Commercial.Infrastructure.BcbIndexProvider.CreateHandler();
        handler.AutomaticDecompression.Should().Be(System.Net.DecompressionMethods.None);
        handler.AllowAutoRedirect.Should().BeFalse();

        var max = BemAqui.Commercial.Infrastructure.BcbIndexProvider.MaxBytes;
        await using (var ok = new NonSeekableStream(new byte[max]))
        {
            (await BemAqui.Commercial.Infrastructure.BcbIndexProvider.ReadLimitedAsync(ok, CancellationToken.None)).Should().HaveLength(max);
        }

        await using var big = new NonSeekableStream(new byte[max + 1]);
        (await BemAqui.Commercial.Infrastructure.BcbIndexProvider.ReadLimitedAsync(big, CancellationToken.None)).Should().BeNull("passou de 64 KB sem Content-Length");
    }

    [Fact]
    public async Task Provedor_do_BCB_recusa_corpo_grande_sem_Content_Length()
    {
        var rows = string.Join(',', Enumerable.Range(0, 3000).Select(_ => """{"data":"01/10/2026","valor":"0.5"}"""));
        using var factory = new StubHttpFactory(() =>
        {
            var content = new StreamContent(new NonSeekableStream(System.Text.Encoding.UTF8.GetBytes("[" + rows + "]")));
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content };
        });
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var provider = new BemAqui.Commercial.Infrastructure.BcbIndexProvider(factory, cache,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BemAqui.Commercial.Infrastructure.BcbIndexProvider>.Instance);
        (await provider.MonthlyAsync(AdjustmentIndex.Ipca, new DateOnly(2025, 11, 1), new DateOnly(2026, 10, 1))).Should().BeNull("corpo acima de 64 KB");
    }

    /// <summary>Stream sem tamanho conhecido: o HttpClient não tem Content-Length para conferir antes de ler.</summary>
    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();
    }

    private sealed class StubHttpFactory(Func<System.Net.Http.HttpResponseMessage> respond) : System.Net.Http.IHttpClientFactory, IDisposable
    {
        private readonly StubHandler _handler = new(respond);

        public System.Net.Http.HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        public void Dispose() => _handler.Dispose();

        private sealed class StubHandler(Func<System.Net.Http.HttpResponseMessage> respond) : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(respond());
        }
    }
}
