using System.Security.Cryptography;
using System.Text;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>
/// Porta de entrada do motor de fórmulas (ADR 0059). Biblioteca pura: sem banco, sem HTTP, sem relógio e sem tenant. O prazo chega por
/// <see cref="CancellationToken"/> criado pela aplicação; o motor só o confere, a cada <see cref="EngineLimits.CancellationCheckInterval"/> passos.
/// </summary>
public static class ConfiguratorEngine
{
    public const int Version = EngineLimits.EngineVersion;

    /// <summary>Confere a definição (CA 14 a 17). Sem erro, <see cref="DefinitionCheck.Compiled"/> traz a definição pronta para calcular.</summary>
    public static DefinitionCheck Check(ConfiguratorDefinition definition, IItemLookup items, CheckOptions? options = null) =>
        DefinitionChecker.Check(definition, items, options);

    /// <summary>
    /// Calcula. Nunca lança por entrada do usuário: entrada recusada, limite e prazo viram <see cref="CalculationStatus"/>; divisão por zero e
    /// estouro viram erro do ponto onde nasceram. <paramref name="converter"/> pode ser <c>null</c> se nenhuma regra usa outra unidade.
    /// </summary>
    public static CalculationOutput Calculate(
        CompiledDefinition compiled,
        IReadOnlyDictionary<string, InputValue> inputs,
        IUnitConverter? converter = null,
        CalculationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        ArgumentNullException.ThrowIfNull(inputs);
        return new Interpreter(compiled, converter, options ?? new CalculationOptions(), cancellationToken).Execute(inputs);
    }
}

/// <summary>Interpretador: percorre a árvore com contador de passos, conferência do token e limite de profundidade herdado da análise.</summary>
internal sealed class Interpreter
{
    private readonly CompiledDefinition _def;
    private readonly IUnitConverter? _converter;
    private readonly CancellationToken _token;
    private readonly CalculationOptions _options;
    private readonly int _maxSteps;
    private readonly Dictionary<string, Value> _env = new(StringComparer.Ordinal);
    private readonly bool _explain;
    private int _steps;
    private int _lastCheck;
    private string _where = string.Empty;
    private Trace? _trace;

    public Interpreter(CompiledDefinition def, IUnitConverter? converter, CalculationOptions options, CancellationToken token)
    {
        _def = def;
        _converter = converter;
        _token = token;
        _options = options;
        _maxSteps = Math.Clamp(options.MaxSteps, 1, EngineLimits.MaxCalculationSteps);
        _explain = options.IncludeExplanation;
    }

    private sealed class Abort(CalculationError error) : Exception(error.Message)
    {
        public CalculationError Error { get; } = error;
    }

    private sealed class Trace
    {
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

        public List<NameUse> Names { get; } = [];

        public List<LookupUse> Lookups { get; } = [];

        public void Use(string name, Value value)
        {
            if (_seen.Add(name))
            {
                Names.Add(new NameUse(name, value.Describe()));
            }
        }
    }

    public CalculationOutput Execute(IReadOnlyDictionary<string, InputValue> inputs)
    {
        var issues = ValidateInputs(inputs);
        if (issues.Count > 0)
        {
            return new CalculationOutput(new CalculationResult { Status = CalculationStatus.InvalidInputs, InputIssues = issues }, null);
        }

        try
        {
            CheckCancellation();
            SeedEnvironment(inputs);
            return Run();
        }
        catch (Abort abort)
        {
            return new CalculationOutput(new CalculationResult { Status = CalculationStatus.Aborted, Aborted = abort.Error, Steps = _steps }, null);
        }
    }

    // ---- entradas (CA 25) ----

    private List<InputIssue> ValidateInputs(IReadOnlyDictionary<string, InputValue> inputs)
    {
        var issues = new List<InputIssue>();
        if (inputs.Count > EngineLimits.MaxQuestions)
        {
            issues.Add(new InputIssue("entradas", $"São respostas demais: o limite é {EngineLimits.MaxQuestions}."));
            return issues;
        }

        foreach (var key in inputs.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (!_def.Questions.ContainsKey(key))
            {
                issues.Add(new InputIssue(Names.Safe(key), "Essa chave não é uma pergunta do configurador."));
            }
        }

        foreach (var question in _def.Definition.Questions)
        {
            if (!inputs.TryGetValue(question.Key, out var input))
            {
                if (question.IsRequired)
                {
                    issues.Add(new InputIssue(question.Key, "Pergunta obrigatória sem resposta."));
                }

                continue;
            }

            var problem = Problem(question, input);
            if (problem is not null)
            {
                issues.Add(new InputIssue(question.Key, problem));
            }
        }

        return issues;
    }

