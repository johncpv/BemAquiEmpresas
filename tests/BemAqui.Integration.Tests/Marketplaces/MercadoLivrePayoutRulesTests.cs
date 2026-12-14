using System.Net;
using System.Text;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01h, relatório de liberações do Mercado Pago (sem banco; relatórios montados com vendedor, pedidos e valores fictícios): leitura pelo cabeçalho e layouts
/// inválidos (CA 12), um tipo de linha de cada (CA 13), antecipação e imposto retido à parte (CA 14), pedido e carrinho (CA 15), fuso perto da meia-noite (CA 16),
/// arquivo não confiável (CA 17), colunas do comprador descartadas (CA 18) e os passos do caminho A com HTTP simulado (CA 7 a 9).
/// </summary>
public class MercadoLivrePayoutRulesTests
{
    private const string Seller = "123456789";
    private const string Header = "DATE,SOURCE_ID,EXTERNAL_REFERENCE,RECORD_TYPE,DESCRIPTION,NET_CREDIT_AMOUNT,NET_DEBIT_AMOUNT,GROSS_AMOUNT,MP_FEE_AMOUNT,FINANCING_FEE_AMOUNT,"
        + "SHIPPING_FEE_AMOUNT,TAXES_AMOUNT,COUPON_AMOUNT,ORDER_ID,PACK_ID,PAYER_NAME,PAYER_ID_NUMBER,PAYER_EMAIL";

    private const string NameCanary = "Comprador Canario da Silva";
    private const string DocCanary = "529982" + "24725";
    private const string EmailCanary = "pagador.canario@exemplo.invalid";

    private static readonly DateOnly Day = new(2026, 12, 9);

    private static string Row(string source, string description, decimal credit, decimal debit, decimal gross = 0m, decimal fee = 0m, decimal financing = 0m,
        decimal shipping = 0m, decimal taxes = 0m, string order = "", string pack = "", string date = "2026-12-09T10:00:00.000-03:00", string record = "release") =>
        string.Join(',', date, source, "ref-loja", record, description, M(credit), M(debit), M(gross), M(-fee), M(-financing), M(-shipping), M(-taxes), "0", order, pack,
            "\"" + NameCanary + "\"", DocCanary, EmailCanary);

    private static string M(decimal value) => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    private static byte[] File(params string[] rows) => Encoding.UTF8.GetBytes(string.Join("\r\n", new[] { Header }.Concat(rows)) + "\r\n");

    private static PayoutReportRaw Parse(byte[] content) => MercadoLivrePayouts.Parse(content).Should().NotBeNull().And.Subject.As<PayoutReportRaw>();

    private static (PayoutReport? Report, PayoutRejection? Rejection) Sanitize(PayoutReportRaw raw) =>
        PayoutInput.Sanitize(raw, Seller, new PayoutLimits(5000, 120, Day.AddDays(1)), sellerUnknownAllowed: true);

    // ---- CA 12, 13, 14 e 15: um tipo de linha de cada, pelo cabeçalho

