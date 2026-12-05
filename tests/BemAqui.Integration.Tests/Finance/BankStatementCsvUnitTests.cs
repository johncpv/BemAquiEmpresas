using System.Text;
using BemAqui.Finance.Application.Statements;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>BNK-04, unidade: CSV no modelo do gateway (CA 2).</summary>
public class BankStatementCsvUnitTests
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void Modelo_do_sistema_e_lido_com_sinal_virgula_decimal_e_id()
    {
        var result = StatementCsvParser.Parse(Bytes(StatementCsvParser.Template));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        result.Value.Transactions.Select(t => t.Amount).Should().Equal(1500m, -3.5m);
        result.Value.Transactions.Select(t => t.FitId).Should().Equal("csv:REP-0001", "csv:TAR-0001");
        result.Value.Transactions[0].Date.Should().Be(new DateOnly(2026, 12, 5));
        result.Value.Start.Should().Be(new DateOnly(2026, 12, 5));
    }

    [Fact]
    public void Aceita_virgula_como_separador_data_iso_milhar_e_id_opcional()
    {
        var result = StatementCsvParser.Parse(Bytes("﻿Data,Descrição,Valor\r\n2026-12-01,\"Repasse, lote 1\",\"1.234,56\"\r\n2026-12-02,Ajuste,-10.25\r\n"));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        result.Value.Transactions.Select(t => t.Amount).Should().Equal(1234.56m, -10.25m);
        result.Value.Transactions[0].Memo.Should().Be("Repasse, lote 1");
        result.Value.Transactions.Should().OnlyContain(t => t.FitId == null);
    }

    [Theory]
    [InlineData("data;descricao;valor\r\n31/02/2026;X;1,00\r\n")]
    [InlineData("data;descricao;valor\r\n01/12/2026;X;1,005\r\n")]
    [InlineData("data;descricao;valor\r\n01/12/2026;;1,00\r\n")]
    [InlineData("data;descricao\r\n01/12/2026;X\r\n")]
    [InlineData("data;descricao;valor\r\n")]
    [InlineData("")]
    public void Arquivo_fora_do_modelo_e_recusado_inteiro(string content)
    {
        var result = StatementCsvParser.Parse(Bytes(content));
        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().StartWith("csv_");
    }

    [Theory]
    [InlineData("1.500", false, 0)]
    [InlineData("1.500,00", true, 1500)]
    [InlineData("1500,50", true, 1500.5)]
    [InlineData("1500.50", true, 1500.5)]
    [InlineData("0,00", true, 0)]
    public void Valor_ambiguo_e_recusado_e_as_casas_contam_no_texto(string text, bool ok, double expected)
    {
        StatementCsvParser.TryAmount(text, out var value).Should().Be(ok);
        if (ok)
        {
            value.Should().Be((decimal)expected);
        }
    }

    [Fact]
    public void Colunas_a_mais_valor_zero_e_data_fora_do_periodo_recusam_o_arquivo()
    {
        var today = new DateOnly(2026, 12, 5);
        string Csv(string row, char sep = ';') => string.Join(sep, "data", "descricao", "valor") + "\r\n" + row + "\r\n";
        StatementCsvParser.Parse(Bytes(Csv("01/12/2026,Repasse,1500,50", ',')), today: today).Error!.Message.Should().Contain("Linha 2: colunas a mais");
        StatementCsvParser.Parse(Bytes(Csv("01/12/2026;Zero;0,00")), today: today).Error!.Message.Should().Contain("Linha 2: valor inválido");
        StatementCsvParser.Parse(Bytes(Csv("06/12/2026;Futuro;1,00")), today: today).Error!.Message.Should().Contain("Linha 2: data fora do período");
        StatementCsvParser.Parse(Bytes(Csv("05/12/2020;Antigo;1,00")), today: today).Error!.Message.Should().Contain("data fora do período");
        StatementCsvParser.Parse(Bytes(Csv("05/12/2021;Limite;1,00")), today: today).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Limite_de_lancamentos_e_respeitado()
    {
        var limits = new OfxLimits(1024, 2, TimeSpan.FromSeconds(1));
        var result = StatementCsvParser.Parse(Bytes("data;descricao;valor\r\n01/12/2026;A;1\r\n01/12/2026;B;2\r\n01/12/2026;C;3\r\n"), limits);
        result.Error!.Code.Should().Be("csv_too_many");
    }
}
