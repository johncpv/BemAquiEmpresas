using System.Text;
using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 35 e 38 (03 §10): propriedades com semente fixa. Texto aleatório nunca derruba nem demora; o motor concorda com um oráculo em decimal.</summary>
public class EngineFuzzTests
{
    private const string Pieces = "abnfto01239.,;()\"'+-*/=<> SENAOUBCRIDPFMXQLTV_\\\n\t{}[]$#@!%&|çÇ‮";

    private static string RandomText(Random random, int length)
    {
        var builder = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            builder.Append(Pieces[random.Next(Pieces.Length)]);
        }

        return builder.ToString();
    }

    [Fact]
    public void Texto_aleatorio_nunca_lanca_e_responde_depressa()
    {
        var random = new Random(20261202);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20_000; i++)
        {
            var text = RandomText(random, random.Next(0, 120));
            var act = () => FormulaParser.Parse(text);
            act.Should().NotThrow(text);
        }

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void Fragmentos_de_formulas_validas_embaralhados_nunca_lancam_nem_quebram_a_conferencia()
    {
        var fragments = new[] { "SE(", "E(", "NAO(", "ARREDONDAR(", "BUSCAR(", "BUSCAR_FAIXA(", "ITEM(", "CONSULTAR(", "PADRAO(", "INFORMADO(", "faixas", "combo", "valor", "res", "a", "b", "t", "f", "o", "\"x\"", "\"ITEM-A\"", "1", "2.5", ";", ")", "(", "+", "-", "*", "/", "=", "<>", ">=", " " };
        var random = new Random(77);
        for (var i = 0; i < 6_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 30)).Select(_ => fragments[random.Next(fragments.Length)]));
            var act = () =>
            {
                var check = ConfiguratorEngine.Check(Lab.Base(new CalculationDef("r", text)), Lab.Items);
                if (check.IsValid)
                {
                    var output = ConfiguratorEngine.Calculate(check.Compiled!, Lab.Inputs());
                    output.Result.Status.Should().NotBe(CalculationStatus.InvalidInputs);
                }
            };
            act.Should().NotThrow(text);
        }
    }

    // ---- oráculo: + - * / sobre decimais pequenos, em árvore com parênteses completos ----

    private static (string Text, decimal? Value) Generate(Random random, int depth)
    {
        if (depth == 0 || random.Next(5) == 0)
        {
            var pick = random.Next(4);
            if (pick == 0) return ("a", 5m);
            if (pick == 1) return ("b", 2m);
            if (pick == 2) return ("n", 3m);
            var digit = random.Next(0, 10);
            return (digit.ToString(System.Globalization.CultureInfo.InvariantCulture), digit);
        }

        var left = Generate(random, depth - 1);
        var right = Generate(random, depth - 1);
        switch (random.Next(5))
        {
            case 0:
                return ($"({left.Text} + {right.Text})", left.Value + right.Value);
            case 1:
                return ($"({left.Text} - {right.Text})", left.Value - right.Value);
            case 2:
                return ($"({left.Text} * {right.Text})", left.Value * right.Value);
            case 3:
                return ($"({left.Text} / {right.Text})", right.Value is 0m ? null : left.Value / right.Value);
            default:
                return ($"MAXIMO({left.Text}; {right.Text})", left.Value is { } l && right.Value is { } r ? Math.Max(l, r) : null);
        }
    }

    [Fact]
    public void Conta_aleatoria_confere_com_o_oraculo_e_divisao_por_zero_vira_erro_sem_derrubar()
    {
        var random = new Random(4242);
        for (var i = 0; i < 1_500; i++)
        {
            var (text, expected) = Generate(random, 4);
            var check = ConfiguratorEngine.Check(Lab.Base(new CalculationDef("r", text)), Lab.Items);
            if (!check.IsValid)
            {
                // Divisão por literal zero é recusada na conferência; qualquer outro erro é falha do teste.
                check.Errors.Should().OnlyContain(e => e.Code == EngineErrorCodes.DivisionByZero, text);
                continue;
            }

            var value = ConfiguratorEngine.Calculate(check.Compiled!, Lab.Inputs()).Result.Values.Single().Value;
            if (expected is null)
            {
                value.Kind.Should().Be(ValueKind.Error, text);
                value.Error!.Code.Should().Be(EngineErrorCodes.DivisionByZero, text);
            }
            else
            {
                value.Kind.Should().Be(ValueKind.Number, text);
                value.Number.Should().Be(expected.Value, text);
            }
        }
    }

    [Fact]
    public void Calculo_e_deterministico_e_nao_depende_do_indice_nem_da_explicacao()
    {
        var random = new Random(31337);
        for (var i = 0; i < 400; i++)
        {
            var (text, _) = Generate(random, 4);
            var check = ConfiguratorEngine.Check(Lab.Base(
                new CalculationDef("r", text),
                new CalculationDef("s", "BUSCAR_FAIXA(faixas; valor; ABS(a - b))"),
                new CalculationDef("u", "SE(r > 3; BUSCAR(combo; res; t; 1); 7)")), Lab.Items);
            if (!check.IsValid)
            {
                continue;
            }

            var first = ConfiguratorEngine.Calculate(check.Compiled!, Lab.Inputs()).Result;
            var again = ConfiguratorEngine.Calculate(check.Compiled!, Lab.Inputs(), options: new CalculationOptions { UseIndexes = false, IncludeExplanation = true }).Result;
            again.ResultHash.Should().Be(first.ResultHash, text);
        }
    }

    // ---- árvores impressas e entradas aleatórias ----

    [Fact]
    public void Entradas_aleatorias_validas_ou_nao_nunca_lancam_e_as_invalidas_nao_calculam()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "a * b + n")));
        var random = new Random(9);
        for (var i = 0; i < 3_000; i++)
        {
            var inputs = new Dictionary<string, InputValue>();
            foreach (var key in new[] { "a", "b", "n", "t", "f", "o", "ot", "x", RandomText(random, 3) })
            {
                if (random.Next(3) == 0)
                {
                    continue;
                }

                inputs[key] = random.Next(3) switch
                {
                    0 => InputValue.Of((decimal)(random.NextDouble() * 200 - 50)),
                    1 => InputValue.Of(RandomText(random, random.Next(0, 5))),
                    _ => InputValue.Of(random.Next(2) == 0),
                };
            }

            var act = () => ConfiguratorEngine.Calculate(compiled, inputs);
            var output = act.Should().NotThrow().Subject;
            if (output.Result.Status == CalculationStatus.InvalidInputs)
            {
                output.Result.Values.Should().BeEmpty();
                output.Result.InputIssues.Should().NotBeEmpty();
            }
        }
    }
}