    [Fact]
    public void Cada_linha_vira_o_tipo_neutro_e_a_base_aceita_o_relatorio()
    {
        var raw = Parse(File(
            Row("1000000001", "payment", 83.00m, 0m, gross: 100m, fee: 12m, financing: 3m, shipping: 2m, order: "2000000000000001"),
            Row("1000000002", "payment", 45.50m, 0m, gross: 50m, fee: 4.5m, taxes: 0m, pack: "3000000000000001"),
            Row("1000000003", "refund", 0m, 30m, order: "2000000000000001"),
            Row("1000000004", "chargeback", 0m, 10m, order: "2000000000000001"),
            Row("1000000005", "payout", 0m, 50m),
            Row("1000000006", "shipping", 0m, 7.25m, order: "2000000000000001"),
            Row("1000000007", "tax-withholding", 0m, 1.10m),
            Row("1000000008", "fee-release-in-advance", 0m, 2.40m, order: "2000000000000001"),
            Row("1000000009", "<script>alert(1)</script>", 1.99m, 0m),
            Row("1000000010", "payment", 9.00m, 0m, gross: 10m, fee: 1m)));

        (raw.SellerId, raw.Currency, raw.From, raw.To, raw.DuplicatesDropped).Should().Be(((string?)null, "BRL", Day, Day, 0));
        raw.Lines.Should().BeEquivalentTo(
        [
            // Liberação de venda: a tarifa do canal na liberação; antecipação e frete à parte, nunca somados à comissão (CA 14).
            new PayoutLineRaw("1000000001-payment", PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, "2000000000000001", 100m, 12m, 88m, Day),
            new PayoutLineRaw("1000000001-payment-fin", PayoutReleaseKinds.Fee, ChannelFeeKinds.Advance, "2000000000000001", 0m, 3m, 3m, Day),
            new PayoutLineRaw("1000000001-payment-shp", PayoutReleaseKinds.Fee, ChannelFeeKinds.SellerShipping, "2000000000000001", 0m, 2m, 2m, Day),
            // CA 15: só a referência do carrinho casa com o espelho único do carrinho.
            new PayoutLineRaw("1000000002-payment", PayoutReleaseKinds.OrderRelease, ChannelFeeKinds.Commission, "pack-3000000000000001", 50m, 4.5m, 45.5m, Day),
            new PayoutLineRaw("1000000003-refund", PayoutReleaseKinds.Refund, null, "2000000000000001", 0m, 0m, 30m, Day),
            new PayoutLineRaw("1000000004-chargeback", PayoutReleaseKinds.Chargeback, null, "2000000000000001", 0m, 0m, 10m, Day),
            new PayoutLineRaw("1000000005-payout", PayoutReleaseKinds.Withdrawal, null, null, 0m, 0m, 50m, Day),
            new PayoutLineRaw("1000000006-shipping", PayoutReleaseKinds.Fee, ChannelFeeKinds.SellerShipping, "2000000000000001", 0m, 7.25m, 7.25m, Day),
            new PayoutLineRaw("1000000007-tax_withholding", PayoutReleaseKinds.Fee, ChannelFeeKinds.WithheldTax, null, 0m, 1.10m, 1.10m, Day),
            new PayoutLineRaw("1000000008-fee_release_in_advance", PayoutReleaseKinds.Fee, ChannelFeeKinds.Advance, "2000000000000001", 0m, 2.40m, 2.40m, Day),
            // Descrição desconhecida: ajuste com sinal; a descrição só vira código curto (CA 13).
            new PayoutLineRaw("1000000009-scriptalert1script", PayoutReleaseKinds.Adjustment, null, null, 0m, 0m, 1.99m, Day),
            // Venda sem referência de pedido: ajuste sem pedido, com o líquido do arquivo (a base trata como "sem pedido").
            new PayoutLineRaw("1000000010-payment", PayoutReleaseKinds.Adjustment, null, null, 0m, 0m, 9m, Day),
        ], o => o.WithStrictOrdering());

        var (report, rejection) = Sanitize(raw);
        rejection.Should().BeNull();
        report!.TotalNet.Should().Be(83m + 45.5m - 30m - 10m - 50m - 7.25m - 1.10m - 2.40m + 1.99m + 9m, "a soma das linhas neutras é o líquido do arquivo");
    }

    [Fact]
    public void Colunas_em_outra_ordem_e_ponto_e_virgula_sao_lidas_pelo_nome()
    {
        var content = Encoding.UTF8.GetBytes(
            "﻿gross_amount;DESCRIPTION;ORDER_ID;DATE;NET_DEBIT_AMOUNT;NET_CREDIT_AMOUNT;RECORD_TYPE;SOURCE_ID\n"
            + "100.00;payment;2000000000000001;2026-12-09T10:00:00Z;0;100.00;release;1000000001\n");

        var raw = Parse(content);

        raw.Lines.Should().ContainSingle().Which.Should().Be(new PayoutLineRaw("1000000001-payment", PayoutReleaseKinds.OrderRelease, null, "2000000000000001", 100m, 0m, 100m, Day));
    }

