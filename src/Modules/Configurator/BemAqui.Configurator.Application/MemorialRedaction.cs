using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Application;

/// <summary>
/// O que sai do memorial para quem não tem <c>configurator.view</c> (S-1, M1): nenhuma frase de regra, rótulo de cálculo ou de constante, chave, nome de
/// tabela nem id de regra. Os motivos do motor ("A constante técnica 'folga' não tem valor cadastrado", "A tabela 'x' não tem linha…", "Erro de cálculo: …")
/// viram textos genéricos pelo tipo da pendência; a verificação mostra a mensagem do autor sem as marcas <c>{chave}</c>. Vale para a tela e para o contrato.
/// </summary>
internal static class MemorialRedaction
{
    public const string AskEngineering = "avise a Engenharia.";

    /// <summary>Motivo genérico de uma pendência, pelo tipo (sem o texto do motor).</summary>
    public static string? Reason(PendingKind pending) => pending switch
    {
        PendingKind.None => null,
        PendingKind.ToDefine => "Valor não cadastrado: " + AskEngineering,
        PendingKind.Error => "Erro de cálculo: " + AskEngineering,
        _ => "Fora das regras: " + AskEngineering,
    };

    /// <summary>Valor de tela de uma linha da especificação com pendência (o texto do motor pode citar constante ou tabela).</summary>
    public static string Value(PendingKind pending) => pending switch
    {
        PendingKind.ToDefine => "Valor não cadastrado",
        PendingKind.Error => "Erro de cálculo",
        _ => "Fora das regras",
    };

    /// <summary>
    /// Rótulo da verificação: com a explicação, a frase da regra (montada na hora pela revisão usada); sem ela, a mensagem do autor gravada no memorial, sem
    /// as marcas <c>{chave}</c>.
    /// </summary>
    public static string CheckLabel(ConfigurationCheck check, CheckDoc? doc, bool canSee) =>
        canSee ? doc?.Phrase ?? doc?.Message ?? check.Label : MemorialRules.Plain(check.Label);

    /// <summary>Mensagem da verificação: a que falhou é a do autor (sem marcas que sobraram); a que não pôde ser avaliada traz o motivo do motor, que sai genérico.</summary>
    public static string? CheckMessage(ConfigurationCheck check, bool canSee) =>
        canSee ? check.Message : check.State switch
        {
            CheckState.Failed => MemorialRules.Plain(check.Message ?? check.Label),
            CheckState.Pending => "Não foi possível verificar: " + AskEngineering,
            _ => null,
        };

    /// <summary>Pendência de cálculo, de verificação ou regra com erro: título e motivo genéricos (o título original é rótulo ou frase de regra).</summary>
    public static ConfigurationNote Note(ConfigurationNote note) => note.Source switch
    {
        "check" => note with { Title = "Verificação", Reason = "Não foi possível verificar: " + AskEngineering, WhyId = null },
        "rule_error" => note with { Title = "Regra", Reason = "Regra com erro: " + AskEngineering, WhyId = null },
        _ => note with { Title = "Cálculo", Reason = Reason(note.Pending) ?? "Sem valor: " + AskEngineering, WhyId = null },
    };

    public static ConfigurationSpecLine Spec(ConfigurationSpecLine line) =>
        line with { WhyId = null, Value = line.Pending == PendingKind.None ? line.Value : Value(line.Pending) };

    /// <summary>Pendência de linha para quem orça (CFG-03b I-1): texto fixo pelo tipo, dito como o vendedor fala ("Depende da Engenharia"); nunca o motivo do motor.</summary>
    public static string SalesReason(PendingKind kind) => kind switch
    {
        PendingKind.Consult => "Depende da Engenharia: medida fora do que está cadastrado.",
        PendingKind.ToDefine => "Depende da Engenharia: valor a definir pela Engenharia.",
        _ => "Depende da Engenharia: um valor precisa ser conferido pela Engenharia.",
    };

    /// <summary>Texto fixo da pendência do produto para quem orça (I-1).</summary>
    public static string SalesProductReason(PendingKind kind) => kind switch
    {
        PendingKind.ToDefine => "Depende da Engenharia: produto a definir pela Engenharia.",
        PendingKind.Error => "Depende da Engenharia: o produto precisa ser conferido pela Engenharia.",
        _ => "Depende da Engenharia: produto fora do que está cadastrado para estas medidas.",
    };
}
