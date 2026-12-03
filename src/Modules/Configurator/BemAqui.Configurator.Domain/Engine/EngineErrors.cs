namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Códigos estáveis dos erros do motor (em inglês, contrato com o front); a mensagem é sempre em português.</summary>
public static class EngineErrorCodes
{
    public const string FormulaSyntax = "formula_syntax";
    public const string UnknownName = "unknown_name";
    public const string TypeMismatch = "type_mismatch";
    public const string Cycle = "cycle";
    public const string LookupKeys = "lookup_keys";
    public const string UnknownItem = "unknown_item";
    public const string ResultType = "result_type";
    public const string DivisionByZero = "division_by_zero";
    public const string LimitExceeded = "limit_exceeded";
    public const string CalculationLimitExceeded = "calculation_limit_exceeded";
    public const string InvalidInput = "invalid_input";
    public const string InvalidText = "invalid_text";
    public const string ScrapMismatch = "scrap_mismatch";
    public const string UnitConversionMissing = "unit_conversion_missing";
    public const string CalculationBusy = "calculation_busy";
    public const string InvalidDefinition = "invalid_definition";
    public const string InvalidNode = "invalid_node";
    public const string NumericOverflow = "numeric_overflow";
    public const string InvalidScrap = "invalid_scrap";
    public const string InactiveItem = "inactive_item";
}

/// <summary>Erro de uma fórmula, com o trecho do texto (início inclusivo, fim exclusivo, em caracteres).</summary>
public sealed record FormulaError(string Code, string Message, int Start, int End);