    private static string? Problem(QuestionDef question, InputValue input)
    {
        if (input.Kind == InputKind.Text && input.Text is null)
        {
            return "A resposta de texto está vazia (valor nulo).";
        }

        switch (question.Kind)
        {
            case QuestionKind.Boolean:
                return input.Kind == InputKind.Logical ? null : "A resposta deve ser sim ou não.";
            case QuestionKind.Option:
                if (input.Kind != InputKind.Text)
                {
                    return "A resposta deve ser uma das opções.";
                }

                return (question.Options ?? []).Any(o => TableKeys.TextEquals(o, input.Text!)) ? null : "Opção inexistente.";
            default:
                if (input.Kind != InputKind.Number)
                {
                    return "A resposta deve ser um número.";
                }

                if (question.Kind == QuestionKind.Integer && input.Number != decimal.Truncate(input.Number))
                {
                    return "A resposta deve ser um número inteiro.";
                }

                if (question.Min is { } min && Numbers.Normalize12(input.Number) < Numbers.Normalize12(min))
                {
                    return $"O valor mínimo é {Numbers.Format(min)}.";
                }

                return question.Max is { } max && Numbers.Normalize12(input.Number) > Numbers.Normalize12(max)
                    ? $"O valor máximo é {Numbers.Format(max)}."
                    : null;
        }
    }

    private void SeedEnvironment(IReadOnlyDictionary<string, InputValue> inputs)
    {
        foreach (var question in _def.Definition.Questions)
        {
            if (!inputs.TryGetValue(question.Key, out var input))
            {
                _env[question.Key] = Value.ToDefine(new SpecialState($"A pergunta '{question.Key}' não foi respondida.", Key: question.Key, IsUnanswered: true));
                continue;
            }

            _env[question.Key] = question.Kind switch
            {
                QuestionKind.Boolean => Value.Of(input.Flag),
                QuestionKind.Option => Value.Of(question.Options!.First(o => TableKeys.TextEquals(o, input.Text!))),
                _ => Value.Of(input.Number),
            };
        }

        foreach (var constant in _def.Definition.Constants)
        {
            _env[constant.Key] = constant.Value is { } number
                ? Value.Of(number)
                : Value.ToDefine(new SpecialState($"A constante técnica '{constant.Key}' não tem valor cadastrado.", Key: constant.Key));
        }
    }

    // ---- execução ----

    private CalculationOutput Run()
    {
        var calcExplanations = new Dictionary<string, FormulaExplanation>(StringComparer.Ordinal);
        foreach (var calc in _def.Calculations)
        {
            var (value, explanation) = Evaluate(calc.Formula);
            _env[calc.Key] = value;
            if (explanation is not null)
            {
                calcExplanations[calc.Key] = explanation;
            }
        }

        var values = _def.Definition.Calculations.Select(c => new CalculatedValue(c.Key, _env[c.Key])).ToList();

        ProductResult? product = null;
        FormulaExplanation? productExplanation = null;
        if (_def.Product is { } productFormula)
        {
            var (value, explanation) = Evaluate(productFormula);
            productExplanation = explanation;
            product = value.Kind == ValueKind.Item
                ? new ProductResult(value.Item!.Id, value.Item.Code, PendingKind.None, null)
                : new ProductResult(null, null, PendingOf(value), value.Reason);
        }

        var (lines, ruleExplanations) = MaterialLines();
        var (checks, checkExplanations) = Checks();
        var (routing, routingExplanations) = Routing();

        var result = new CalculationResult
        {
            Status = CalculationStatus.Completed,
            Values = values,
            Product = product,
            Lines = lines,
            Checks = checks,
            Steps = _steps,
            ResultHash = Hash(values, product, lines, checks),
            Routing = routing, // CFG-06: fora do hash do resultado (o roteiro é calculado na criação da OS)
        };

        CalculationExplanation? explained = _explain
            ? new CalculationExplanation(
                _def.Definition.Calculations.Where(c => calcExplanations.ContainsKey(c.Key)).Select(c => new CalculationExplanationEntry(c.Key, calcExplanations[c.Key])).ToList(),
                productExplanation,
                ruleExplanations,
                checkExplanations) { Routing = routingExplanations }
            : null;
        return new CalculationOutput(result, explained);
    }