    [Theory]
    [InlineData("desconhecido")]
    [InlineData("sem_coluna_obrigatoria")]
    [InlineData("vazio")]
    [InlineData("so_cabecalho")]
    public void Layout_desconhecido_sem_colunas_ou_vazio_e_recusado(string caso)
    {
        var content = caso switch
        {
            "desconhecido" => Encoding.UTF8.GetBytes("data;valor\n2026-12-01;10\n"),
            "sem_coluna_obrigatoria" => Encoding.UTF8.GetBytes(Header.Replace("NET_DEBIT_AMOUNT,", string.Empty, StringComparison.Ordinal) + "\n"),
            "so_cabecalho" => Encoding.UTF8.GetBytes(Header + "\n"),
            _ => [],
        };

        MercadoLivrePayouts.Parse(content).Should().BeNull();
    }

    // ---- CA 16: fuso do arquivo → data de negócio, a data de disponibilidade

    [Theory]
    [InlineData("2026-12-10T02:30:00.000Z", 2026, 12, 9)]
    [InlineData("2026-12-09T23:30:00.000-04:00", 2026, 12, 10)]
    [InlineData("2026-12-09T23:59:59", 2026, 12, 9)]
    public void Data_perto_da_meia_noite_vira_a_data_de_negocio(string date, int year, int month, int day)
    {
        var raw = Parse(File(Row("1000000001", "payout", 0m, 10m, date: date)));

        raw.Lines!.Single().ReleasedOn.Should().Be(new DateOnly(year, month, day));
    }

    // ---- CA 17: arquivo não confiável

    [Theory]
    [InlineData("virgula_decimal")]
    [InlineData("formula")]
    [InlineData("texto_em_numero")]
    [InlineData("acima_do_teto")]
    [InlineData("data_ilegivel")]
    [InlineData("pedido_fora_da_forma")]
    [InlineData("outra_moeda")]
    public void Valor_fora_da_forma_recusa_o_arquivo_inteiro(string caso)
    {
        var good = Row("1000000002", "payout", 0m, 10m);
        var bad = caso switch
        {
            "virgula_decimal" => Row("1000000001", "payout", 0m, 10m).Replace(",0.00,10.00,", ",0.00,\"10,00\",", StringComparison.Ordinal),
            "formula" => Row("1000000001", "payout", 0m, 10m).Replace(",1000000001,", ",=HYPERLINK(\"http://x\"),", StringComparison.Ordinal),
            "texto_em_numero" => Row("1000000001", "payout", 0m, 10m).Replace(",10.00,", ",dez,", StringComparison.Ordinal),
            "acima_do_teto" => Row("1000000001", "payout", 0m, 99999999999.00m),
            "data_ilegivel" => Row("1000000001", "payout", 0m, 10m, date: "09/12/2026"),
            "pedido_fora_da_forma" => Row("1000000001", "refund", 0m, 10m, order: "../../users"),
            _ => Row("1000000001", "payout", 0m, 10m),
        };
        var content = caso == "outra_moeda"
            ? Encoding.UTF8.GetBytes("DATE,SOURCE_ID,RECORD_TYPE,DESCRIPTION,NET_CREDIT_AMOUNT,NET_DEBIT_AMOUNT,GROSS_AMOUNT,CURRENCY\n2026-12-09T10:00:00Z,1000000001,release,payout,0,10.00,0,USD\n")
            : File(good, bad);

        MercadoLivrePayouts.Parse(content).Should().BeNull();
    }

    [Fact]
    public void Arquivo_gigante_e_codificacao_invalida_sao_recusados()
    {
        var huge = new byte[MercadoLivrePayouts.MaxBytes + 1];
        MercadoLivrePayouts.Parse(huge).Should().BeNull();
        MercadoLivrePayouts.Parse([.. File(Row("1000000001", "payout", 0m, 10m)), 0xFF, 0xFE]).Should().BeNull();
        var rows = Enumerable.Range(0, MercadoLivrePayouts.MaxRows + 1).Select(i => Row((1000000000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), "payout", 0m, 1m));
        MercadoLivrePayouts.Parse(Encoding.UTF8.GetBytes(Header + "\n" + string.Join('\n', rows))).Should().BeNull();
    }

