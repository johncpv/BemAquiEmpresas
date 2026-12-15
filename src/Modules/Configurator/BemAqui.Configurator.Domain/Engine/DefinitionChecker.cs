using System.Text;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Conferência estática de uma definição (03 §7, CA 14 a 17): devolve a lista de erros; quem decide gravar "Com erro" ou recusar é a aplicação.</summary>
public static class DefinitionChecker
{
    public static DefinitionCheck Check(ConfiguratorDefinition definition, IItemLookup items, CheckOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(items);
        return new Run(definition, items, options ?? new CheckOptions()).Execute();
    }

    /// <summary>Nomes de valor que a fórmula usa, na ordem em que aparecem, sem repetir. Tabela e coluna de <c>BUSCAR</c> não contam.</summary>
    internal static List<string> UsedNameList(Node root)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is NameNode name)
            {
                if (seen.Add(name.Name))
                {
                    result.Add(name.Name);
                }

                continue;
            }

            var children = node.Children;
            var skip = node is CallNode { Function: "BUSCAR" or "BUSCAR_FAIXA" } ? 2 : 0;
            for (var i = children.Count - 1; i >= skip; i--)
            {
                stack.Push(children[i]);
            }
        }

        return result;
    }

    private sealed class Run(ConfiguratorDefinition def, IItemLookup lookup, CheckOptions options)
    {
        private readonly List<DefinitionIssue> _errors = [];
        private readonly List<DefinitionIssue> _warnings = [];
        private readonly Dictionary<string, FormulaType> _types = new(StringComparer.Ordinal);
        private readonly HashSet<string> _pendingCalcs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, QuestionDef> _questions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TableDef> _tableDefs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ItemInfo?> _itemCache = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ItemInfo> _foundItems = new(StringComparer.Ordinal);
        private FormulaLocation _loc = new(LocationKind.Definition);

        /// <summary>Definição montada à mão com nulo onde precisa de texto ou lista: vira erro tipado, nunca exceção.</summary>
        private bool CheckNulls()
        {
            var loc = new FormulaLocation(LocationKind.Definition);
            var bad =
                def.Questions is null || def.Constants is null || def.Tables is null || def.Calculations is null || def.Rules is null || def.Checks is null
                || def.Routing is null || def.Routing.Any(r => r is null || r.Code is null)
                || def.Questions.Any(q => q is null || q.Key is null || (q.Options is not null && q.Options.Any(o => o is null)))
                || def.Constants.Any(c => c is null || c.Key is null)
                || def.Calculations.Any(c => c is null || c.Key is null || c.Formula is null)
                || def.Tables.Any(t => t is null || t.Key is null || t.Columns is null || t.Rows is null
                    || t.Columns.Any(c => c is null || c.Key is null)
                    || t.Rows.Any(r => r is null || r.Any(c => c.Kind == CellKind.Text && c.Text is null)))
                || def.Rules.Any(r => r is null || r.Item is null || r.Quantity is null)
                || def.Checks.Any(c => c is null || c.Formula is null)
                || (def.Product is not null && def.Product.Formula is null);
            if (bad)
            {
                Error(EngineErrorCodes.InvalidDefinition, "A definição tem item sem chave, texto ou lista (valor nulo).", loc);
            }

            return !bad;
        }

        public DefinitionCheck Execute()
        {
            if (!CheckNulls() || !CheckCounts())
            {
                return Finish(null);
            }

            RegisterNames();
            var tables = BuildTables();

            var calcs = def.Calculations.Select(c => (Def: c, Loc: new FormulaLocation(LocationKind.Calculation, c.Key, Field: "fórmula"))).ToList();
            var parsedCalcs = calcs.Select(c => Parse(c.Def.Formula, c.Loc)).ToList();

            var order = Order(parsedCalcs);
            var compiledCalcs = new List<CompiledCalculation>();
            foreach (var index in order)
            {
                var calc = calcs[index];
                if (parsedCalcs[index] is not { } tree)
                {
                    continue;
                }

                var formula = Compile(tree, calc.Def.Formula, calc.Loc, calc.Def.Expected);
                _types[calc.Def.Key] = formula.Type;
                _pendingCalcs.Remove(calc.Def.Key);
                compiledCalcs.Add(new CompiledCalculation(calc.Def, formula));
            }

            // Cálculos presos num ciclo ou com erro de sintaxe ficam sem tipo (Any) para não gerar erro em cascata.
            foreach (var key in _pendingCalcs)
            {
                _types[key] = FormulaType.Any;
            }

            _pendingCalcs.Clear();

            CompiledFormula? product = null;
            if (def.Product is { } productRule)
            {
                var loc = new FormulaLocation(LocationKind.ProductRule, Field: "fórmula");
                if (Parse(productRule.Formula, loc) is { } tree)
                {
                    product = Compile(tree, productRule.Formula, loc, FormulaType.Item);
                }
            }

            var rules = new List<CompiledRule>();
            foreach (var rule in def.Rules)
            {
                var item = RulePart(rule, rule.Item, "item", FormulaType.Item);
                var quantity = RulePart(rule, rule.Quantity, "quantidade", FormulaType.Number);
                var condition = RulePart(rule, rule.Condition, "condição", FormulaType.Logical);
                var scrap = RulePart(rule, rule.Scrap, "perda", FormulaType.Number);
                CheckGroup(rule);
                if (item is not null && quantity is not null && (rule.Condition is null || condition is not null) && (rule.Scrap is null || scrap is not null))
                {
                    rules.Add(new CompiledRule(rule, item, quantity, condition, scrap));
                }
            }

            var checks = new List<CompiledCheck>();
            foreach (var check in def.Checks)
            {
                var loc = new FormulaLocation(LocationKind.Check, Id: check.Id, Field: "fórmula");
                if (Parse(check.Formula, loc) is { } tree)
                {
                    checks.Add(new CompiledCheck(check, Compile(tree, check.Formula, loc, FormulaType.Logical)));
                }

                if (string.IsNullOrWhiteSpace(check.Message) || check.Message.Length > 200 || TextRules.Problem(check.Message) is not null)
                {
                    Error(EngineErrorCodes.InvalidDefinition, "A mensagem da verificação é obrigatória, tem até 200 caracteres e não leva quebra de linha.", loc);
                }
            }

            var routing = new List<CompiledRouting>();
            foreach (var rule in def.Routing)
            {
                var condition = RoutingPart(rule, rule.Condition, "quando entra", FormulaType.Logical);
                var hours = RoutingPart(rule, rule.Hours, "horas", FormulaType.Number);
                if ((rule.Condition is null || condition is not null) && (rule.Hours is null || hours is not null))
                {
                    routing.Add(new CompiledRouting(rule, condition, hours));
                }
            }

            if (options.ForRelease)
            {
                CheckScrap(rules);
            }

            if (_errors.Count > 0)
            {
                return Finish(null);
            }

            return Finish(new CompiledDefinition(def, compiledCalcs, product, rules, checks, tables, new Dictionary<string, ItemInfo>(_foundItems, StringComparer.Ordinal)) { Routing = routing });
        }

        /// <summary>O grupo da regra vai para a lista de materiais e para o texto do hash: sem controle, sem barra vertical, até 200 caracteres.</summary>
        private void CheckGroup(MaterialRuleDef rule)
        {
            if (rule.Group is null)
            {
                return;
            }

            var loc = new FormulaLocation(LocationKind.MaterialRule, Id: rule.Id, Field: "grupo");
            if (rule.Group.Length > EngineLimits.MaxTextValueLength)
            {
                Error(EngineErrorCodes.LimitExceeded, $"O grupo tem mais de {EngineLimits.MaxTextValueLength} caracteres.", loc);
            }
            else if (rule.Group.Contains('|', StringComparison.Ordinal))
            {
                Error(EngineErrorCodes.InvalidText, "O grupo não pode conter a barra vertical.", loc);
            }
            else if (TextRules.Problem(rule.Group) is { } problem)
            {
                Error(EngineErrorCodes.InvalidText, $"O grupo: {problem}", loc);
            }
        }

        private CompiledFormula? RoutingPart(RoutingRuleDef rule, string? text, string field, FormulaType expected)
        {
            if (text is null)
            {
                return null;
            }

            var loc = new FormulaLocation(LocationKind.RoutingRule, rule.Code, rule.Id, field);
            return Parse(text, loc) is { } tree ? Compile(tree, text, loc, expected) : null;
        }

        private CompiledFormula? RulePart(MaterialRuleDef rule, string? text, string field, FormulaType expected)
        {
            if (text is null)
            {
                return null;
            }

            var loc = new FormulaLocation(LocationKind.MaterialRule, Id: rule.Id, Field: field);
            return Parse(text, loc) is { } tree ? Compile(tree, text, loc, expected) : null;
        }

        private DefinitionCheck Finish(CompiledDefinition? compiled)
        {
            var types = new Dictionary<string, FormulaType>(StringComparer.Ordinal);
            foreach (var calc in def.Calculations ?? [])
            {
                if (calc?.Key is { } key && _types.TryGetValue(key, out var type))
                {
                    types[key] = type;
                }
            }

            return new(_errors, _warnings, _errors.Count == 0 ? compiled : null, types);
        }

        // ---- limites e nomes ----

        private bool CheckCounts()
        {
            var ok = true;
            void Limit(int count, int max, string what)
            {
                if (count > max)
                {
                    Error(EngineErrorCodes.LimitExceeded, $"A definição tem {count} {what}; o limite é {max}.", new FormulaLocation(LocationKind.Definition));
                    ok = false;
                }
            }

            Limit(def.Questions.Count, EngineLimits.MaxQuestions, "perguntas");
            Limit(def.Constants.Count, EngineLimits.MaxConstants, "constantes técnicas");
            Limit(def.Calculations.Count, EngineLimits.MaxCalculations, "cálculos");
            Limit(def.Rules.Count, EngineLimits.MaxMaterialRules, "regras de material");
            Limit(def.Checks.Count, EngineLimits.MaxChecks, "verificações");
            Limit(def.Routing.Count, EngineLimits.MaxRoutingRules, "regras de roteiro");
            Limit(def.Tables.Count, EngineLimits.MaxTables, "tabelas");
            foreach (var table in def.Tables)
            {
                Limit(table.Columns.Count, EngineLimits.MaxColumnsPerTable, $"colunas na tabela '{Names.Safe(table.Key)}'");
                Limit(table.Rows.Count, EngineLimits.MaxRowsPerTable, $"linhas na tabela '{Names.Safe(table.Key)}'");
            }

            if (ok)
            {
                ok = CheckVolume();
            }

            return ok;
        }

        /// <summary>Volume global (M-4): células e bytes de texto somados, conferidos antes de montar qualquer tabela.</summary>
        private bool CheckVolume()
        {
            var loc = new FormulaLocation(LocationKind.Definition);
            long cells = 0;
            foreach (var table in def.Tables)
            {
                foreach (var row in table.Rows)
                {
                    cells += row.Count;
                }
            }

            if (cells > EngineLimits.MaxCellsPerDefinition)
            {
                Error(EngineErrorCodes.LimitExceeded, $"A definição tem {cells} células de tabela; o limite é {EngineLimits.MaxCellsPerDefinition}.", loc);
                return false;
            }

            long bytes = 0;
            foreach (var table in def.Tables)
            {
                foreach (var cell in table.Rows.SelectMany(r => r))
                {
                    if (cell.Kind == CellKind.Text)
                    {
                        bytes += Encoding.UTF8.GetByteCount(cell.Text!);
                    }
                }
            }

            foreach (var text in def.Questions.SelectMany(q => q.Options ?? []).Concat(def.Calculations.Select(c => c.Formula)))
            {
                bytes += Encoding.UTF8.GetByteCount(text);
            }

            if (bytes > EngineLimits.MaxTextBytesPerDefinition)
            {
                Error(EngineErrorCodes.LimitExceeded, $"A definição tem {bytes} bytes de texto; o limite é {EngineLimits.MaxTextBytesPerDefinition}.", loc);
                return false;
            }

            return true;
        }

        private void RegisterNames()
        {
            foreach (var question in def.Questions)
            {
                var loc = new FormulaLocation(LocationKind.Question, question.Key);
                Register(question.Key, question.Type, loc);
                _questions.TryAdd(question.Key, question);
                CheckQuestion(question, loc);
            }

            foreach (var constant in def.Constants)
            {
                Register(constant.Key, FormulaType.Number, new FormulaLocation(LocationKind.Constant, constant.Key));
            }

            foreach (var calc in def.Calculations)
            {
                // O tipo do cálculo só se conhece depois da análise; reserva o nome já.
                var loc = new FormulaLocation(LocationKind.Calculation, calc.Key);
                if (!Names.IsValidKey(calc.Key))
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A chave '{Names.Safe(calc.Key)}' não é válida.", loc);
                }
                else if (_types.ContainsKey(calc.Key) || !_pendingCalcs.Add(calc.Key))
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A chave '{calc.Key}' está repetida: perguntas, constantes técnicas e cálculos dividem o mesmo nome.", loc);
                }
            }
        }

        private void Register(string key, FormulaType type, FormulaLocation loc)
        {
            if (!Names.IsValidKey(key))
            {
                Error(EngineErrorCodes.InvalidDefinition, $"A chave '{Names.Safe(key)}' não é válida: use minúsculas, números e _, começando por letra, até {EngineLimits.MaxNameLength} caracteres.", loc);
            }
            else if (!_types.TryAdd(key, type))
            {
                Error(EngineErrorCodes.InvalidDefinition, $"A chave '{key}' está repetida: perguntas, constantes técnicas e cálculos dividem o mesmo nome.", loc);
            }
        }

        private void CheckQuestion(QuestionDef question, FormulaLocation loc)
        {
            if (question.Min is { } min && question.Max is { } max && min > max)
            {
                Error(EngineErrorCodes.InvalidDefinition, "O mínimo da pergunta é maior que o máximo.", loc);
            }

            if (question.Kind != QuestionKind.Option)
            {
                return;
            }

            var choices = question.Options ?? [];
            if (choices.Count is 0 or > EngineLimits.MaxOptionsPerQuestion)
            {
                Error(EngineErrorCodes.InvalidDefinition, $"Pergunta de opção precisa de 1 a {EngineLimits.MaxOptionsPerQuestion} opções.", loc);
                return;
            }

            var seen = new HashSet<string>(TableKeys.TextComparer);
            foreach (var option in choices)
            {
                if (string.IsNullOrWhiteSpace(option))
                {
                    Error(EngineErrorCodes.InvalidText, "Opção vazia.", loc);
                }
                else if (option.Length > EngineLimits.MaxTextValueLength)
                {
                    Error(EngineErrorCodes.InvalidText, "Opção com mais de 200 caracteres.", loc);
                }
                else if (TextRules.Problem(option) is { } problem)
                {
                    Error(EngineErrorCodes.InvalidText, problem, loc);
                }
                else if (!seen.Add(option))
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A opção '{option}' está repetida.", loc);
                }
            }
        }

        // ---- tabelas ----

        private Dictionary<string, CompiledTable> BuildTables()
        {
            var result = new Dictionary<string, CompiledTable>(StringComparer.Ordinal);
            foreach (var table in def.Tables)
            {
                var loc = new FormulaLocation(LocationKind.Table, table.Key);
                if (!Names.IsValidKey(table.Key) || !_tableDefs.TryAdd(table.Key, table))
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A chave da tabela '{Names.Safe(table.Key)}' é inválida ou está repetida.", loc);
                    continue;
                }

                if (BuildTable(table, loc) is { } compiled)
                {
                    result[table.Key] = compiled;
                }
            }

            return result;
        }

        private CompiledTable? BuildTable(TableDef table, FormulaLocation loc)
        {
            var before = _errors.Count;
            var columns = new Dictionary<string, int>(StringComparer.Ordinal);
            var lookupColumns = new List<int>();
            var upto = -1;
            for (var i = 0; i < table.Columns.Count; i++)
            {
                var column = table.Columns[i];
                if (!Names.IsValidKey(column.Key) || !columns.TryAdd(column.Key, i))
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A coluna '{Names.Safe(column.Key)}' tem chave inválida ou repetida.", loc);
                    continue;
                }

                var typeOk = column.Role switch
                {
                    ColumnRole.Lookup => column.Type is FormulaType.Number or FormulaType.Text,
                    ColumnRole.Upto => column.Type == FormulaType.Number,
                    _ => column.Type is FormulaType.Number or FormulaType.Text or FormulaType.Item,
                };
                if (!typeOk)
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A coluna '{column.Key}' tem um tipo que o papel dela não aceita.", loc);
                }

                if (column.Role == ColumnRole.Lookup)
                {
                    lookupColumns.Add(i);
                }
                else if (column.Role == ColumnRole.Upto)
                {
                    if (upto >= 0)
                    {
                        Error(EngineErrorCodes.InvalidDefinition, "A tabela por faixa tem só uma coluna 'até'.", loc);
                    }

                    upto = i;
                }
            }

            if (table.Kind == TableKind.Exact && (lookupColumns.Count == 0 || upto >= 0))
            {
                Error(EngineErrorCodes.InvalidDefinition, "Tabela exata precisa de ao menos uma coluna 'Procurar por' e não tem coluna 'até'.", loc);
            }

            if (table.Kind == TableKind.Range && (upto < 0 || lookupColumns.Count > 0))
            {
                Error(EngineErrorCodes.InvalidDefinition, "Tabela por faixa tem uma coluna 'até' e nenhuma 'Procurar por'.", loc);
            }

            if (_errors.Count > before)
            {
                return null;
            }

            var exact = table.Kind == TableKind.Exact ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
            var uptoValues = table.Kind == TableKind.Range ? new decimal[table.Rows.Count] : null;
            for (var r = 0; r < table.Rows.Count; r++)
            {
                var row = table.Rows[r];
                if (row.Count != table.Columns.Count)
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A linha {r + 1} tem {row.Count} células; a tabela tem {table.Columns.Count} colunas.", loc);
                    continue;
                }

                var key = new StringBuilder();
                for (var c = 0; c < row.Count; c++)
                {
                    CheckCell(table, table.Columns[c], row[c], r, loc);
                    if (table.Columns[c].Role == ColumnRole.Lookup)
                    {
                        if (row[c].Kind == CellKind.Number)
                        {
                            TableKeys.AppendNumber(key, row[c].Number);
                        }
                        else if (row[c].Kind == CellKind.Text)
                        {
                            TableKeys.AppendText(key, row[c].Text!);
                        }
                    }
                }

                if (exact is not null && !exact.TryAdd(key.ToString(), r))
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A combinação 'Procurar por' da linha {r + 1} repete a de outra linha.", loc);
                }

                if (uptoValues is not null && row[upto].Kind == CellKind.Number)
                {
                    uptoValues[r] = Numbers.Normalize12(row[upto].Number);
                    if (r > 0 && uptoValues[r] <= uptoValues[r - 1])
                    {
                        Error(EngineErrorCodes.InvalidDefinition, $"A coluna 'até' precisa ser crescente: confira a linha {r + 1}.", loc);
                    }
                }
            }

            return _errors.Count > before ? null : new CompiledTable(table, columns, lookupColumns, upto, exact, uptoValues);
        }

        private void CheckCell(TableDef table, ColumnDef column, TableCell cell, int row, FormulaLocation loc)
        {
            if (cell.Kind == CellKind.Empty)
            {
                if (column.Role != ColumnRole.Value)
                {
                    Error(EngineErrorCodes.InvalidDefinition, $"A linha {row + 1} deixou vazia a coluna '{column.Key}', que é de busca.", loc);
                }

                return;
            }

            if ((column.Type == FormulaType.Number) != (cell.Kind == CellKind.Number))
            {
                Error(EngineErrorCodes.InvalidDefinition, $"A linha {row + 1} tem, na coluna '{column.Key}', um valor de tipo diferente do da coluna.", loc);
                return;
            }

            if (cell.Kind == CellKind.Text && cell.Text!.Length > EngineLimits.MaxTextValueLength)
            {
                Error(EngineErrorCodes.LimitExceeded, $"A linha {row + 1} tem um texto com mais de {EngineLimits.MaxTextValueLength} caracteres.", loc);
            }
            else if (cell.Kind == CellKind.Text && TextRules.Problem(cell.Text!) is { } problem)
            {
                Error(EngineErrorCodes.InvalidText, $"A linha {row + 1}, coluna '{column.Key}': {problem}", loc);
                return;
            }

            if (column.Type == FormulaType.Item && cell.Kind == CellKind.Text)
            {
                ResolveItem(cell.Text!, new FormulaLocation(LocationKind.Table, table.Key, Field: $"linha {row + 1}, coluna {column.Key}"), 0, 0);
            }
        }

        // ---- análise, ordem e ciclos ----

        private Node? Parse(string? text, FormulaLocation loc)
        {
            var result = FormulaParser.Parse(text);
            if (result.Error is { } error)
            {
                _errors.Add(new DefinitionIssue(error.Code, error.Message, loc, error.Start, error.End));
                return null;
            }

            return result.Tree;
        }

        private List<int> Order(List<Node?> parsed)
        {
            var count = def.Calculations.Count;
            var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < count; i++)
            {
                indexOf.TryAdd(def.Calculations[i].Key, i);
            }

            var deps = new List<int>[count];
            var remaining = new int[count];
            var dependents = new List<int>[count];
            for (var i = 0; i < count; i++)
            {
                deps[i] = [];
                dependents[i] = [];
            }

            for (var i = 0; i < count; i++)
            {
                if (parsed[i] is not { } tree)
                {
                    continue;
                }

                foreach (var name in UsedNameList(tree))
                {
                    if (indexOf.TryGetValue(name, out var target) && !deps[i].Contains(target))
                    {
                        deps[i].Add(target);
                        dependents[target].Add(i);
                        remaining[i]++;
                    }
                }
            }

            var queue = new Queue<int>(Enumerable.Range(0, count).Where(i => remaining[i] == 0));
            var order = new List<int>();
            while (queue.Count > 0)
            {
                var next = queue.Dequeue();
                order.Add(next);
                foreach (var dependent in dependents[next])
                {
                    if (--remaining[dependent] == 0)
                    {
                        queue.Enqueue(dependent);
                    }
                }
            }

            if (order.Count < count)
            {
                ReportCycles(count, remaining, deps);
            }

            return order;
        }

        private void ReportCycles(int count, int[] remaining, List<int>[] deps)
        {
            var reported = new bool[count];
            for (var start = 0; start < count; start++)
            {
                if (remaining[start] == 0 || reported[start])
                {
                    continue;
                }

                // Segue a primeira dependência ainda presa até repetir um nó: o trecho repetido é o ciclo.
                var path = new List<int>();
                var position = new Dictionary<int, int>();
                var current = start;
                var closed = false;
                while (true)
                {
                    if (position.TryGetValue(current, out _))
                    {
                        closed = true;
                        break;
                    }

                    position[current] = path.Count;
                    path.Add(current);
                    var next = deps[current].FirstOrDefault(d => remaining[d] > 0, -1);
                    if (next < 0)
                    {
                        break;
                    }

                    current = next;
                }

                if (!closed)
                {
                    reported[start] = true;
                    continue;
                }

                var cycle = path.Skip(position[current]).ToList();
                foreach (var node in cycle)
                {
                    reported[node] = true;
                }

                var names = cycle.Select(i => def.Calculations[i].Key).ToList();
                names.Add(names[0]);
                Error(EngineErrorCodes.Cycle, "Os cálculos dependem uns dos outros em círculo: " + string.Join(" → ", names) + ".",
                    new FormulaLocation(LocationKind.Calculation, def.Calculations[cycle[0]].Key, Field: "fórmula"));
            }
        }

        // ---- tipos ----

        private CompiledFormula Compile(Node tree, string source, FormulaLocation loc, FormulaType? expected)
        {
            _loc = loc;
            var type = Infer(tree);
            if (expected is { } want && want != FormulaType.Any && type != FormulaType.Any && type != want)
            {
                Error(EngineErrorCodes.ResultType, $"O resultado deve ser {TypeName(want)}, mas a fórmula dá {TypeName(type)}.", loc, tree.Start, tree.End);
                type = FormulaType.Any;
            }

            var printed = FormulaPrinter.Print(tree);
            var used = UsedNameList(tree).Where(n => _types.ContainsKey(n)).ToList();
            return new CompiledFormula(loc, source, tree, type, used, printed.Text ?? source);
        }

        private static string TypeName(FormulaType type) => type switch
        {
            FormulaType.Number => "número",
            FormulaType.Text => "texto",
            FormulaType.Logical => "lógico (verdadeiro ou falso)",
            FormulaType.Item => "item",
            _ => "indefinido",
        };

        private FormulaType Infer(Node node)
        {
            switch (node)
            {
                case NumberNode:
                    return FormulaType.Number;
                case TextNode:
                    return FormulaType.Text;
                case BoolNode:
                    return FormulaType.Logical;
                case NameNode name:
                    return InferName(name);
                case NegNode neg:
                    return Operand(neg.Operand, FormulaType.Number, "O menos unário vale só para número.") ? FormulaType.Number : FormulaType.Any;
                case SumNode sum:
                {
                    var ok = true;
                    foreach (var term in sum.Terms)
                    {
                        ok &= Operand(term.Operand, FormulaType.Number, "Só se somam e subtraem números.");
                    }

                    return ok ? FormulaType.Number : FormulaType.Any;
                }

                case ProductNode product:
                {
                    var ok = true;
                    foreach (var factor in product.Factors)
                    {
                        ok &= Operand(factor.Operand, FormulaType.Number, "Só se multiplicam e dividem números.");
                        if (factor.Divide && IsLiteralZero(factor.Operand))
                        {
                            Error(EngineErrorCodes.DivisionByZero, "Divisão por zero.", _loc, factor.Operand.Start, factor.Operand.End);
                            ok = false;
                        }
                    }

                    return ok ? FormulaType.Number : FormulaType.Any;
                }

                case CompareNode compare:
                    return InferCompare(compare);
                case CallNode call:
                    return InferCall(call);
                default:
                    Error(EngineErrorCodes.InvalidNode, "Elemento de fórmula desconhecido.", _loc, node.Start, node.End);
                    return FormulaType.Any;
            }
        }

        private static bool IsLiteralZero(Node node) =>
            node is NumberNode { Value: 0m } || node is NegNode { Operand: NumberNode { Value: 0m } };

        private bool Operand(Node node, FormulaType want, string message)
        {
            var type = Infer(node);
            if (type == FormulaType.Any || type == want)
            {
                return true;
            }

            Error(EngineErrorCodes.TypeMismatch, $"{message} Aqui há {TypeName(type)}.", _loc, node.Start, node.End);
            return false;
        }

        private FormulaType InferName(NameNode name)
        {
            if (_types.TryGetValue(name.Name, out var type))
            {
                return type;
            }

            if (_pendingCalcs.Contains(name.Name))
            {
                return FormulaType.Any; // cálculo em ciclo, com erro ou ainda sem tipo: o erro já foi dado
            }

            Error(EngineErrorCodes.UnknownName, _tableDefs.ContainsKey(name.Name)
                ? $"'{name.Name}' é uma tabela: ela só aparece como primeiro argumento de BUSCAR ou BUSCAR_FAIXA."
                : $"O nome '{name.Name}' não existe: não é pergunta, constante técnica nem cálculo.", _loc, name.Start, name.End);
            return FormulaType.Any;
        }

        private FormulaType InferCompare(CompareNode compare)
        {
            var left = Infer(compare.Left);
            var right = Infer(compare.Right);
            if (left == FormulaType.Any || right == FormulaType.Any)
            {
                return FormulaType.Logical;
            }

            var equality = compare.Operator is CompareOperator.Equal or CompareOperator.NotEqual;
            var ok = left == right && (left == FormulaType.Number || (left == FormulaType.Text && equality));
            if (!ok)
            {
                Error(EngineErrorCodes.TypeMismatch, left == right && left == FormulaType.Text
                    ? "Texto só se compara com = e <>."
                    : $"Não se compara {TypeName(left)} com {TypeName(right)}: números com números e textos com textos.", _loc, compare.Start, compare.End);
            }

            return FormulaType.Logical;
        }

        private FormulaType InferCall(CallNode call)
        {
            var args = call.Arguments;
            switch (call.Function)
            {
                case "SE":
                {
                    if (!Arity(call, 3, 3))
                    {
                        return FormulaType.Any;
                    }

                    Operand(args[0], FormulaType.Logical, "A condição do SE precisa ser lógica.");
                    var a = Infer(args[1]);
                    var b = Infer(args[2]);
                    if (a != FormulaType.Any && b != FormulaType.Any && a != b)
                    {
                        Error(EngineErrorCodes.TypeMismatch, $"Os dois resultados do SE precisam ter o mesmo tipo: um é {TypeName(a)} e o outro, {TypeName(b)}.", _loc, call.Start, call.End);
                        return FormulaType.Any;
                    }

                    return a == FormulaType.Any ? b : a;
                }

                case "E" or "OU":
                    return Check(Arity(call, 2, EngineLimits.MaxFunctionArguments), () => AllOperands(args, FormulaType.Logical, $"{call.Function} recebe condições lógicas."), FormulaType.Logical, FormulaType.Logical);
                case "NAO":
                    return Check(Arity(call, 1, 1), () => AllOperands(args, FormulaType.Logical, "NAO recebe uma condição lógica."), FormulaType.Logical, FormulaType.Logical);
                case "ARREDONDAR" or "ARREDONDAR_PARA_CIMA" or "ARREDONDAR_PARA_BAIXO":
                    return InferRound(call);
                case "MINIMO" or "MAXIMO":
                    return Check(Arity(call, 2, EngineLimits.MaxFunctionArguments), () => AllOperands(args, FormulaType.Number, $"{call.Function} recebe números."), FormulaType.Number, FormulaType.Any);
                case "ABS":
                    return Check(Arity(call, 1, 1), () => AllOperands(args, FormulaType.Number, "ABS recebe um número."), FormulaType.Number, FormulaType.Any);
                case "INFORMADO":
                    if (Arity(call, 1, 1))
                    {
                        QuestionArgument(args[0], call.Function);
                    }

                    return FormulaType.Logical;
                case "PADRAO":
                    return InferDefault(call);
                case "BUSCAR":
                    return InferLookup(call, TableKind.Exact);
                case "BUSCAR_FAIXA":
                    return InferLookup(call, TableKind.Range);
                case "ITEM":
                    return InferItem(call);
                case "CONSULTAR":
                    if (Arity(call, 1, 1) && args[0] is not TextNode)
                    {
                        Error(EngineErrorCodes.TypeMismatch, "CONSULTAR recebe o motivo como texto entre aspas.", _loc, args[0].Start, args[0].End);
                    }

                    return FormulaType.Any;
                default:
                    Error(EngineErrorCodes.UnknownName, $"A função '{Names.Safe(call.Function)}' não existe na linguagem de fórmulas.", _loc, call.Start, call.End);
                    return FormulaType.Any;
            }
        }

        private static FormulaType Check(bool arityOk, Func<bool> operands, FormulaType whenOk, FormulaType whenWrong) =>
            arityOk && operands() ? whenOk : whenWrong;

        private bool Arity(CallNode call, int min, int max)
        {
            if (call.Arguments.Count >= min && call.Arguments.Count <= max)
            {
                return true;
            }

            Error(EngineErrorCodes.TypeMismatch, min == max
                ? $"{call.Function} recebe {min} argumento(s), mas há {call.Arguments.Count}."
                : $"{call.Function} recebe de {min} a {max} argumentos, mas há {call.Arguments.Count}.", _loc, call.Start, call.End);
            return false;
        }

        private bool AllOperands(IReadOnlyList<Node> args, FormulaType want, string message)
        {
            var ok = true;
            foreach (var arg in args)
            {
                ok &= Operand(arg, want, message);
            }

            return ok;
        }

        private FormulaType InferRound(CallNode call)
        {
            if (!Arity(call, 2, 2))
            {
                return FormulaType.Any;
            }

            var ok = Operand(call.Arguments[0], FormulaType.Number, $"{call.Function} arredonda um número.");
            if (call.Arguments[1] is not NumberNode { Value: >= 0 and <= 6 } places || places.Value != decimal.Truncate(places.Value))
            {
                Error(EngineErrorCodes.TypeMismatch, "As casas decimais são um número inteiro escrito direto, de 0 a 6.", _loc, call.Arguments[1].Start, call.Arguments[1].End);
                ok = false;
            }

            return ok ? FormulaType.Number : FormulaType.Any;
        }

        private QuestionDef? QuestionArgument(Node arg, string function)
        {
            if (arg is NameNode name)
            {
                if (_questions.TryGetValue(name.Name, out var question))
                {
                    return question;
                }

                var known = _types.ContainsKey(name.Name);
                Error(known ? EngineErrorCodes.TypeMismatch : EngineErrorCodes.UnknownName,
                    known ? $"{function} vale só para pergunta; '{name.Name}' não é uma pergunta." : $"O nome '{name.Name}' não existe.", _loc, arg.Start, arg.End);
                return null;
            }

            Error(EngineErrorCodes.TypeMismatch, $"{function} recebe o nome de uma pergunta.", _loc, arg.Start, arg.End);
            return null;
        }

        private FormulaType InferDefault(CallNode call)
        {
            if (!Arity(call, 2, 2))
            {
                return FormulaType.Any;
            }

            var question = QuestionArgument(call.Arguments[0], "PADRAO");
            var suggestion = Infer(call.Arguments[1]);
            if (question is null)
            {
                return suggestion;
            }

            if (suggestion != FormulaType.Any && suggestion != question.Type)
            {
                Error(EngineErrorCodes.TypeMismatch, $"A sugestão do PADRAO precisa ser {TypeName(question.Type)}, como a pergunta '{question.Key}'.", _loc, call.Arguments[1].Start, call.Arguments[1].End);
            }

            return question.Type;
        }

        private FormulaType InferItem(CallNode call)
        {
            if (!Arity(call, 1, 1))
            {
                return FormulaType.Item;
            }

            if (call.Arguments[0] is not TextNode code)
            {
                Error(EngineErrorCodes.TypeMismatch, "ITEM recebe o código do item entre aspas.", _loc, call.Arguments[0].Start, call.Arguments[0].End);
                return FormulaType.Item;
            }

            ResolveItem(code.Value, _loc, code.Start, code.End);
            return FormulaType.Item;
        }

        private FormulaType InferLookup(CallNode call, TableKind kind)
        {
            var args = call.Arguments;
            var maximum = kind == TableKind.Exact ? EngineLimits.MaxFunctionArguments : 3;
            if (!Arity(call, 3, maximum))
            {
                return FormulaType.Any;
            }

            if (args[0] is not NameNode tableName || !_tableDefs.TryGetValue(tableName.Name, out var table))
            {
                Error(EngineErrorCodes.UnknownName, $"A tabela '{Names.Safe((args[0] as NameNode)?.Name ?? "?")}' não existe.", _loc, args[0].Start, args[0].End);
                return FormulaType.Any;
            }

            if (args[1] is not NameNode columnName || table.Columns.FirstOrDefault(c => c.Key == columnName.Name && c.Role == ColumnRole.Value) is not { } column)
            {
                Error(EngineErrorCodes.UnknownName, $"A tabela '{table.Key}' não tem a coluna de resultado '{Names.Safe((args[1] as NameNode)?.Name ?? "?")}'.", _loc, args[1].Start, args[1].End);
                return FormulaType.Any;
            }

            if (table.Kind != kind)
            {
                Error(EngineErrorCodes.LookupKeys, kind == TableKind.Exact
                    ? $"A tabela '{table.Key}' é por faixa: use BUSCAR_FAIXA."
                    : $"A tabela '{table.Key}' não é por faixa: BUSCAR_FAIXA só vale para tabela por faixa.", _loc, call.Start, call.End);
                return column.Type;
            }

            var keyColumns = table.Columns.Where(c => c.Role == (kind == TableKind.Exact ? ColumnRole.Lookup : ColumnRole.Upto)).ToList();
            var keys = args.Skip(2).ToList();
            if (keys.Count != keyColumns.Count)
            {
                Error(EngineErrorCodes.LookupKeys, $"A tabela '{table.Key}' procura por {keyColumns.Count} valor(es), mas a busca tem {keys.Count}.", _loc, call.Start, call.End);
                return column.Type;
            }

            for (var i = 0; i < keys.Count; i++)
            {
                var type = Infer(keys[i]);
                if (type != FormulaType.Any && type != keyColumns[i].Type)
                {
                    Error(EngineErrorCodes.LookupKeys, $"A chave {i + 1} da busca em '{table.Key}' deve ser {TypeName(keyColumns[i].Type)}, mas é {TypeName(type)}.", _loc, keys[i].Start, keys[i].End);
                }
            }

            return column.Type;
        }

        // ---- itens ----

        private void ResolveItem(string code, FormulaLocation loc, int start, int end)
        {
            if (!_itemCache.TryGetValue(code, out var info))
            {
                info = lookup.Find(code);
                _itemCache[code] = info;
                if (info is not null)
                {
                    _foundItems[code] = info;
                }
            }

            if (info is null)
            {
                _errors.Add(new DefinitionIssue(EngineErrorCodes.UnknownItem, $"O item '{Names.Safe(code)}' não existe no Estoque.", loc, start, end));
            }
            else if (!info.IsActive)
            {
                // Item inativo salva com aviso e impede a liberação (03 §7 item 6).
                var issue = new DefinitionIssue(EngineErrorCodes.InactiveItem, $"O item '{Names.Safe(code)}' está inativo no Estoque.", loc, start, end, IsWarning: !options.ForRelease);
                (options.ForRelease ? _errors : _warnings).Add(issue);
            }
        }

        // ---- perda divergente (M-3, CA 17) ----

        private void CheckScrap(List<CompiledRule> rules)
        {
            var groups = rules
                .Where(r => r.Item.Tree is CallNode { Function: "ITEM", Arguments: [TextNode] })
                .GroupBy(r => ((TextNode)((CallNode)r.Item.Tree).Arguments[0]).Value, StringComparer.Ordinal);
            foreach (var group in groups)
            {
                var literals = group
                    .Select(r => (Rule: r, Value: r.Definition.Scrap is null ? 0m : (r.Scrap?.Tree is NumberNode n ? n.Value : (decimal?)null)))
                    .Where(x => x.Value is not null)
                    .ToList();
                if (literals.Select(x => x.Value).Distinct().Count() <= 1)
                {
                    continue;
                }

                var first = literals[0];
                var other = literals.First(x => x.Value != first.Value);
                _errors.Add(new DefinitionIssue(EngineErrorCodes.ScrapMismatch,
                    $"Duas regras de material usam o item '{Names.Safe(group.Key)}' com perdas diferentes ({Numbers.Format(first.Value!.Value)}% e {Numbers.Format(other.Value!.Value)}%). Use a mesma perda nas duas.",
                    new FormulaLocation(LocationKind.MaterialRule, Id: first.Rule.Definition.Id, Field: "perda"), 0, 0)
                {
                    RelatedRules = [first.Rule.Definition.Id, other.Rule.Definition.Id],
                });
            }
        }

        private void Error(string code, string message, FormulaLocation loc, int start = 0, int end = 0) =>
            _errors.Add(new DefinitionIssue(code, message, loc, start, end));
    }
}