    private (Value Value, FormulaExplanation? Explanation) Evaluate(CompiledFormula formula)
    {
        _where = formula.Location.ToString();
        _trace = _explain ? new Trace() : null;
        var value = Eval(formula.Tree);
        var explanation = _trace is null ? null : new FormulaExplanation(formula.Canonical, _trace.Names, _trace.Lookups, value.Describe());
        _trace = null;
        return (value, explanation);
    }

    private static PendingKind PendingOf(Value value) => value.Kind switch
    {
        ValueKind.Consult => PendingKind.Consult,
        ValueKind.ToDefine => PendingKind.ToDefine,
        _ => PendingKind.Error,
    };

    // ---- passos e prazo (CA 31 a 33) ----

    private void Step(int count = 1)
    {
        _steps += count;
        if (_steps > _maxSteps)
        {
            throw new Abort(new CalculationError(EngineErrorCodes.CalculationLimitExceeded,
                $"O cálculo passou de {_maxSteps} passos e foi interrompido.", 0, 0, _where));
        }

        if (_steps - _lastCheck >= EngineLimits.CancellationCheckInterval)
        {
            CheckCancellation();
        }
    }

    private void CheckCancellation()
    {
        _lastCheck = _steps;
        if (_token.IsCancellationRequested)
        {
            throw new Abort(new CalculationError(EngineErrorCodes.CalculationLimitExceeded, "O cálculo passou do tempo permitido e foi interrompido.", 0, 0, _where));
        }
    }

    private Value Fail(string code, string message, Node node) => Value.Failure(new CalculationError(code, message, node.Start, node.End, _where));

    // ---- avaliação ----

    private Value Eval(Node node)
    {
        Step();
        try
        {
            return EvalCore(node);
        }
        catch (OverflowException)
        {
            return Fail(EngineErrorCodes.NumericOverflow, "O resultado da conta é grande demais.", node);
        }
    }

    private Value EvalCore(Node node)
    {
        switch (node)
        {
            case NumberNode number:
                return Value.Of(number.Value);
            case TextNode text:
                return Value.Of(text.Value);
            case BoolNode flag:
                return Value.Of(flag.Value);
            case NameNode name:
            {
                var value = _env.TryGetValue(name.Name, out var found)
                    ? found
                    : Fail(EngineErrorCodes.UnknownName, $"O nome '{name.Name}' não tem valor.", node);
                _trace?.Use(name.Name, value);
                return value;
            }

            case NegNode neg:
            {
                var operand = Eval(neg.Operand);
                return operand.IsSpecial ? operand : Value.Of(-operand.Number);
            }

            case SumNode sum:
                return EvalSum(sum);
            case ProductNode product:
                return EvalProduct(product);
            case CompareNode compare:
                return EvalCompare(compare);
            case CallNode call:
                return EvalCall(call);
            default:
                return Fail(EngineErrorCodes.InvalidNode, "Elemento de fórmula desconhecido.", node);
        }
    }

    private Value EvalSum(SumNode sum)
    {
        var total = 0m;
        foreach (var term in sum.Terms)
        {
            var value = Eval(term.Operand);
            if (value.IsSpecial)
            {
                return value;
            }

            total = term.Subtract ? total - value.Number : total + value.Number;
        }

        return Value.Of(total);
    }

    private Value EvalProduct(ProductNode product)
    {
        var total = 1m;
        foreach (var factor in product.Factors)
        {
            var value = Eval(factor.Operand);
            if (value.IsSpecial)
            {
                return value;
            }

            if (factor.Divide)
            {
                if (value.Number == 0m)
                {
                    return Fail(EngineErrorCodes.DivisionByZero, "Divisão por zero.", factor.Operand);
                }

                total /= value.Number;
            }
            else
            {
                total *= value.Number;
            }
        }

        return Value.Of(total);
    }