    [Fact]
    public void Linha_repetida_e_descartada_com_contagem_e_o_total_declarado_e_conferido_pela_base()
    {
        var release = Row("1000000001", "payment", 90m, 0m, gross: 100m, fee: 10m, order: "2000000000000001");
        var raw = Parse(File(release, release, Row("1000000001", "refund", 0m, 5m, order: "2000000000000001"), Row("1000000001", "refund", 0m, 6m, order: "2000000000000001"),
            Row("0", "total", 79m, 0m, record: "total")));

        raw.DuplicatesDropped.Should().Be(1);
        raw.Lines!.Select(l => l.ExternalRef).Should().Equal("1000000001-payment", "1000000001-refund", "1000000001-refund-2");
        raw.DeclaredNet.Should().Be(79m);
        Sanitize(raw).Rejection.Should().BeNull();

        var wrong = Parse(File(release, Row("0", "total", 80m, 0m, record: "total")));
        Sanitize(wrong).Rejection!.Code.Should().Be("payout_totals_differ");
    }

    [Fact]
    public void Liberacao_que_nao_fecha_nao_e_ajustada_e_a_base_recusa()
    {
        var raw = Parse(File(Row("1000000001", "payment", 80m, 0m, gross: 100m, fee: 10m, shipping: 5m, order: "2000000000000001")));

        Sanitize(raw).Rejection!.Code.Should().Be("payout_line_invalid", "nenhum valor é inventado para fechar a conta");
    }

    // ---- CA 18: comprador nunca sai da leitura

    [Fact]
    public void Colunas_do_comprador_nunca_saem_da_leitura()
    {
        var raw = Parse(File(Row("1000000001", "payment", 90m, 0m, gross: 100m, fee: 10m, order: "2000000000000001"), Row("1000000002", "payout", 0m, 5m)));

        var everything = JsonSerializer.Serialize(raw) + raw;
        everything.Should().NotContain(NameCanary).And.NotContain(DocCanary).And.NotContain(EmailCanary).And.NotContain("ref-loja");
    }

    // ---- CA 11: conta conferida pelos pedidos quando o relatório não diz de quem é

    [Theory]
    [InlineData(10, 9, true)]
    [InlineData(10, 8, true)]
    [InlineData(10, 7, false)]
    [InlineData(0, 0, false)]
    [InlineData(3, 0, false)]
    public void Relatorio_sem_vendedor_e_da_conta_pela_proporcao_de_pedidos(int refs, int found, bool belongs) =>
        PayoutOwnership.Belongs(refs, found, 0.8m).Should().Be(belongs);

    // ---- CA 7 a 9: caminho A em passos, com HTTP simulado

    private static MercadoLivreConnector Connector(ScriptedHandler handler, bool byApi) =>
        new(new HandlerHttpClientFactory(handler), Options.Create(new MercadoLivreOptions { PayoutReportByApi = byApi }));

    private static ChannelCall Call() => new(new ChannelAccountRef(Guid.NewGuid(), Seller), new BearerCanary("APP_USR-EXEMPLO-ACESSO-ml01h"), MercadoLivreLimits.Defaults);

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Desligado_nao_declara_a_capacidade_nao_chama_e_o_host_fica_fora_da_lista()
    {
        var handler = new ScriptedHandler(_ => throw new InvalidOperationException("não pode chamar"));
        var connector = Connector(handler, byApi: false);

        connector.Capabilities.HasFlag(ConnectorCapabilities.PayoutReport).Should().BeFalse();
        var step = await connector.GetPayoutReportStepAsync(Call(), Day, Day, null);

        step.Error.Should().BeOfType<ConnectorError.RejectedError>();
        handler.Calls.Should().Be(0);
        MercadoLivreConnector.IsAllowedApiUri(new Uri("https://" + MercadoLivreConnector.PayoutHost + "/v1/account/release_report/list")).Should().BeFalse();
        connector.ParsePayoutFile(File(Row("1000000005", "payout", 0m, 50m))).Should().NotBeNull("o arquivo enviado (caminho B) vale sempre");
    }

