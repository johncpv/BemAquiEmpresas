namespace BemAqui.Configurator.Domain.Engine;

public enum ValueKind
{
    Number,
    Text,
    Logical,
    Item,

    /// <summary>Estado especial "Consultar" (com motivo): na tela, "Fora das regras" para o engenheiro (revisão §4).</summary>
    Consult,

    /// <summary>Estado especial "A definir" (com origem): na tela, "Valor não cadastrado" para o engenheiro.</summary>
    ToDefine,

    /// <summary>Erro de cálculo (divisão por zero, estouro do decimal): vale só para o ponto onde nasceu e para quem depende dele.</summary>
    Error,
}

/// <summary>Detalhe de um estado especial: o motivo ou a origem e, quando veio de tabela ou constante, o nome dela.</summary>
public sealed record SpecialState(string Reason, string? Table = null, string? Column = null, int? Row = null, string? Key = null, bool IsUnanswered = false);

/// <summary>Erro de cálculo com a posição no texto da fórmula e onde ela está (cálculo, regra, verificação).</summary>
public sealed record CalculationError(string Code, string Message, int Start, int End, string Where);

/// <summary>Item resolvido: o código digitado e o id do Estoque.</summary>
public sealed record ItemRef(string Code, Guid Id);

/// <summary>Valor imutável produzido pelo interpretador (ou recebido como resposta). Estado especial e erro se propagam por qualquer conta.</summary>
public sealed class Value
{
    private Value(ValueKind kind) => Kind = kind;

    public ValueKind Kind { get; }

    public decimal Number { get; private init; }

    public string? Text { get; private init; }

    public bool Flag { get; private init; }

    public ItemRef? Item { get; private init; }

    public SpecialState? State { get; private init; }

    public CalculationError? Error { get; private init; }

    /// <summary>Consultar, A definir ou erro: o que "contamina" a conta.</summary>
    public bool IsSpecial => Kind is ValueKind.Consult or ValueKind.ToDefine or ValueKind.Error;

    public bool IsUnanswered => Kind == ValueKind.ToDefine && State is { IsUnanswered: true };

    public static Value Of(decimal number) => new(ValueKind.Number) { Number = number };

    public static Value Of(string text) => new(ValueKind.Text) { Text = text ?? throw new ArgumentNullException(nameof(text)) };

    public static Value Of(bool flag) => new(ValueKind.Logical) { Flag = flag };

    public static Value Of(ItemRef item) => new(ValueKind.Item) { Item = item ?? throw new ArgumentNullException(nameof(item)) };

    public static Value Consult(string reason, string? table = null) =>
        new(ValueKind.Consult) { State = new SpecialState(reason, Table: table) };

    public static Value ToDefine(SpecialState state) => new(ValueKind.ToDefine) { State = state ?? throw new ArgumentNullException(nameof(state)) };

    public static Value Failure(CalculationError error) => new(ValueKind.Error) { Error = error ?? throw new ArgumentNullException(nameof(error)) };

    /// <summary>Texto do valor em formato invariável (explicação e hash): número normalizado, nunca na cultura do servidor.</summary>
    public string Describe() => Kind switch
    {
        ValueKind.Number => Numbers.Format(Numbers.Normalize12(Number)),
        ValueKind.Text => Text!,
        ValueKind.Logical => Flag ? "VERDADEIRO" : "FALSO",
        ValueKind.Item => Item!.Code,
        ValueKind.Consult => "Consultar: " + State!.Reason,
        ValueKind.ToDefine => "A definir: " + State!.Reason,
        _ => "Erro: " + Error!.Message,
    };

    /// <summary>Motivo curto do estado especial ou do erro, para a pendência da linha.</summary>
    public string Reason => Kind switch
    {
        ValueKind.Consult or ValueKind.ToDefine => State!.Reason,
        ValueKind.Error => Error!.Message,
        _ => string.Empty,
    };
}

public enum InputKind
{
    Number,
    Text,
    Logical,
}

/// <summary>Resposta a uma pergunta: número, texto (opção) ou sim/não.</summary>
public readonly record struct InputValue(InputKind Kind, decimal Number, string? Text, bool Flag)
{
    public static InputValue Of(decimal number) => new(InputKind.Number, number, null, false);

    public static InputValue Of(string text) => new(InputKind.Text, 0m, text ?? throw new ArgumentNullException(nameof(text)), false);

    public static InputValue Of(bool flag) => new(InputKind.Logical, 0m, null, flag);
}