    private Value EvalCompare(CompareNode compare)
    {
        var left = Eval(compare.Left);
        if (left.IsSpecial)
        {
            return left;
        }

        var right = Eval(compare.Right);
        if (right.IsSpecial)
        {
            return right;
        }

        if (left.Kind == ValueKind.Text)
        {
            var same = TableKeys.TextEquals(left.Text!, right.Text!);
            return Value.Of(compare.Operator == CompareOperator.Equal ? same : !same);
        }

        // Normalização da versão 1 (CA 20): 12 casas antes de toda comparação.
        var order = Numbers.Normalize12(left.Number).CompareTo(Numbers.Normalize12(right.Number));
        return Value.Of(compare.Operator switch
        {
            CompareOperator.Equal => order == 0,
            CompareOperator.NotEqual => order != 0,
            CompareOperator.Less => order < 0,
            CompareOperator.LessOrEqual => order <= 0,
            CompareOperator.Greater => order > 0,
            _ => order >= 0,
        });
    }

    private Value EvalCall(CallNode call)
    {
        var args = call.Arguments;
        switch (call.Function)
        {
            case "SE":
            {
                var condition = Eval(args[0]);
                return condition.IsSpecial ? condition : Eval(condition.Flag ? args[1] : args[2]);
            }

            case "E" or "OU":
            {
                var all = call.Function == "E";
                var result = all;
                foreach (var arg in args)
                {
                    var value = Eval(arg);
                    if (value.IsSpecial)
                    {
                        return value;
                    }

                    result = all ? result && value.Flag : result || value.Flag;
                }

                return Value.Of(result);
            }

            case "NAO":
            {
                var value = Eval(args[0]);
                return value.IsSpecial ? value : Value.Of(!value.Flag);
            }

            case "ARREDONDAR" or "ARREDONDAR_PARA_CIMA" or "ARREDONDAR_PARA_BAIXO":
                return EvalRound(call);
            case "MINIMO" or "MAXIMO":
                return EvalMinMax(call);
            case "ABS":
            {
                var value = Eval(args[0]);
                return value.IsSpecial ? value : Value.Of(Math.Abs(value.Number));
            }

            case "INFORMADO":
                return Value.Of(!_env[((NameNode)args[0]).Name].IsUnanswered);
            case "PADRAO":
            {
                var answer = _env[((NameNode)args[0]).Name];
                _trace?.Use(((NameNode)args[0]).Name, answer);
                return answer.IsUnanswered ? Eval(args[1]) : answer;
            }

            case "BUSCAR":
                return Lookup(call, range: false);
            case "BUSCAR_FAIXA":
                return Lookup(call, range: true);
            case "ITEM":
            {
                var code = ((TextNode)args[0]).Value;
                return _def.Items.TryGetValue(code, out var info)
                    ? Value.Of(new ItemRef(info.Code, info.Id))
                    : Fail(EngineErrorCodes.UnknownItem, $"O item '{Names.Safe(code)}' não existe.", call);
            }

            case "CONSULTAR":
                return Value.Consult(((TextNode)args[0]).Value);
            default:
                return Fail(EngineErrorCodes.UnknownName, $"A função '{Names.Safe(call.Function)}' não existe.", call);
        }
    }

    private Value EvalRound(CallNode call)
    {
        var value = Eval(call.Arguments[0]);
        if (value.IsSpecial)
        {
            return value;
        }

        var places = (int)((NumberNode)call.Arguments[1]).Value;
        if (call.Function == "ARREDONDAR")
        {
            return Value.Of(Math.Round(value.Number, places, MidpointRounding.AwayFromZero));
        }

        // Teto e piso partem do valor normalizado a 12 casas (CA 20): 55 / 5 nunca sobe nem desce um inteiro por causa do último dígito.
        var scale = Pow10(places);
        var scaled = Numbers.Normalize12(value.Number) * scale;
        var rounded = call.Function == "ARREDONDAR_PARA_CIMA"
            ? (scaled >= 0 ? decimal.Ceiling(scaled) : decimal.Floor(scaled))
            : decimal.Truncate(scaled);
        return Value.Of(rounded / scale);
    }