    [Fact]
    public async Task Ligado_pede_acompanha_e_baixa_em_passos_sem_esperar()
    {
        var (begin, end) = MercadoLivrePayouts.Period(Day, Day);
        var ready = false;
        var handler = new ScriptedHandler(request => request.RequestUri!.AbsolutePath switch
        {
            MercadoLivreConnector.PayoutListPath => Json(HttpStatusCode.OK, ready
                ? $$"""[{"id":1,"begin_date":"{{MercadoLivrePayouts.Iso(begin)}}","end_date":"{{MercadoLivrePayouts.Iso(end)}}","file_name":"release-report-exemplo.csv"}]"""
                : "[]"),
            MercadoLivreConnector.PayoutReportPath when request.Method == HttpMethod.Post => Json(HttpStatusCode.Accepted, "{}"),
            MercadoLivreConnector.PayoutReportPath + "/release-report-exemplo.csv" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(File(Row("1000000005", "payout", 0m, 50m))),
            },
            _ => Json(HttpStatusCode.NotFound, "{}"),
        });
        var connector = Connector(handler, byApi: true);
        connector.Capabilities.HasFlag(ConnectorCapabilities.PayoutReport).Should().BeTrue();

        // Pedir: a lista não tem o período, o relatório é pedido e o passo volta "gerando" (2 chamadas, o custo declarado).
        var first = await connector.GetPayoutReportStepAsync(Call(), Day, Day, null);
        (first.Value.Report, first.Value.Pending).Should().Be(((PayoutReportRaw?)null, MercadoLivreConnector.RequestedMark));
        handler.Calls.Should().Be(connector.PayoutReportCalls);
        handler.LastBody.Should().Contain(MercadoLivrePayouts.Iso(begin)).And.Contain(MercadoLivrePayouts.Iso(end));
        handler.Last!.Headers.Authorization!.ToString().Should().Be("Bearer APP_USR-EXEMPLO-ACESSO-ml01h", "só o acesso da conta do canal (CA 8)");

        // Consultar: ainda gerando, sem pedir de novo.
        var second = await connector.GetPayoutReportStepAsync(Call(), Day, Day, first.Value.Pending);
        second.Value.Pending.Should().Be(MercadoLivreConnector.RequestedMark);
        handler.Calls.Should().Be(3);

        // Baixar: pronto; o mesmo leitor do arquivo enviado, com o vendedor dono do acesso.
        ready = true;
        var third = await connector.GetPayoutReportStepAsync(Call(), Day, Day, second.Value.Pending);
        var report = third.Value.Report!;
        (report.SellerId, report.From, report.To, report.Lines!.Count).Should().Be((Seller, Day, Day, 1));
    }

    [Fact]
    public async Task Acesso_que_nao_alcanca_o_relatorio_e_recusa_e_nome_de_arquivo_fora_da_forma_nao_vira_url()
    {
        var denied = Connector(new ScriptedHandler(_ => Json(HttpStatusCode.Forbidden, """{"message":"forbidden"}""")), byApi: true);
        (await denied.GetPayoutReportStepAsync(Call(), Day, Day, null)).Error.Should().BeOfType<ConnectorError.RejectedError>()
            .Which.Code.Should().Be(MercadoLivreConnector.PayoutAccessDeniedCode);

        var (begin, end) = MercadoLivrePayouts.Period(Day, Day);
        var handler = new ScriptedHandler(request => request.RequestUri!.AbsolutePath == MercadoLivreConnector.PayoutListPath
            ? Json(HttpStatusCode.OK, $$"""[{"begin_date":"{{MercadoLivrePayouts.Iso(begin)}}","end_date":"{{MercadoLivrePayouts.Iso(end)}}","file_name":"../../users/me"}]""")
            : Json(HttpStatusCode.Accepted, "{}"));
        var step = await Connector(handler, byApi: true).GetPayoutReportStepAsync(Call(), Day, Day, "requested");
        step.Value.Pending.Should().Be("requested");
        handler.Calls.Should().Be(1, "o nome fora da forma não é baixado");
    }
}