    private static decimal Pow10(int places)
    {
        var result = 1m;
        for (var i = 0; i < places; i++)
        {
            result *= 10m;
        }

        return result;
    }

    private Value EvalMinMax(CallNode call)
    {
        var isMin = call.Function == "MINIMO";
        decimal? best = null;
        foreach (var arg in call.Arguments)
        {
            var value = Eval(arg);
            if (value.IsSpecial)
            {
                return value;
            }

            if (best is null || (isMin ? value.Number < best : value.Number > best))
            {
                best = value.Number;
            }
        }

        return Value.Of(best ?? 0m);
    }

    // ---- busca em tabela (CA 22 e 32) ----

    private Value Lookup(CallNode call, bool range)
    {
        var table = _def.Tables[((NameNode)call.Arguments[0]).Name];
        var column = table.Columns[((NameNode)call.Arguments[1]).Name];
        var keys = new List<Value>();
        foreach (var arg in call.Arguments.Skip(2))
        {
            var value = Eval(arg);
            if (value.IsSpecial)
            {
                return value;
            }

            keys.Add(value);
        }

        var tableName = table.Definition.Key;
        var keyText = string.Join(", ", keys.Select(k => k.Describe()));
        var row = range ? FindRange(table, keys[0].Number) : FindExact(table, keys);
        if (row < 0)
        {
            _trace?.Lookups.Add(new LookupUse(tableName, table.Definition.Columns[column].Key, null, keyText));
            return Value.Consult(range
                ? $"O valor {keyText} passa da última faixa da tabela '{tableName}'."
                : $"A tabela '{tableName}' não tem linha para {keyText}.", tableName);
        }

        _trace?.Lookups.Add(new LookupUse(tableName, table.Definition.Columns[column].Key, row + 1, keyText));
        var cell = table.Definition.Rows[row][column];
        var definition = table.Definition.Columns[column];
        if (cell.Kind == CellKind.Empty)
        {
            return Value.ToDefine(new SpecialState(
                $"Valor não cadastrado na tabela '{tableName}', linha {row + 1}, coluna '{definition.Key}'.", tableName, definition.Key, row + 1));
        }

        if (cell.Kind == CellKind.Number)
        {
            return Value.Of(cell.Number);
        }

        return definition.Type == FormulaType.Item && _def.Items.TryGetValue(cell.Text!, out var item)
            ? Value.Of(new ItemRef(item.Code, item.Id))
            : Value.Of(cell.Text!);
    }

    private int FindExact(CompiledTable table, List<Value> keys)
    {
        if (_options.UseIndexes && table.ExactIndex is { } index)
        {
            Step();
            var builder = new StringBuilder();
            foreach (var key in keys)
            {
                if (key.Kind == ValueKind.Number)
                {
                    TableKeys.AppendNumber(builder, key.Number);
                }
                else
                {
                    TableKeys.AppendText(builder, key.Text!);
                }
            }

            return index.TryGetValue(builder.ToString(), out var hit) ? hit : -1;
        }

        var rows = table.Definition.Rows;
        for (var r = 0; r < rows.Count; r++)
        {
            Step();
            var match = true;
            for (var k = 0; k < keys.Count && match; k++)
            {
                var cell = rows[r][table.LookupColumns[k]];
                match = keys[k].Kind == ValueKind.Number
                    ? cell.Kind == CellKind.Number && Numbers.Normalize12(cell.Number) == Numbers.Normalize12(keys[k].Number)
                    : cell.Kind == CellKind.Text && TableKeys.TextEquals(cell.Text!, keys[k].Text!);
            }

            if (match)
            {
                return r;
            }
        }

        return -1;
    }

    private int FindRange(CompiledTable table, decimal value)
    {
        var target = Numbers.Normalize12(value);
        if (_options.UseIndexes && table.UptoValues is { } uptos)
        {
            Step();
            var low = 0;
            var high = uptos.Length - 1;
            var answer = -1;
            while (low <= high)
            {
                var mid = low + ((high - low) / 2);
                if (uptos[mid] >= target)
                {
                    answer = mid;
                    high = mid - 1;
                }
                else
                {
                    low = mid + 1;
                }
            }

            return answer;
        }

        var rows = table.Definition.Rows;
        for (var r = 0; r < rows.Count; r++)
        {
            Step();
            if (Numbers.Normalize12(rows[r][table.UptoColumn].Number) >= target)
            {
                return r;
            }
        }

        return -1;
    }

    // ---- regras de material (CA 26 e 27) ----

    private sealed record Entry(CompiledRule Rule, decimal Quantity, decimal Scrap);

    private sealed class Slot
    {
        public ItemRef? Item { get; init; }

        public List<Entry> Entries { get; } = [];

        public MaterialLine? Pending { get; init; }
    }

    private sealed class RuleNote
    {
        public bool Included { get; set; } = true;

        public string? Reason { get; set; }

        public FormulaExplanation? Condition { get; set; }

        public FormulaExplanation? Item { get; set; }

        public FormulaExplanation? Quantity { get; set; }

        public FormulaExplanation? Scrap { get; set; }
    }

    private (List<MaterialLine> Lines, List<RuleExplanation> Explanations) MaterialLines()
    {
        var slots = new List<Slot>();
        var byItem = new Dictionary<Guid, Slot>();
        var notes = new Dictionary<Guid, RuleNote>();
        var order = new List<Guid>();

        foreach (var rule in _def.Rules)
        {
            var id = rule.Definition.Id;
            var note = new RuleNote();
            notes[id] = note;
            order.Add(id);

            MaterialLine Pending(Value cause, ItemRef? item, string? code = null, string? reason = null) => new(
                0, rule.Definition.Group, item?.Id, item?.Code, null, null, 0m, code is null ? PendingOf(cause) : PendingKind.Error, code ?? (cause.Kind == ValueKind.Error ? cause.Error!.Code : null), reason ?? cause.Reason, [id]);

            void AddPending(MaterialLine line) => slots.Add(new Slot { Pending = line, Item = null });

            if (rule.Condition is { } conditionFormula)
            {
                var (condition, explanation) = Evaluate(conditionFormula);
                note.Condition = explanation;
                if (condition.IsSpecial)
                {
                    note.Reason = "Condição sem valor: " + condition.Reason;
                    AddPending(Pending(condition, null));
                    continue;
                }

                if (!condition.Flag)
                {
                    note.Included = false;
                    note.Reason = "A condição \"Quando entra\" deu falso.";
                    continue;
                }
            }

            var (item, itemExplanation) = Evaluate(rule.Item);
            note.Item = itemExplanation;
            if (item.IsSpecial)
            {
                note.Reason = "Item sem valor: " + item.Reason;
                AddPending(Pending(item, null));
                continue;
            }

            var (quantity, quantityExplanation) = Evaluate(rule.Quantity);
            note.Quantity = quantityExplanation;
            if (quantity.IsSpecial)
            {
                note.Reason = "Quantidade sem valor: " + quantity.Reason;
                AddPending(Pending(quantity, item.Item));
                continue;
            }

            var scrap = 0m;
            if (rule.Scrap is { } scrapFormula)
            {
                var (scrapValue, scrapExplanation) = Evaluate(scrapFormula);
                note.Scrap = scrapExplanation;
                if (scrapValue.IsSpecial)
                {
                    note.Reason = "Perda sem valor: " + scrapValue.Reason;
                    AddPending(Pending(scrapValue, item.Item));
                    continue;
                }

                scrap = Math.Round(scrapValue.Number, 4, MidpointRounding.AwayFromZero);
                if (scrap < 0m || scrap > 100m)
                {
                    note.Reason = "Perda fora de 0 a 100.";
                    AddPending(Pending(Value.Consult(string.Empty), item.Item, EngineErrorCodes.InvalidScrap, "A perda precisa estar entre 0 e 100%."));
                    continue;
                }
            }

            if (quantity.Number <= 0m)
            {
                note.Included = false;
                note.Reason = quantity.Number == 0m ? "A quantidade deu zero." : "A quantidade deu negativa.";
                continue;
            }

            if (!byItem.TryGetValue(item.Item!.Id, out var slot))
            {
                slot = new Slot { Item = item.Item };
                byItem[item.Item.Id] = slot;
                slots.Add(slot);
            }

            slot.Entries.Add(new Entry(rule, quantity.Number, scrap));
        }

        var lines = new List<MaterialLine>();
        foreach (var slot in slots)
        {
            var line = slot.Pending ?? Merge(slot, notes);
            if (line is not null)
            {
                lines.Add(line with { Sequence = lines.Count + 1 });
            }
        }

        var explanations = _explain
            ? order.Select(id => new RuleExplanation(id, notes[id].Included, notes[id].Reason, notes[id].Condition, notes[id].Item, notes[id].Quantity, notes[id].Scrap)).ToList()
            : [];
        return (lines, explanations);
    }

    private MaterialLine? Merge(Slot slot, Dictionary<Guid, RuleNote> notes)
    {
        var item = slot.Item!;
        var ids = slot.Entries.Select(e => e.Rule.Definition.Id).ToList();
        var group = slot.Entries[0].Rule.Definition.Group;
        var stockUnit = _def.ItemsById[item.Id].StockUnitId;

        MaterialLine PendingLine(string code, string reason) => new(0, group, item.Id, item.Code, null, null, 0m, PendingKind.Error, code, reason, ids);

        if (slot.Entries.Select(e => e.Scrap).Distinct().Count() > 1)
        {
            return PendingLine(EngineErrorCodes.ScrapMismatch, $"Regras diferentes pedem o item '{item.Code}' com perdas diferentes; ajuste para a mesma perda.");
        }

        var total = 0m;
        foreach (var entry in slot.Entries)
        {
            var unit = entry.Rule.Definition.UnitId ?? stockUnit;
            var quantity = entry.Quantity;
            if (unit != stockUnit)
            {
                decimal? converted;
                try
                {
                    converted = _converter?.Convert(item.Id, quantity, unit, stockUnit);
                }
                catch (OverflowException)
                {
                    return PendingLine(EngineErrorCodes.NumericOverflow, $"A conversão de unidade do item '{item.Code}' deu um número grande demais.");
                }
#pragma warning disable CA1031 // A porta é código de fora do motor: qualquer falha dela vira pendência da linha, nunca exceção.
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return PendingLine(EngineErrorCodes.UnitConversionMissing, $"A conversão de unidade do item '{item.Code}' falhou.");
                }
#pragma warning restore CA1031

                if (converted is null)
                {
                    return PendingLine(EngineErrorCodes.UnitConversionMissing, $"Não há conversão cadastrada para o item '{item.Code}' entre a unidade da regra e a unidade de estoque.");
                }

                quantity = converted.Value;
            }

            try
            {
                total += quantity;
            }
            catch (OverflowException)
            {
                return PendingLine(EngineErrorCodes.NumericOverflow, "A soma das quantidades é grande demais.");
            }
        }

        var rounded = Math.Round(total, 4, MidpointRounding.AwayFromZero);
        if (rounded <= 0m)
        {
            foreach (var id in ids)
            {
                notes[id].Included = false;
                notes[id].Reason = "A quantidade arredondada a 4 casas deu zero.";
            }

            return null;
        }

        return new MaterialLine(0, group, item.Id, item.Code, rounded, stockUnit, slot.Entries[0].Scrap, PendingKind.None, null, null, ids);
    }

    // ---- verificações ----

    private (List<CheckOutcome> Outcomes, List<CheckExplanationEntry> Explanations) Checks()
    {
        var outcomes = new List<CheckOutcome>();
        var explanations = new List<CheckExplanationEntry>();
        foreach (var check in _def.Checks)
        {
            var (value, explanation) = Evaluate(check.Formula);
            if (explanation is not null)
            {
                explanations.Add(new CheckExplanationEntry(check.Definition.Id, explanation));
            }

            outcomes.Add(value.IsSpecial
                ? new CheckOutcome(check.Definition.Id, check.Definition.Severity, CheckState.Pending, "Não foi possível verificar: " + value.Reason)
                : value.Flag
                    ? new CheckOutcome(check.Definition.Id, check.Definition.Severity, CheckState.Passed, null)
                    : new CheckOutcome(check.Definition.Id, check.Definition.Severity, CheckState.Failed, Substitute(check.Definition.Message)));
        }

        return (outcomes, explanations);
    }

    /// <summary>Troca <c>{chave}</c> pelo valor do configurador; só troca de texto, nada é avaliado.</summary>
    private string Substitute(string message)
    {
        var builder = new StringBuilder();
        var i = 0;
        while (i < message.Length)
        {
            var close = message[i] == '{' ? message.IndexOf('}', i + 1) : -1;
            if (close > i && _env.TryGetValue(message[(i + 1)..close], out var value) && !value.IsSpecial)
            {
                builder.Append(value.Describe());
                i = close + 1;
            }
            else
            {
                builder.Append(message[i]);
                i++;
            }
        }

        return builder.ToString();
    }

    // ---- regras de roteiro (CFG-06) ----

    /// <summary>
    /// Por letra: "Quando entra" (sem valor = indefinido, a aplicação mantém a etapa) e "Horas" arredondadas a 4 casas (sem valor = pendência, a aplicação
    /// usa as do roteiro). Etapa que não entra não calcula as horas. Os limites (negativo, teto) são da aplicação, que conhece as etapas.
    /// </summary>
    private (List<RoutingOutcome> Outcomes, List<RoutingExplanation> Explanations) Routing()
    {
        var outcomes = new List<RoutingOutcome>();
        var explanations = new List<RoutingExplanation>();
        foreach (var rule in _def.Routing)
        {
            var def = rule.Definition;
            FormulaExplanation? conditionWhy = null;
            FormulaExplanation? hoursWhy = null;
            bool? included = true;
            var conditionPending = PendingKind.None;
            string? reason = null;
            if (rule.Condition is { } condition)
            {
                var (value, explanation) = Evaluate(condition);
                conditionWhy = explanation;
                if (value.IsSpecial)
                {
                    included = null;
                    conditionPending = PendingOf(value);
                    reason = "Quando entra sem valor: " + value.Reason;
                }
                else
                {
                    included = value.Flag;
                    if (!value.Flag)
                    {
                        reason = "A condição \"Quando entra\" deu falso.";
                    }
                }
            }

            decimal? hours = null;
            var hoursPending = PendingKind.None;
            if (included != false && rule.Hours is { } formula)
            {
                var (value, explanation) = Evaluate(formula);
                hoursWhy = explanation;
                if (value.IsSpecial)
                {
                    hoursPending = PendingOf(value);
                    reason ??= "Horas sem valor: " + value.Reason;
                }
                else
                {
                    hours = Math.Round(value.Number, 4, MidpointRounding.AwayFromZero);
                }
            }

            outcomes.Add(new RoutingOutcome(def.Id, def.Code, included, conditionPending, hours, hoursPending, reason));
            if (_explain)
            {
                explanations.Add(new RoutingExplanation(def.Id, conditionWhy, hoursWhy));
            }
        }

        return (outcomes, explanations);
    }

    // ---- hash do resultado (CA 28) ----

    private static string Hash(List<CalculatedValue> values, ProductResult? product, List<MaterialLine> lines, List<CheckOutcome> checks)
    {
        var text = new StringBuilder();
        text.Append("engine=").Append(EngineLimits.EngineVersion).Append('\n');
        foreach (var value in values)
        {
            text.Append("v:").Append(value.Key).Append('=').Append(value.Value.Kind).Append(':').Append(value.Value.Describe()).Append('\n');
        }

        if (product is not null)
        {
            text.Append("p:").Append(product.ItemId).Append('|').Append(product.Pending).Append('|').Append(product.PendingReason).Append('\n');
        }

        foreach (var line in lines)
        {
            text.Append("l:").Append(line.Sequence).Append('|').Append(line.Group).Append('|').Append(line.ItemId).Append('|')
                .Append(line.Quantity is { } q ? Numbers.Format(q) : "-").Append('|').Append(line.UnitId).Append('|').Append(Numbers.Format(line.ScrapPct)).Append('|')
                .Append(line.Pending).Append('|').Append(line.PendingCode).Append('|').Append(line.PendingReason).Append('|')
                .Append(string.Join(',', line.RuleIds)).Append('\n');
        }

        foreach (var check in checks)
        {
            text.Append("c:").Append(check.Id).Append('|').Append(check.Severity).Append('|').Append(check.State).Append('|').Append(check.Message).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }
}
